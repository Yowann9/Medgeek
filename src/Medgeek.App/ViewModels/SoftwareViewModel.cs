using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Logging;
using Medgeek.Core.Software;
using Medgeek.Installer;

namespace Medgeek.App.ViewModels;

/// <summary>Un logiciel du catalogue dans l'interface.</summary>
public sealed partial class AppRow : ObservableObject
{
    public AppRow(CatalogApp app) => App = app;

    public CatalogApp App { get; }
    public string Id => App.Id;
    public string Name => App.Name;
    public string Description => App.Description;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isInstalled;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private Severity _statusLevel = Severity.Unknown;
    [ObservableProperty] private int _progress;
    [ObservableProperty] private bool _isWorking;
}

public sealed record AppGroup(string Category, IReadOnlyList<AppRow> Apps);

/// <summary>Page Logiciels : installation silencieuse à la chaîne et mises à jour (winget).</summary>
public sealed partial class SoftwareViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly WingetClient _winget = new();
    private SoftwareCatalog _catalog;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public SoftwareViewModel(AppServices services)
    {
        _services = services;
        _catalog = SoftwareCatalog.Load(services.CatalogFile);
        BuildGroups();
    }

    public ObservableCollection<AppGroup> Groups { get; } = [];
    public ObservableCollection<SoftwarePack> Packs { get; } = [];
    public ObservableCollection<string> Log { get; } = [];

    private IEnumerable<AppRow> AllRows => Groups.SelectMany(g => g.Apps);

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(UpgradeAllCommand), nameof(InstallWingetCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _wingetStatus = "Recherche de winget…";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(UpgradeAllCommand), nameof(InstallWingetCommand))]
    private bool _wingetMissing;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _newPackName = "";
    [ObservableProperty] private SoftwarePack? _selectedPack;

    private void BuildGroups()
    {
        Groups.Clear();
        foreach (var g in _catalog.Apps.GroupBy(a => a.Category))
            Groups.Add(new AppGroup(g.Key, g.Select(a => new AppRow(a)).ToList()));
        Packs.Clear();
        foreach (var p in _catalog.Packs) Packs.Add(p);
    }

    /// <summary>Appelé à l'ouverture de la page : détecte winget et les logiciels déjà installés.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var available = await Task.Run(() => _winget.IsAvailable);
            WingetMissing = !available;
            if (!available)
            {
                WingetStatus = "winget est absent de ce PC : cliquez sur « Installer winget » (connexion internet nécessaire).";
                return;
            }
            var version = await Task.Run(_winget.Version);
            WingetStatus = $"winget {version} prêt. Recherche des logiciels déjà installés…";
            var installed = await _winget.InstalledIdsAsync(CancellationToken.None);
            foreach (var r in AllRows)
            {
                r.IsInstalled = installed.Contains(r.Id);
                if (r.IsInstalled && string.IsNullOrEmpty(r.Status)) { r.Status = "Installé"; r.StatusLevel = Severity.Ok; }
            }
            WingetStatus = $"winget {version} — {AllRows.Count(r => r.IsInstalled)} logiciel(s) du catalogue déjà installé(s).";
        }
        catch (Exception ex)
        {
            AppLog.Error("Logiciels : détection", ex);
            WingetStatus = "Erreur pendant la détection : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private bool CanRun() => !IsBusy && !WingetMissing;
    private bool CanInstallWinget() => !IsBusy && WingetMissing;

    [RelayCommand(CanExecute = nameof(CanInstallWinget))]
    private async Task InstallWingetAsync()
    {
        if (MessageBox.Show("Installer winget (App Installer de Microsoft) depuis sa page officielle GitHub ?",
                "winget", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        try
        {
            WingetStatus = "Téléchargement et installation de winget…";
            var (ok, log) = await _winget.InstallWingetAsync(CancellationToken.None);
            Log.Add(log);
            WingetStatus = ok ? "winget installé." : "Installation de winget impossible (voir le journal ci-dessous).";
        }
        finally { IsBusy = false; }
        if (_winget.IsAvailable) { WingetMissing = false; await RefreshAsync(); }
    }

    partial void OnSelectedPackChanged(SoftwarePack? value)
    {
        if (value is null) return;
        foreach (var r in AllRows) r.IsSelected = value.Ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase);
        Status = $"Pack « {value.Name} » : {value.Ids.Count} logiciel(s) cochés.";
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var r in AllRows) r.IsSelected = false;
        SelectedPack = null;
    }

    [RelayCommand]
    private void SavePack()
    {
        var name = NewPackName.Trim();
        var ids = AllRows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (name.Length == 0 || ids.Count == 0)
        {
            Status = "Donnez un nom au pack et cochez au moins un logiciel.";
            return;
        }
        _catalog.Packs.RemoveAll(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        var pack = new SoftwarePack { Name = name, Ids = ids };
        _catalog.Packs.Add(pack);
        var saved = SoftwareCatalog.TrySave(_services.CatalogFile, _catalog);
        Packs.Clear();
        foreach (var p in _catalog.Packs) Packs.Add(p);
        NewPackName = "";
        Status = saved ? $"Pack « {name} » enregistré ({ids.Count} logiciels)." : "Enregistrement impossible (clé protégée en écriture ?).";
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task InstallAsync()
    {
        var todo = AllRows.Where(r => r.IsSelected).ToList();
        if (todo.Count == 0) { Status = "Cochez au moins un logiciel."; return; }
        var toInstall = todo.Where(r => !r.IsInstalled).ToList();
        if (toInstall.Count == 0) { Status = "Tous les logiciels cochés sont déjà installés."; return; }

        if (MessageBox.Show($"Installer {toInstall.Count} logiciel(s) en silence ?\n\n" + string.Join("\n", toInstall.Select(r => "• " + r.Name)),
                "Installation", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        int ok = 0, failed = 0;
        try
        {
            Status = "Point de restauration…";
            await _services.EnsureRestorePointAsync();
            for (int i = 0; i < toInstall.Count; i++)
            {
                var row = toInstall[i];
                Status = $"Installation {i + 1}/{toInstall.Count} : {row.Name}…";
                row.IsWorking = true;
                row.Progress = 0;
                row.Status = "Téléchargement et installation…";
                row.StatusLevel = Severity.Info;
                var result = await _winget.InstallAsync(row.Id, new Progress<int>(p => row.Progress = p), _cts.Token);
                row.IsWorking = false;
                row.Status = result.Message;
                row.StatusLevel = result.Success ? Severity.Ok : Severity.Critical;
                if (result.Success) { ok++; row.IsInstalled = true; }
                else
                {
                    failed++;
                    Log.Add($"{row.Name} : {result.Message}{Environment.NewLine}{result.Output}");
                }
            }
            Status = $"Terminé : {ok} installé(s), {failed} en échec.";
        }
        catch (OperationCanceledException) { Status = $"Installation arrêtée ({ok} installé(s))."; }
        catch (Exception ex)
        {
            AppLog.Error("Installation de logiciels", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            foreach (var r in toInstall) r.IsWorking = false;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task UpgradeAllAsync()
    {
        if (MessageBox.Show("Mettre à jour tous les logiciels installés que winget sait mettre à jour ?\nLes logiciels ouverts peuvent être fermés.",
                "Mises à jour", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            await _services.EnsureRestorePointAsync();
            Status = "Mises à jour en cours…";
            Log.Clear();
            var code = await _winget.UpgradeAllAsync(new Progress<string>(l => Log.Add(l)), _cts.Token);
            Status = WingetOutput.IsSuccess(code) ? "Mises à jour terminées." : $"Mises à jour terminées avec des erreurs ({WingetOutput.Describe(code)}).";
        }
        catch (OperationCanceledException) { Status = "Mises à jour arrêtées."; }
        catch (Exception ex)
        {
            AppLog.Error("Mises à jour winget", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
        await RefreshAsync();
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Résumé pour le test automatique (lecture seule).</summary>
    public string Summary() =>
        $"{WingetStatus} | catalogue : {AllRows.Count()} logiciels, {Packs.Count} packs";
}
