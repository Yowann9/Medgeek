using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Cleanup;
using Medgeek.Core;
using Medgeek.Core.Formatting;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Medgeek.Diagnostic;

namespace Medgeek.App.ViewModels;

/// <summary>Onglet de la page Nettoyage.</summary>
public sealed record CleanupTab(string Label, object Page);

/// <summary>Page Nettoyage : fichiers inutiles, démarrage, programmes, registre.</summary>
public sealed partial class CleanupViewModel : ObservableObject
{
    public CleanupViewModel(AppServices services)
    {
        Files = new FilesCleanupViewModel(services);
        Startup = new StartupViewModel();
        Programs = new ProgramsViewModel();
        Registry = new RegistryViewModel(services);
        Express = new ExpressCleanViewModel(Files, Registry, Startup);
        Tabs =
        [
            new("Nettoyage 1 clic", Express),
            new("Fichiers inutiles", Files),
            new("Démarrage", Startup),
            new("Programmes", Programs),
            new("Registre", Registry),
        ];
        _selectedTab = Tabs[0];
    }

    public ExpressCleanViewModel Express { get; }
    public FilesCleanupViewModel Files { get; }
    public StartupViewModel Startup { get; }
    public ProgramsViewModel Programs { get; }
    public RegistryViewModel Registry { get; }
    public IReadOnlyList<CleanupTab> Tabs { get; }

    [ObservableProperty] private CleanupTab _selectedTab;

    partial void OnSelectedTabChanged(CleanupTab value)
    {
        // Chargement à la première ouverture de chaque onglet (lecture seule)
        switch (value.Page)
        {
            case StartupViewModel s when s.Entries.Count == 0: s.RefreshCommand.Execute(null); break;
            case ProgramsViewModel p when p.All.Count == 0: _ = p.RefreshAsync(); break;
        }
    }
}

// =========================================================================================
// Fichiers inutiles
// =========================================================================================

public sealed partial class CategoryRow : ObservableObject
{
    private readonly Action _changed;

    public CategoryRow(CleanupCategory category, Action changed)
    {
        Category = category;
        _changed = changed;
        _isSelected = category.DefaultSelected;
    }

    public CleanupCategory Category { get; }
    public string Name => Category.Name;
    public string Description => Category.Description;
    public string? Warning => Category.Warning;
    public string RiskText => Category.Risk switch { RiskLevel.Faible => "Risque faible", RiskLevel.Moyen => "Risque moyen", _ => "Risque élevé" };
    public Medgeek.Core.Severity RiskSeverity => Category.Risk switch
    {
        RiskLevel.Faible => Medgeek.Core.Severity.Ok,
        RiskLevel.Moyen => Medgeek.Core.Severity.Warning,
        _ => Medgeek.Core.Severity.Critical,
    };

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _sizeText = "—";
    [ObservableProperty] private string _resultText = "";

    partial void OnIsSelectedChanged(bool value) => _changed();

    public void Refresh()
    {
        SizeText = Category.Analysis is { } a ? $"{Units.FormatBytes(a.Bytes)} ({a.Files} fichiers)" : "—";
    }
}

public sealed partial class FilesCleanupViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly CleanupService _cleanup = new();
    private CancellationTokenSource? _cts;

    public FilesCleanupViewModel(AppServices services) => _services = services;

    /// <summary>Assistant d'intervention : la confirmation a déjà été donnée globalement.</summary>
    public bool Unattended { get; set; }
    /// <summary>Octets libérés par le dernier nettoyage.</summary>
    public long LastFreed { get; private set; }

    public ObservableCollection<CategoryRow> Categories { get; } = [];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(CleanCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Cliquez sur « Analyser » : rien n'est supprimé pendant l'analyse.";
    [ObservableProperty] private string _totalText = "";
    [ObservableProperty] private bool _analyzed;

    private bool CanRun() => !IsBusy;
    private bool CanClean() => !IsBusy && Analyzed;

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task AnalyzeAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Status = "Recherche des catégories…";
            var cats = await Task.Run(() => _cleanup.BuildCategories());
            Categories.Clear();
            foreach (var c in cats) Categories.Add(new CategoryRow(c, UpdateTotal));
            await _cleanup.AnalyzeAsync(cats, new Progress<string>(n => Status = $"Analyse : {n}…"), _cts.Token);
            foreach (var r in Categories) r.Refresh();
            Analyzed = true;
            UpdateTotal();
            Status = $"Analyse terminée. Espace récupérable au total : {Units.FormatBytes(cats.Sum(c => c.Analysis?.Bytes ?? 0))}.";
        }
        catch (OperationCanceledException) { Status = "Analyse annulée."; }
        catch (Exception ex)
        {
            AppLog.Error("Analyse du nettoyage", ex);
            Status = "Erreur pendant l'analyse : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            CleanCommand.NotifyCanExecuteChanged();
        }
    }

    private void UpdateTotal()
    {
        var selected = Categories.Where(c => c.IsSelected).ToList();
        TotalText = $"Sélection : {Units.FormatBytes(selected.Sum(c => c.Category.Analysis?.Bytes ?? 0))} dans {selected.Count} catégorie(s)";
    }

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        var selected = Categories.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Aucune catégorie cochée."; return; }

        var risky = selected.Where(c => c.Category.Risk != RiskLevel.Faible).Select(c => "• " + c.Name + " : " + c.Warning).ToList();
        var text = $"Supprimer {Units.FormatBytes(selected.Sum(c => c.Category.Analysis?.Bytes ?? 0))} de fichiers inutiles ?\n\n"
                   + string.Join("\n", selected.Select(c => "• " + c.Name))
                   + (risky.Count > 0 ? "\n\nAttention :\n" + string.Join("\n", risky) : "")
                   + "\n\nCes fichiers ne pourront pas être récupérés.";
        if (!Unattended && MessageBox.Show(text, "Nettoyage", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        long freed = 0;
        try
        {
            Status = "Point de restauration…";
            await _services.EnsureRestorePointAsync();
            foreach (var row in selected)
            {
                Status = $"Nettoyage : {row.Name}…";
                var r = await _cleanup.CleanAsync(row.Category, _cts.Token);
                freed += r.Bytes;
                row.ResultText = r.Skipped > 0
                    ? $"{Units.FormatBytes(r.Bytes)} libérés ({r.Skipped} fichier(s) en cours d'utilisation ignoré(s))"
                    : $"{Units.FormatBytes(r.Bytes)} libérés";
            }
            _services.SessionFreedBytes += freed;
            LastFreed = freed;
            Status = $"Nettoyage terminé : {Units.FormatBytes(freed)} libérés.";
            AppLog.Info($"Nettoyage terminé : {freed} octets libérés.");
        }
        catch (OperationCanceledException) { Status = $"Nettoyage interrompu ({Units.FormatBytes(freed)} déjà libérés)."; }
        catch (Exception ex)
        {
            AppLog.Error("Nettoyage", ex);
            Status = "Erreur pendant le nettoyage : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}

// =========================================================================================
// Démarrage
// =========================================================================================

public sealed partial class StartupRow : ObservableObject
{
    private readonly StartupViewModel _owner;
    private bool _loading = true;

    public StartupRow(StartupEntry entry, StartupViewModel owner)
    {
        Entry = entry;
        _owner = owner;
        _isEnabled = entry.Enabled;
        _loading = false;
    }

    public StartupEntry Entry { get; }
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string Location => Entry.Location;

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_loading) return;
        _owner.Apply(this, value);
    }

    /// <summary>Remet la case dans l'état réel sans relancer d'action.</summary>
    internal void Revert(bool value)
    {
        _loading = true;
        IsEnabled = value;
        _loading = false;
    }
}

public sealed partial class StartupViewModel : ObservableObject
{
    public ObservableCollection<StartupRow> Entries { get; } = [];

    [ObservableProperty] private string _status = "";

    [RelayCommand]
    private void Refresh()
    {
        Entries.Clear();
        foreach (var e in StartupInventory.List().OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            Entries.Add(new StartupRow(e, this));
        Status = $"{Entries.Count(e => e.IsEnabled)} programme(s) actif(s) sur {Entries.Count}. Décocher = désactiver (comme le Gestionnaire des tâches, réversible).";
    }

    internal void Apply(StartupRow row, bool enabled)
    {
        try
        {
            StartupInventory.SetEnabled(row.Entry, enabled);
            Status = $"« {row.Name} » {(enabled ? "réactivé" : "désactivé")} au démarrage.";
        }
        catch (Exception ex)
        {
            AppLog.Error($"Démarrage : {row.Name}", ex);
            row.Revert(!enabled);
            Status = $"Impossible de modifier « {row.Name} » : {ex.Message}";
        }
    }
}

// =========================================================================================
// Programmes
// =========================================================================================

public sealed partial class ProgramsViewModel : ObservableObject
{
    public List<InstalledProgram> All { get; private set; } = [];
    public ObservableCollection<InstalledProgram> Filtered { get; } = [];

    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isBusy;

    partial void OnFilterChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            All = await Task.Run(ProgramInventory.List);
            ApplyFilter();
            Status = $"{All.Count} programme(s) installé(s).";
        }
        catch (Exception ex)
        {
            AppLog.Error("Liste des programmes", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private void ApplyFilter()
    {
        Filtered.Clear();
        foreach (var p in All.Where(p => Filter.Length == 0
                                         || p.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase)
                                         || p.Publisher.Contains(Filter, StringComparison.CurrentCultureIgnoreCase)))
            Filtered.Add(p);
    }

    [RelayCommand]
    private async Task UninstallAsync(InstalledProgram? program)
    {
        if (program is null) return;
        var ok = MessageBox.Show($"Désinstaller « {program.Name} » ?\n\nLe désinstalleur officiel du programme va s'ouvrir : suivez ses étapes.",
            "Désinstallation", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        IsBusy = true;
        try
        {
            Status = $"Désinstallation de « {program.Name} » en cours…";
            var code = await ProgramInventory.UninstallAsync(program, CancellationToken.None);
            await RefreshAsync();
            var still = All.Any(p => p.Name == program.Name);
            Status = still
                ? $"« {program.Name} » est toujours présent (code {code}) : désinstallation annulée ou incomplète."
                : $"« {program.Name} » a été désinstallé.";
        }
        catch (Exception ex)
        {
            AppLog.Error($"Désinstallation de {program.Name}", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }
}

// =========================================================================================
// Registre (prudent)
// =========================================================================================

public sealed partial class IssueRow : ObservableObject
{
    public IssueRow(RegistryIssue issue) => Issue = issue;
    public RegistryIssue Issue { get; }
    [ObservableProperty] private bool _isSelected = true;
}

public sealed partial class RegistryViewModel : ObservableObject
{
    private readonly RegistryCleaner _cleaner;

    public RegistryViewModel(AppServices services)
    {
        _cleaner = new RegistryCleaner(Path.Combine(services.Paths.BackupsDirectory, "Registre"));
    }

    public ObservableCollection<IssueRow> Issues { get; } = [];

    /// <summary>Nettoyage 1 clic : la confirmation a déjà été donnée.</summary>
    public bool Unattended { get; set; }

    [ObservableProperty] private string _status =
        "Nettoyage prudent : uniquement les entrées dont le programme n'existe plus. Chaque correction est sauvegardée (.reg) avant.";
    [ObservableProperty] private bool _isBusy;

    [RelayCommand]
    public async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            var issues = await Task.Run(_cleaner.Scan);
            Issues.Clear();
            foreach (var i in issues) Issues.Add(new IssueRow(i));
            Status = issues.Count == 0 ? "Aucune entrée orpheline : le registre est propre." : $"{issues.Count} entrée(s) orpheline(s) trouvée(s).";
        }
        catch (Exception ex)
        {
            AppLog.Error("Analyse du registre", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task FixAsync()
    {
        var selected = Issues.Where(i => i.IsSelected).Select(i => i.Issue).ToList();
        if (selected.Count == 0) return;
        if (!Unattended && MessageBox.Show($"Supprimer {selected.Count} entrée(s) orpheline(s) ?\nUne sauvegarde .reg est faite avant (bouton « Restaurer »).",
                "Registre", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        try
        {
            var folder = await Task.Run(() => _cleaner.Fix(selected));
            await ScanAsync();
            Status = $"Corrigé. Sauvegarde : {folder}";
        }
        catch (Exception ex)
        {
            AppLog.Error("Correction du registre", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        var last = _cleaner.LatestBackup();
        if (last is null) { Status = "Aucune sauvegarde à restaurer."; return; }
        if (MessageBox.Show($"Restaurer la sauvegarde du registre :\n{last} ?", "Registre",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var n = await Task.Run(() => RegistryCleaner.Restore(last));
        await ScanAsync();
        Status = $"{n} sauvegarde(s) réimportée(s) depuis {last}.";
    }
}


// =========================================================================================
// Nettoyage 1 clic (façon Glary Utilities / CleanMyMac)
// =========================================================================================

/// <summary>Une tuile du nettoyage 1 clic.</summary>
public sealed partial class ExpressTile : ObservableObject
{
    public ExpressTile(string glyph, string title) { Glyph = glyph; Title = title; }
    public string Glyph { get; }
    public string Title { get; }
    [ObservableProperty] private string _value = "—";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private Severity _state = Severity.Unknown;
}

public sealed partial class ExpressCleanViewModel : ObservableObject
{
    private readonly FilesCleanupViewModel _files;
    private readonly RegistryViewModel _registry;
    private readonly StartupViewModel _startup;

    public ExpressCleanViewModel(FilesCleanupViewModel files, RegistryViewModel registry, StartupViewModel startup)
    {
        _files = files;
        _registry = registry;
        _startup = startup;
        Junk = new ExpressTile("\uE74D", "Fichiers inutiles");
        Reg = new ExpressTile("\uE9F5", "Registre");
        Boot = new ExpressTile("\uE7E8", "Démarrage");
        Tiles = [Junk, Reg, Boot];
    }

    public ExpressTile Junk { get; }
    public ExpressTile Reg { get; }
    public ExpressTile Boot { get; }
    public IReadOnlyList<ExpressTile> Tiles { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(BigButtonText))] [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    private bool _isBusy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(BigButtonText))] private bool _analyzed;
    [ObservableProperty] private string _headline = "Un clic pour faire de la place et alléger Windows";
    [ObservableProperty] private string _status =
        "L'analyse ne modifie rien. Le nettoyage ne touche qu'aux catégories sans risque et sauvegarde le registre avant.";
    private long _bytes;

    public string BigButtonText => IsBusy ? "…" : Analyzed && (_bytes > 0 || _registry.Issues.Count > 0) ? "Nettoyer" : "Analyser";

    private bool CanGo() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanGo))]
    private async Task GoAsync()
    {
        if (Analyzed && (_bytes > 0 || _registry.Issues.Count > 0)) await CleanAsync();
        else await AnalyzeAsync();
    }

    public async Task AnalyzeAsync()
    {
        IsBusy = true;
        try
        {
            Headline = "Analyse en cours…";
            await _files.AnalyzeCommand.ExecuteAsync(null);
            _bytes = _files.Categories.Where(c => c.IsSelected).Sum(c => c.Category.Analysis?.Bytes ?? 0);
            Junk.Value = Units.FormatBytes(_bytes);
            Junk.Detail = $"{_files.Categories.Count(c => c.IsSelected && (c.Category.Analysis?.Bytes ?? 0) > 0)} catégorie(s) : temporaires, caches, corbeille…";
            Junk.State = _bytes > (1L << 30) ? Severity.Warning : Severity.Ok;

            await _registry.ScanAsync();
            Reg.Value = _registry.Issues.Count.ToString();
            Reg.Detail = _registry.Issues.Count == 0 ? "Aucune entrée orpheline" : "entrée(s) de programmes disparus";
            Reg.State = _registry.Issues.Count > 0 ? Severity.Warning : Severity.Ok;

            _startup.RefreshCommand.Execute(null);
            var active = _startup.Entries.Count(e => e.IsEnabled);
            Boot.Value = active.ToString();
            Boot.Detail = active > 8 ? "programmes au démarrage : en désactiver accélère Windows (onglet Démarrage)" : "programmes au démarrage";
            Boot.State = active > 12 ? Severity.Warning : Severity.Ok;

            Analyzed = true;
            Headline = _bytes == 0 && _registry.Issues.Count == 0
                ? "Rien à nettoyer : le PC est propre"
                : $"{Units.FormatBytes(_bytes)} récupérables";
            Status = "Cliquez sur « Nettoyer ». Le démarrage se règle dans l'onglet « Démarrage » (au cas par cas, réversible).";
        }
        catch (Exception ex)
        {
            AppLog.Error("Nettoyage 1 clic : analyse", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private async Task CleanAsync()
    {
        if (MessageBox.Show($"Nettoyer maintenant ?\n\n• {Units.FormatBytes(_bytes)} de fichiers inutiles (catégories sans risque)\n• {_registry.Issues.Count} entrée(s) orpheline(s) du registre (sauvegardées avant)",
                "Nettoyage 1 clic", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsBusy = true;
        try
        {
            Headline = "Nettoyage…";
            long freed = 0;
            if (_bytes > 0)
            {
                _files.Unattended = true;
                await _files.CleanCommand.ExecuteAsync(null);
                freed = _files.LastFreed;
            }
            var regCount = _registry.Issues.Count(i => i.IsSelected);
            if (regCount > 0)
            {
                _registry.Unattended = true;
                await _registry.FixCommand.ExecuteAsync(null);
            }
            Headline = $"Terminé : {Units.FormatBytes(freed)} libérés" + (regCount > 0 ? $", {regCount} entrée(s) du registre corrigée(s)" : "");
            Status = "Le registre peut être restauré depuis l'onglet « Registre ».";
            Junk.Value = Units.FormatBytes(0);
            Junk.State = Severity.Ok;
            Reg.Value = _registry.Issues.Count.ToString();
            Reg.State = _registry.Issues.Count > 0 ? Severity.Warning : Severity.Ok;
            _bytes = 0;
            OnPropertyChanged(nameof(BigButtonText));
        }
        catch (Exception ex)
        {
            AppLog.Error("Nettoyage 1 clic", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            _files.Unattended = false;
            _registry.Unattended = false;
            IsBusy = false;
        }
    }
}
