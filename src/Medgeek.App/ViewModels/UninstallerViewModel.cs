using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.Adware;
using Medgeek.App.Services;
using Medgeek.Core.Adware;
using Medgeek.Core.Formatting;
using Medgeek.Core.Logging;
using Medgeek.Core.Uninstall;
using Medgeek.Uninstaller;

namespace Medgeek.App.ViewModels;

/// <summary>Un programme ou une application du Store dans la liste.</summary>
public sealed partial class UninstallRow : ObservableObject
{
    public UninstallRow(UninstallTarget t) => Target = t;

    public UninstallTarget Target { get; }
    public string Name => Target.Name;
    public string Publisher => Target.Publisher;
    public string Version => Target.Version;
    public string SizeText => Target.SizeBytes > 0 ? Units.FormatBytes(Target.SizeBytes) : "";
    public string DateText => Target.InstallDate is { } d ? d.ToString("dd/MM/yyyy") : "";
    public string KindText => UninstallRules.Label(Target.Kind);
    public bool CanBeSilent => UninstallRules.CanBeSilent(Target.Kind);

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _status = "";
}

/// <summary>Un reste trouvé après désinstallation.</summary>
public sealed partial class LeftoverRow : ObservableObject
{
    public LeftoverRow(Leftover l)
    {
        Leftover = l;
        _isSelected = l.Confidence >= LeftoverConfidence.Probable;
    }

    public Leftover Leftover { get; }
    public string Program => Leftover.Program;
    public string Category => Leftover.Detection.Category;
    public string Location => Leftover.Detection.Location;
    public string Detail => Leftover.Detection.Detail + (Leftover.SizeBytes > 0 ? $" · {Units.FormatBytes(Leftover.SizeBytes)}" : "");
    public string ConfidenceText => Leftover.Confidence switch
    {
        LeftoverConfidence.Sur => "Certain",
        LeftoverConfidence.Probable => "Probable",
        _ => "À vérifier",
    };
    public Medgeek.Core.Severity ConfidenceSeverity => Leftover.Confidence == LeftoverConfidence.Possible ? Medgeek.Core.Severity.Warning : Medgeek.Core.Severity.Ok;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Page « Désinstallation » : désinstallation en masse, restes, applications du Store.</summary>
public sealed partial class UninstallerViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly QuarantineService _quarantine;
    private List<UninstallRow> _all = [];
    private CancellationTokenSource? _cts;
    private Task? _loadTask;

    public UninstallerViewModel(AppServices services)
    {
        _services = services;
        _quarantine = new QuarantineService(Path.Combine(services.Paths.MachineDataDirectory, "Quarantine-Desinstallation"));
        RefreshSessions();
    }

    public ObservableCollection<UninstallRow> Rows { get; } = [];
    public ObservableCollection<LeftoverRow> Leftovers { get; } = [];
    public ObservableCollection<QuarantineRow> Sessions { get; } = [];

    public IReadOnlyList<string> Tabs { get; } = ["Programmes", "Applications du Store", "Restes", "Quarantaine"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowLeftovers), nameof(ShowSessions))]
    private string _selectedTab = "Programmes";
    public bool ShowList => SelectedTab is "Programmes" or "Applications du Store";
    public bool ShowLeftovers => SelectedTab == "Restes";
    public bool ShowSessions => SelectedTab == "Quarantaine";

    public IReadOnlyList<string> Sorts { get; } = ["Nom", "Taille", "Date d'installation", "Éditeur"];
    [ObservableProperty] private string _selectedSort = "Nom";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _preferSilent = true;
    [ObservableProperty] private string _selectionText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(UninstallCommand), nameof(QuarantineCommand), nameof(RestoreCommand), nameof(ScanLeftoversCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Chargement de la liste…";

    partial void OnSelectedTabChanged(string value) => ApplyFilter();
    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnSelectedSortChanged(string value) => ApplyFilter();

    private bool CanRun() => !IsBusy;

    public Task EnsureLoadedAsync() => _loadTask ??= RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            Status = "Lecture des programmes installés…";
            var programs = await Task.Run(AppInventory.ListPrograms);
            List<UninstallTarget> store = [];
            try
            {
                Status = "Lecture des applications du Store…";
                store = await AppInventory.ListStoreAppsAsync(CancellationToken.None);
            }
            catch (Exception ex) { AppLog.Warn("Applications du Store", ex); }

            var selected = _all.Where(r => r.IsSelected).Select(r => r.Target.RegistryKey + r.Target.PackageFullName).ToHashSet();
            _all = programs.Concat(store).Select(t => new UninstallRow(t) { IsSelected = selected.Contains(t.RegistryKey + t.PackageFullName) }).ToList();
            foreach (var r in _all) r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UninstallRow.IsSelected)) UpdateSelection(); };
            ApplyFilter();
            UpdateSelection();
            var silent = programs.Count(p => UninstallRules.CanBeSilent(p.Kind));
            Status = $"{programs.Count} programme(s), dont {silent} désinstallable(s) en silencieux, et {store.Count} application(s) du Store. "
                     + "Cochez ce qu'il faut retirer.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Désinstallation : inventaire", ex);
            Status = "Erreur pendant la lecture : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private void ApplyFilter()
    {
        if (!ShowList) return;
        var store = SelectedTab == "Applications du Store";
        var q = Search.Trim();
        IEnumerable<UninstallRow> rows = _all.Where(r => r.Target.IsStore == store);
        if (q.Length > 0)
            rows = rows.Where(r => r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || r.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        rows = SelectedSort switch
        {
            "Taille" => rows.OrderByDescending(r => r.Target.SizeBytes),
            "Date d'installation" => rows.OrderByDescending(r => r.Target.InstallDate ?? DateTime.MinValue),
            "Éditeur" => rows.OrderBy(r => r.Publisher, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
    }

    private void UpdateSelection()
    {
        var sel = _all.Where(r => r.IsSelected).ToList();
        SelectionText = sel.Count == 0 ? "" :
            $"{sel.Count} sélectionné(s)" + (sel.Sum(r => r.Target.SizeBytes) is > 0 and var b ? $" · {Units.FormatBytes(b)}" : "");
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var r in _all) r.IsSelected = false;
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task UninstallAsync()
    {
        var selected = _all.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Cochez au moins un programme."; return; }

        var silent = selected.Count(r => PreferSilent && r.CanBeSilent);
        var text = $"Désinstaller {selected.Count} élément(s) ?\n\n"
                   + string.Join("\n", selected.Take(20).Select(r => $"• {r.Name}" + (PreferSilent && r.CanBeSilent ? " (silencieux)" : "")))
                   + (selected.Count > 20 ? $"\n… et {selected.Count - 20} autre(s)" : "")
                   + "\n\nUn point de restauration est créé avant de commencer. "
                   + (silent < selected.Count ? $"{selected.Count - silent} désinstalleur(s) vont s'afficher : suivez leurs étapes (refusez les offres). " : "")
                   + "Les restes (dossiers, registre, tâches) sont recherchés ensuite et vous sont proposés : rien n'est retiré sans votre accord.\n\n"
                   + "Une désinstallation ne s'annule pas : il faudra réinstaller le programme.";
        if (MessageBox.Show(text, "Désinstallation", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        var removed = new List<UninstallTarget>();
        int failed = 0;
        try
        {
            Status = "Point de restauration…";
            var rp = await _services.EnsureRestorePointAsync();
            if (rp is not null) AppLog.Warn($"Point de restauration non créé : {rp}");

            int i = 0;
            foreach (var row in selected)
            {
                _cts.Token.ThrowIfCancellationRequested();
                i++;
                Status = $"Désinstallation {i}/{selected.Count} : {row.Name}…";
                row.Status = "En cours…";
                try
                {
                    var outcome = await UninstallService.UninstallAsync(row.Target, PreferSilent, _cts.Token);
                    row.Status = outcome.Message;
                    if (outcome.Removed || outcome.Message.StartsWith("Terminé")) removed.Add(row.Target);
                    else failed++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    row.Status = "Erreur : " + ex.Message;
                    AppLog.Warn($"Désinstallation de {row.Name}", ex);
                }
            }

            await ScanLeftoversFor(removed);
            Status = $"{removed.Count} élément(s) désinstallé(s)" + (failed > 0 ? $", {failed} échec(s) ou annulation(s)" : "")
                     + $". {Leftovers.Count} reste(s) trouvé(s)" + (Leftovers.Count > 0 ? " : vérifiez l'onglet « Restes »." : ".");
        }
        catch (OperationCanceledException) { Status = "Interrompu : le programme en cours a pu être désinstallé à moitié."; }
        catch (Exception ex)
        {
            AppLog.Error("Désinstallation en masse", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
        var message = Status;
        await RefreshAsync();
        Status = message;
        if (Leftovers.Count > 0) SelectedTab = "Restes";
    }

    /// <summary>Recherche des restes pour les programmes cochés qui ne sont plus installés (désinstallés à la main).</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ScanLeftoversAsync()
    {
        IsBusy = true;
        try
        {
            var targets = _all.Where(r => r.IsSelected).Select(r => r.Target).ToList();
            if (targets.Count == 0) { Status = "Cochez les programmes dont il faut chercher les restes."; return; }
            await ScanLeftoversFor(targets, excludeSelf: false);
            Status = $"{Leftovers.Count} reste(s) trouvé(s). Les éléments d'un programme encore installé sont marqués « Certain » : ne les retirez qu'après sa désinstallation.";
            SelectedTab = "Restes";
        }
        finally { IsBusy = false; }
    }

    private async Task ScanLeftoversFor(List<UninstallTarget> targets, bool excludeSelf = true)
    {
        Leftovers.Clear();
        if (targets.Count == 0) return;
        Status = "Recherche des restes…";
        var remaining = await Task.Run(AppInventory.ListPrograms);
        if (!excludeSelf)
        {
            // Programmes encore installés : ils ne doivent pas s'exclure eux-mêmes
            var keys = targets.Select(t => t.RegistryKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            remaining = remaining.Where(p => !keys.Contains(p.RegistryKey)).ToList();
        }
        foreach (var t in targets)
        {
            Status = $"Recherche des restes : {t.Name}…";
            var found = await Task.Run(() => LeftoverScanner.Scan(t, remaining, CancellationToken.None));
            foreach (var l in found) Leftovers.Add(new LeftoverRow(l));
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task QuarantineAsync()
    {
        var selected = Leftovers.Where(l => l.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Aucun reste coché."; return; }
        var text = $"Mettre en quarantaine {selected.Count} reste(s) ?\n\n"
                   + string.Join("\n", selected.Take(15).Select(l => $"• {l.Category} : {l.Location}"))
                   + (selected.Count > 15 ? $"\n… et {selected.Count - 15} autre(s)" : "")
                   + "\n\nLes dossiers sont déplacés, les clés de registre et les tâches exportées puis supprimées, les services désactivés. "
                   + "Tout se restaure depuis l'onglet « Quarantaine ».";
        if (MessageBox.Show(text, "Restes de programmes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var result = await _quarantine.ApplyAsync(selected.Select(l => l.Leftover.Detection).ToList(),
                new Progress<string>(s => Status = $"Quarantaine : {s}"), _cts.Token);
            foreach (var l in selected) Leftovers.Remove(l);
            Status = $"{result.Done} reste(s) mis en quarantaine (séance {result.Session.Id})."
                     + (result.Errors.Count > 0 ? $" {result.Errors.Count} erreur(s) : {string.Join(" | ", result.Errors.Take(3))}" : "");
        }
        catch (OperationCanceledException) { Status = "Interrompu : ce qui a été traité est noté dans la quarantaine."; }
        catch (Exception ex)
        {
            AppLog.Error("Désinstallation : quarantaine des restes", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshSessions();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RestoreAsync(QuarantineRow? row)
    {
        if (row is null || !row.CanRestore) return;
        if (MessageBox.Show($"Remettre en place tout le contenu de la {row.Title.ToLowerInvariant()} ?\n\n{row.Items}",
                "Restauration", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var (restored, errors) = await _quarantine.RestoreAsync(row.Session, new Progress<string>(s => Status = $"Restauration : {s}"), _cts.Token);
            Status = $"{restored} élément(s) restauré(s)." + (errors.Count > 0 ? $" {errors.Count} erreur(s) : {string.Join(" | ", errors.Take(3))}" : "");
        }
        catch (OperationCanceledException) { Status = "Restauration interrompue : relancez-la pour terminer."; }
        catch (Exception ex)
        {
            AppLog.Error("Désinstallation : restauration", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshSessions();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenQuarantine()
    {
        try
        {
            Directory.CreateDirectory(_quarantine.Root);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_quarantine.Root}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Ouverture de la quarantaine", ex); }
    }

    private void RefreshSessions()
    {
        Sessions.Clear();
        try
        {
            foreach (var s in _quarantine.Sessions()) Sessions.Add(new QuarantineRow(s));
        }
        catch (Exception ex) { AppLog.Warn("Lecture des séances de quarantaine", ex); }
    }

    /// <summary>Résumé pour le test automatique (lecture seule).</summary>
    public string Report() => Status;
}
