using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.Adware;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Adware;
using Medgeek.Core.Logging;

namespace Medgeek.App.ViewModels;

/// <summary>Une ligne de la liste des détections.</summary>
public sealed partial class DetectionRow : ObservableObject
{
    public DetectionRow(Detection d)
    {
        Detection = d;
        // Coché d'office : ce que Medgeek sait traiter ET qui est clairement indésirable
        _isSelected = d.CanAct && (d.Severity == Severity.Critical || (d.Severity == Severity.Warning && d.RuleId is not null));
    }

    public Detection Detection { get; }
    public string Name => Detection.Name;
    public string Location => Detection.ValueName is null ? Detection.Location : $"{Detection.Location} → {Detection.ValueName}";
    public string Detail => Detection.Detail;
    public string Source => Detection.Source;
    public string Category => Detection.Category;
    public Severity Severity => Detection.Severity;
    public bool CanAct => Detection.CanAct;

    public string SeverityText => Detection.Severity switch
    {
        Severity.Critical => "Indésirable",
        Severity.Warning => "À vérifier",
        _ => "Information",
    };

    public string ActionText => Detection.Kind switch
    {
        DetectionKind.Programme => "Désinstaller",
        DetectionKind.Service => "Désactiver le service",
        DetectionKind.Raccourci => "Réparer le raccourci",
        DetectionKind.Tache => "Supprimer la tâche (sauvegardée)",
        DetectionKind.Defender => "Traité par Defender",
        DetectionKind.Hosts or DetectionKind.Extension => "À traiter à la main",
        _ => "Mettre en quarantaine",
    };

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Séance de quarantaine, onglet « Quarantaine ».</summary>
public sealed class QuarantineRow
{
    public QuarantineRow(QuarantineSession s) => Session = s;
    public QuarantineSession Session { get; }
    public string Title => $"Séance du {Session.Date:dd/MM/yyyy à HH:mm} — {Session.User} sur {Session.Machine}";
    public string Items => string.Join(" · ", Session.Items.Select(i => i.Describe()).Take(8))
                           + (Session.Items.Count > 8 ? $" … (+{Session.Items.Count - 8})" : "");
    public string Counts
    {
        get
        {
            var restorable = Session.Items.Count(i => i.Restorable);
            var restored = Session.Items.Count(i => i.Restorable && i.Restored);
            var uninstalled = Session.Items.Count - restorable;
            return $"{restorable} élément(s) en quarantaine, {restored} restauré(s)"
                   + (uninstalled > 0 ? $" · {uninstalled} programme(s) désinstallé(s) (non restaurable)" : "");
        }
    }
    public bool CanRestore => !Session.FullyRestored;
}

/// <summary>Page Anti-adware.</summary>
public sealed partial class AdwareViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly QuarantineService _quarantine;
    private CancellationTokenSource? _cts;
    private Task? _scanTask;

    public AdwareViewModel(AppServices services)
    {
        _services = services;
        _quarantine = new QuarantineService(services.Paths.QuarantineDirectory);
        RefreshSessions();
    }

    public string RulesFile => Path.Combine(_services.Paths.DataDirectory, "regles-adware.json");
    public string WhitelistFile => Path.Combine(_services.Paths.DataDirectory, "liste-blanche-adware.json");

    public ObservableCollection<DetectionRow> Detections { get; } = [];
    public ObservableCollection<QuarantineRow> Sessions { get; } = [];

    public IReadOnlyList<string> Tabs { get; } = ["Détections", "Quarantaine"];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowDetections), nameof(ShowSessions))]
    private string _selectedTab = "Détections";
    public bool ShowDetections => SelectedTab == "Détections";
    public bool ShowSessions => SelectedTab == "Quarantaine";

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(DefenderScanCommand), nameof(TreatCommand), nameof(RestoreCommand), nameof(IgnoreCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Cliquez sur « Analyser » : l'analyse ne modifie rien.";
    [ObservableProperty] private string _defenderText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowClean))] private bool _scanned;

    /// <summary>Analyse faite et rien trouvé.</summary>
    public bool ShowClean => Scanned && Detections.Count == 0;

    private bool CanRun() => !IsBusy;

    public Task EnsureScannedAsync() => _scanTask ??= ScanAsync();

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task ScanAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Status = "Chargement des règles…";
            var rules = await Task.Run(() => AdwareRules.LoadRules(RulesFile));
            var whitelist = await Task.Run(() => AdwareRules.LoadWhitelist(WhitelistFile));
            var progress = new Progress<string>(s => Status = $"Analyse : {s}…");

            var result = await Task.Run(() => AdwareScanner.Scan(rules, whitelist, progress, _cts.Token));
            var defenderTask = DefenderScanner.StatusAsync(_cts.Token);
            List<Detection> threats = [];
            try { threats = await DefenderScanner.ActiveThreatsAsync(_cts.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Warn("Menaces Defender", ex); }
            DefenderText = (await defenderTask).Message;

            Detections.Clear();
            foreach (var d in threats.Concat(result.Detections)) Detections.Add(new DetectionRow(d));
            Scanned = true;
            OnPropertyChanged(nameof(ShowClean));
            Status = Summary(result.Whitelisted, rules.Regles.Count)
                     + (result.Errors.Count > 0 ? $" ({result.Errors.Count} étape(s) incomplète(s), voir le journal)" : "");
        }
        catch (OperationCanceledException) { Status = "Analyse interrompue."; }
        catch (Exception ex)
        {
            AppLog.Error("Anti-adware : analyse", ex);
            Status = "Erreur pendant l'analyse : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    private string Summary(int whitelisted, int rules)
    {
        var crit = Detections.Count(d => d.Severity == Severity.Critical);
        var warn = Detections.Count(d => d.Severity == Severity.Warning);
        var info = Detections.Count(d => d.Severity <= Severity.Info);
        return Detections.Count == 0
            ? $"Aucun logiciel indésirable trouvé ({rules} règles, heuristiques et Defender). {whitelisted} élément(s) ignoré(s) par la liste blanche."
            : $"{Detections.Count} élément(s) : {crit} indésirable(s), {warn} à vérifier, {info} pour information. " +
              $"{whitelisted} ignoré(s) par la liste blanche.";
    }

    /// <summary>Résumé pour le test automatique.</summary>
    public string Report() => Status;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DefenderScanAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var (_, message) = await DefenderScanner.QuickScanAsync(new Progress<string>(s => Status = s), _cts.Token);
            Status = message;
        }
        catch (OperationCanceledException) { Status = "Analyse Defender interrompue."; }
        catch (Exception ex)
        {
            AppLog.Error("Defender : analyse rapide", ex);
            Status = "Analyse Defender impossible : " + ex.Message;
        }
        finally { IsBusy = false; }
        await ScanAsync(); // affiche les menaces éventuelles
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TreatAsync()
    {
        var selected = Detections.Where(d => d.IsSelected && d.CanAct).ToList();
        if (selected.Count == 0) { Status = "Aucun élément coché à traiter."; return; }

        var programs = selected.Count(d => d.Detection.Kind == DetectionKind.Programme);
        var text = $"Traiter {selected.Count} élément(s) ?\n\n"
                   + string.Join("\n", selected.Take(15).Select(d => $"• {d.Name} — {d.ActionText}"))
                   + (selected.Count > 15 ? $"\n… et {selected.Count - 15} autre(s)" : "")
                   + (programs > 0 ? $"\n\n{programs} programme(s) seront désinstallés par leur désinstalleur officiel : suivez ses fenêtres (refusez les offres)." : "")
                   + "\n\nUn point de restauration est créé. Tout le reste va en quarantaine sur ce PC et peut être restauré depuis l'onglet « Quarantaine ». "
                   + "Les programmes concernés en cours d'exécution seront fermés.";
        if (MessageBox.Show(text, "Anti-adware", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Status = "Point de restauration…";
            var rp = await _services.EnsureRestorePointAsync();
            if (rp is not null) AppLog.Warn($"Point de restauration non créé : {rp}");

            var result = await _quarantine.ApplyAsync(selected.Select(d => d.Detection).ToList(),
                new Progress<string>(s => Status = $"Traitement : {s}"), _cts.Token);
            var message = $"{result.Done} élément(s) traité(s) (séance {result.Session.Id})."
                          + (result.Errors.Count > 0 ? $" {result.Errors.Count} erreur(s) : {string.Join(" | ", result.Errors.Take(3))}" : "");
            IsBusy = false;
            await ScanAsync();
            Status = message + " Nouvelle analyse : " + Status;
        }
        catch (OperationCanceledException) { Status = "Interrompu : ce qui a été traité est noté dans la quarantaine."; }
        catch (Exception ex)
        {
            AppLog.Error("Anti-adware : traitement", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshSessions();
        }
    }

    /// <summary>Ajoute les éléments cochés à la liste blanche : ils ne seront plus signalés.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Ignore()
    {
        var selected = Detections.Where(d => d.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Cochez les éléments à ne plus signaler."; return; }
        if (MessageBox.Show($"Ne plus jamais signaler ces {selected.Count} élément(s) ?\n\n" + string.Join("\n", selected.Take(15).Select(d => "• " + d.Name)),
                "Liste blanche", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var wl = AdwareRules.LoadWhitelist(WhitelistFile);
        foreach (var d in selected)
            wl.Entrees.Add(AdwareRules.ExactEntry(d.Detection, $"Ignoré par le technicien le {DateTime.Now:dd/MM/yyyy} ({d.Name})"));
        if (AdwareRules.TrySave(WhitelistFile, wl))
        {
            foreach (var d in selected) Detections.Remove(d);
            OnPropertyChanged(nameof(ShowClean));
            Status = $"{selected.Count} élément(s) ajouté(s) à la liste blanche ({Path.GetFileName(WhitelistFile)}).";
        }
        else Status = "Impossible d'enregistrer la liste blanche (clé en lecture seule ?).";
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RestoreAsync(QuarantineRow? row)
    {
        if (row is null || !row.CanRestore) return;
        if (MessageBox.Show($"Remettre en place tout le contenu de la {row.Title.ToLowerInvariant()} ?\n\n{row.Items}\n\n"
                            + "Les programmes désinstallés ne sont pas réinstallés.",
                "Restauration de la quarantaine", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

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
            AppLog.Error("Anti-adware : restauration", ex);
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
    private void OpenRules() => OpenInExplorer(_services.Paths.DataDirectory);

    [RelayCommand]
    private void OpenQuarantine() => OpenInExplorer(_quarantine.Root);

    [RelayCommand]
    private void OpenWindowsSecurity()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("windowsdefender://threat") { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Warn("Ouverture de Sécurité Windows", ex); }
    }

    private static void OpenInExplorer(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn($"Ouverture de {folder}", ex); }
    }

    public void RefreshSessions()
    {
        Sessions.Clear();
        try
        {
            foreach (var s in _quarantine.Sessions()) Sessions.Add(new QuarantineRow(s));
        }
        catch (Exception ex) { AppLog.Warn("Lecture des séances de quarantaine", ex); }
    }
}
