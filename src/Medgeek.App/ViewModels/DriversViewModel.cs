using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Details;
using Medgeek.Core.Formatting;
using Medgeek.Core.Logging;
using Medgeek.Utilities;

namespace Medgeek.App.ViewModels;

public sealed partial class DriverUpdateRow : ObservableObject
{
    public DriverUpdateRow(DriverUpdateInfo info, string reason) { Info = info; Reason = reason; }
    public DriverUpdateInfo Info { get; }
    public string Reason { get; }
    public string Title => Info.Title;
    public string Detail => string.Join(" · ", new[]
    {
        DriverSources.ClassText(Info.DeviceClass), Info.Manufacturer,
        Info.Date is DateTime d ? $"version du {d:dd/MM/yyyy}" : null,
        Info.SizeBytes > 0 ? Units.FormatBytes(Info.SizeBytes) : null,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private Severity _state = Severity.Unknown;
}

public sealed class InstalledDriverRow
{
    public InstalledDriverRow(InstalledDriver d) => Driver = d;
    public InstalledDriver Driver { get; }
    public string Device => Driver.Device;
    public string Category => DriverSources.ClassText(Driver.DeviceClass);
    public string Version => $"{Driver.Provider} {Driver.Version}".Trim();
    public string DateText => Driver.Date is DateTime d ? d.ToString("dd/MM/yyyy") : "—";
    public Severity AgeSeverity => Driver.AgeYears switch { >= 5 => Severity.Warning, null => Severity.Unknown, _ => Severity.Ok };
}

/// <summary>Page Pilotes : mises à jour officielles (Windows Update) + sites officiels des fabricants.</summary>
public sealed partial class DriversViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly ComponentsViewModel _components;
    private readonly DriverUpdateService _wu = new();
    private CancellationTokenSource? _cts;

    public DriversViewModel(AppServices services, ComponentsViewModel components)
    {
        _services = services;
        _components = components;
    }

    public ObservableCollection<DriverUpdateRow> Updates { get; } = [];
    public ObservableCollection<OfficialSource> Sources { get; } = [];
    public ObservableCollection<InstalledDriverRow> Installed { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(InstallCommand), nameof(BackupCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status =
        "« Rechercher » interroge Windows Update : seuls des pilotes signés, publiés par les fabricants dans le catalogue Microsoft, sont proposés.";
    [ObservableProperty] private bool _searched;
    private Task? _loadTask;

    private bool CanRun() => !IsBusy;

    public Task EnsureLoadedAsync() => _loadTask ??= LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            await _components.EnsureLoadedAsync();
            var sheet = _components.LastSheet;
            Sources.Clear();
            foreach (var s in DriverSources.For(sheet?.Gpus.Select(g => g.Name) ?? [], sheet?.Board?.Manufacturer,
                         sheet?.System?.Manufacturer, sheet?.Cpus.FirstOrDefault()?.Name))
                Sources.Add(s);
            var installed = await Task.Run(DriverUpdateService.Installed);
            Installed.Clear();
            foreach (var d in installed) Installed.Add(new InstalledDriverRow(d));
        }
        catch (Exception ex) { AppLog.Warn("Pilotes : chargement", ex); }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SearchAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Status = "Recherche sur Windows Update… (1 à 3 minutes)";
            var all = await _wu.SearchAsync(_cts.Token);
            var (installed, missing) = await Task.Run(DriverUpdateService.HardwareState);
            var list = all.Select(u => (u, r: DriverSources.Relevance(u, installed, missing))).Where(x => x.r.Show).ToList();
            Updates.Clear();
            foreach (var (u, r) in list) Updates.Add(new DriverUpdateRow(u, r.Reason));
            Searched = true;
            var hidden = all.Count - list.Count;
            AppLog.Info($"Pilotes : {list.Count} utile(s) sur {all.Count} proposé(s) par Windows Update ({hidden} plus ancien(s) ou sans périphérique).");
            Status = list.Count == 0
                ? "Tous les pilotes proposés par Windows Update sont à jour. Pour la carte graphique, le site du fabricant a souvent une version plus récente (liens ci-dessous)."
                : $"{list.Count} pilote(s) utile(s) : absent(s) ou plus récent(s) que l'installé. Cochez puis « Installer la sélection »."
                  + (hidden > 0 ? $" ({hidden} autre(s) proposé(s) par Windows Update écarté(s) : plus anciens ou pour un appareil absent.)" : "");
        }
        catch (OperationCanceledException) { Status = "Recherche annulée."; }
        catch (Exception ex)
        {
            AppLog.Error("Pilotes : recherche Windows Update", ex);
            Status = "Windows Update ne répond pas : " + ex.Message + " (vérifier la connexion et le service Windows Update).";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task InstallAsync()
    {
        var selected = Updates.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Cochez au moins un pilote."; return; }
        if (MessageBox.Show($"Installer {selected.Count} pilote(s) depuis Windows Update ?\n\n" + string.Join("\n", selected.Take(10).Select(s => "• " + s.Title))
                + "\n\nUn point de restauration est créé avant. En cas de souci, « Restaurer le pilote » dans le Gestionnaire de périphériques revient à la version précédente.",
                "Pilotes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        bool reboot = false;
        int ok = 0;
        try
        {
            Status = "Point de restauration…";
            var rp = await _services.EnsureRestorePointAsync();
            if (rp is not null) AppLog.Warn("Pilotes : point de restauration non créé : " + rp);
            foreach (var row in selected)
            {
                _cts.Token.ThrowIfCancellationRequested();
                Status = $"Téléchargement et installation : {row.Title}…";
                row.Result = "En cours…";
                try
                {
                    var (code, rb) = await _wu.InstallAsync(row.Info.UpdateId, _cts.Token);
                    reboot |= rb;
                    row.Result = DriverSources.ResultText(code) + (rb ? " — redémarrage nécessaire" : "");
                    row.State = code is 2 or 3 ? Severity.Ok : Severity.Critical;
                    if (code is 2 or 3) ok++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    row.Result = "Échec : " + ex.Message;
                    row.State = Severity.Critical;
                    AppLog.Warn("Pilote " + row.Title, ex);
                }
            }
            Status = $"{ok} pilote(s) installé(s) sur {selected.Count}." + (reboot ? " Redémarrez le PC pour terminer." : "");
            _loadTask = null;
            _ = EnsureLoadedAsync();
        }
        catch (OperationCanceledException) { Status = "Installation interrompue."; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task BackupAsync()
    {
        IsBusy = true;
        try
        {
            var folder = Path.Combine(_services.Paths.BackupsDirectory, "Pilotes", $"{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}");
            Status = "Sauvegarde de tous les pilotes installés… (une à deux minutes)";
            var n = await ShellTools.BackupDriversAsync(folder, CancellationToken.None);
            Status = $"{n} pilote(s) sauvegardé(s) dans {folder}.";
        }
        catch (Exception ex) { Status = "Sauvegarde impossible : " + ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenSource(OfficialSource? s)
    {
        if (s is null) return;
        try { Process.Start(new ProcessStartInfo(s.Url) { UseShellExecute = true }); }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private void OpenDeviceManager()
    {
        try { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); }
        catch (Exception ex) { Status = ex.Message; }
    }
}
