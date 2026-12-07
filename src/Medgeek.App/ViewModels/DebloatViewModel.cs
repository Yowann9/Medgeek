using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Medgeek.Debloat;
using Medgeek.Installer;

namespace Medgeek.App.ViewModels;

/// <summary>Une case à cocher de la page Debloat.</summary>
public sealed partial class TweakRow : ObservableObject
{
    public TweakRow(TweakDefinition definition)
    {
        Definition = definition;
        _isSelected = definition.Recommended;
    }

    public TweakDefinition Definition { get; }
    public string Title => Definition.Title;
    public string Description => Definition.Description;
    public string? Warning => Definition.Warning;
    public string RiskText => Definition.Risk switch { RiskLevel.Faible => "Risque faible", RiskLevel.Moyen => "Risque moyen", _ => "Risque élevé" };
    public Severity RiskSeverity => Definition.Risk switch
    {
        RiskLevel.Faible => Severity.Ok,
        RiskLevel.Moyen => Severity.Warning,
        _ => Severity.Critical,
    };
    /// <summary>Détail technique (infobulle) : chaque modification élémentaire.</summary>
    public string Technical => string.Join(Environment.NewLine, Definition.Actions.Select(a => "• " + a.Describe()));

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateSeverity), nameof(CanChange))]
    private TweakState _state = TweakState.Inconnu;
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _resultText = "";

    public string StateText => DebloatRules.StateText(State);
    public Severity StateSeverity => State switch
    {
        TweakState.Applique => Severity.Ok,
        TweakState.Partiel => Severity.Warning,
        TweakState.NonApplique => Severity.Info,
        _ => Severity.Unknown,
    };

    /// <summary>Il reste quelque chose à faire sur ce PC.</summary>
    public bool CanChange => State is TweakState.NonApplique or TweakState.Partiel or TweakState.Inconnu;
}

public sealed record TweakGroup(string Title, IReadOnlyList<TweakRow> Rows);

/// <summary>Séance passée, affichée dans l'onglet Annulation.</summary>
public sealed class SessionRow
{
    public SessionRow(UndoSession session) => Session = session;
    public UndoSession Session { get; }
    public string Title => $"Séance du {Session.Date:dd/MM/yyyy à HH:mm} — {Session.User} sur {Session.Machine}";
    public string Tweaks => Session.Tweaks.Count == 0 ? "(aucune modification)" : string.Join(" · ", Session.Tweaks);
    public string Counts
    {
        get
        {
            var restored = Session.Entries.Count(e => e.Restored);
            return Session.FullyRestored
                ? $"{Session.Entries.Count} modification(s) — tout a été rétabli"
                : $"{Session.Entries.Count} modification(s), {restored} déjà rétablie(s)";
        }
    }
    public bool CanRestore => !Session.FullyRestored;
}

/// <summary>Page Debloat : réglages réversibles et annulation par séance.</summary>
public sealed partial class DebloatViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DebloatService _debloat;
    private readonly WingetClient _winget = new();
    private CancellationTokenSource? _cts;
    private Task? _scanTask;

    public DebloatViewModel(AppServices services)
    {
        _services = services;
        _debloat = new DebloatService(Path.Combine(services.Paths.BackupsDirectory, "Debloat"), InstallFromStoreAsync);
        Rows = _debloat.Catalog.Select(t => new TweakRow(t)).ToList();
        Groups = Rows.GroupBy(r => r.Definition.Category)
                     .Select(g => new TweakGroup(DebloatCatalog.CategoryTitle(g.Key), g.ToList()))
                     .ToList();
        RefreshSessions();
    }

    public IReadOnlyList<TweakRow> Rows { get; }
    public IReadOnlyList<TweakGroup> Groups { get; }
    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public string UndoFolder => _debloat.UndoDirectory;

    public IReadOnlyList<string> Tabs { get; } = ["Réglages", "Annulation"];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowTweaks), nameof(ShowSessions))]
    private string _selectedTab = "Réglages";
    public bool ShowTweaks => SelectedTab == "Réglages";
    public bool ShowSessions => SelectedTab == "Annulation";

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ApplyCommand), nameof(RestoreCommand))]
    private bool _isBusy;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _scanned;
    [ObservableProperty] private string _status = "Cliquez sur « Analyser » : l'analyse ne modifie rien.";
    [ObservableProperty] private bool _explorerRestartSuggested;

    private bool CanRun() => !IsBusy;
    private bool CanApply() => !IsBusy && Scanned;

    /// <summary>Appelé à l'ouverture de la page : analyse automatique (lecture seule).</summary>
    public Task EnsureScannedAsync() => _scanTask ??= ScanAsync();

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            Status = "Analyse du PC…";
            var states = await _debloat.ScanAsync(_debloat.Catalog, CancellationToken.None);
            foreach (var row in Rows)
            {
                row.State = states.GetValueOrDefault(row.Definition.Id, TweakState.Inconnu);
                var apps = _debloat.AppsFor(row.Definition);
                row.Detail = apps.Count > 0 ? "Présent : " + string.Join(", ", apps) : "";
                if (!row.CanChange) row.IsSelected = false; // rien à faire : décoché
            }
            Scanned = true;
            Status = Summary();
        }
        catch (Exception ex)
        {
            AppLog.Error("Debloat : analyse", ex);
            Status = "Erreur pendant l'analyse : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Résumé lisible (aussi utilisé par le test automatique).</summary>
    public string Summary()
    {
        int todo = Rows.Count(r => r.State is TweakState.NonApplique or TweakState.Partiel);
        int done = Rows.Count(r => r.State == TweakState.Applique);
        int na = Rows.Count(r => r.State == TweakState.NonConcerne);
        return $"Analyse terminée : {todo} réglage(s) applicable(s), {done} déjà en place, {na} non concerné(s). " +
               $"{Rows.Count(r => r.IsSelected)} coché(s).";
    }

    [RelayCommand]
    private void SelectRecommended()
    {
        foreach (var r in Rows) r.IsSelected = r.Definition.Recommended && r.CanChange;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var r in Rows) r.IsSelected = false;
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var selected = Rows.Where(r => r.IsSelected && r.CanChange).ToList();
        if (selected.Count == 0) { Status = "Aucun réglage coché à appliquer."; return; }

        var risky = selected.Where(r => r.Warning is not null).Select(r => $"• {r.Title} : {r.Warning}").ToList();
        var text = $"Appliquer {selected.Count} réglage(s) ?\n\n"
                   + string.Join("\n", selected.Select(r => "• " + r.Title))
                   + (risky.Count > 0 ? "\n\nÀ vérifier avec le client :\n" + string.Join("\n", risky) : "")
                   + "\n\nUn point de restauration est créé et l'état d'origine de chaque élément est enregistré : "
                   + "tout peut être rétabli depuis l'onglet « Annulation ».\n"
                   + "Les réglages « utilisateur » s'appliquent au compte Windows qui a lancé Medgeek.";
        if (MessageBox.Show(text, "Debloat", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Status = "Point de restauration…";
            var rp = await _services.EnsureRestorePointAsync();
            if (rp is not null) AppLog.Warn($"Point de restauration non créé : {rp}");

            foreach (var r in selected) r.ResultText = "";
            var result = await _debloat.ApplyAsync(selected.Select(r => r.Definition).ToList(),
                new Progress<string>(t => Status = $"Application : {t}…"), _cts.Token);

            await ScanAsync();
            foreach (var r in selected)
                r.ResultText = r.State == TweakState.Applique ? "Appliqué" : r.State == TweakState.Partiel ? "Appliqué en partie (voir le journal)" : "";

            ExplorerRestartSuggested = selected.Any(r => r.Definition.NeedsExplorerRestart);
            Status = $"{result.Changes} modification(s) enregistrée(s) dans la séance {result.Session.Id}."
                     + (result.Errors.Count > 0 ? $" {result.Errors.Count} erreur(s) : {string.Join(" | ", result.Errors.Take(3))}" : "")
                     + (ExplorerRestartSuggested ? " Relancez l'Explorateur pour voir les changements d'interface." : "");
        }
        catch (OperationCanceledException)
        {
            Status = "Interrompu : ce qui a déjà été modifié est enregistré et peut être annulé.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Debloat : application", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshSessions();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RestoreAsync(SessionRow? row)
    {
        if (row is null || !row.CanRestore) return;
        var text = $"Rétablir l'état d'origine de la {row.Title.ToLowerInvariant()} ?\n\n{row.Tweaks}\n\n"
                   + "Les applications retirées sont réinscrites (ou réinstallées depuis le Microsoft Store).";
        if (MessageBox.Show(text, "Annulation du debloat", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var result = await _debloat.RestoreAsync(row.Session, new Progress<string>(t => Status = $"Rétablissement : {t}…"), _cts.Token);
            Status = $"{result.Restored} élément(s) rétabli(s)."
                     + (result.Errors.Count > 0 ? $" {result.Errors.Count} erreur(s) : {string.Join(" | ", result.Errors.Take(3))}" : "")
                     + " Relancez l'Explorateur ou redémarrez le PC pour tout voir.";
            ExplorerRestartSuggested = true;
        }
        catch (OperationCanceledException) { Status = "Annulation interrompue : relancez-la pour terminer."; }
        catch (Exception ex)
        {
            AppLog.Error("Debloat : annulation", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshSessions();
        }
        await ScanAsync();
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        Status = "Relance de l'Explorateur…";
        await DebloatService.RestartExplorerAsync();
        ExplorerRestartSuggested = false;
        Status = "Explorateur relancé.";
    }

    [RelayCommand]
    private void OpenUndoFolder()
    {
        try
        {
            Directory.CreateDirectory(UndoFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{UndoFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Ouverture du dossier d'annulation", ex); }
    }

    public void RefreshSessions()
    {
        Sessions.Clear();
        try
        {
            foreach (var s in _debloat.Sessions()) Sessions.Add(new SessionRow(s));
        }
        catch (Exception ex) { AppLog.Warn("Lecture des séances de debloat", ex); }
    }

    private async Task<bool> InstallFromStoreAsync(string storeId, CancellationToken ct)
    {
        if (!await Task.Run(() => _winget.IsAvailable, ct)) return false;
        var r = await _winget.InstallFromStoreAsync(storeId, ct);
        return r.Success;
    }
}
