using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Benchmark;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Formatting;
using Medgeek.Core.Intervention;
using Medgeek.Core.Logging;
using Medgeek.Core.Stress;
using Medgeek.Reporting;

namespace Medgeek.App.ViewModels;

/// <summary>Une étape de l'assistant.</summary>
public sealed partial class InterventionStep : ObservableObject
{
    public InterventionStep(string id, string title, string description, bool selected, bool completeOnly = false)
    {
        Id = id;
        Title = title;
        Description = description;
        _isSelected = selected;
        CompleteOnly = completeOnly;
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    /// <summary>Étape sans objet en mode « analyse seule ».</summary>
    public bool CompleteOnly { get; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isAvailable = true;
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private Severity _state = Severity.Unknown;
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>Intervention passée (dossier Clients\…\intervention.json).</summary>
public sealed class PastIntervention
{
    public PastIntervention(InterventionRecord r) => Record = r;
    public InterventionRecord Record { get; }
    public string Title => $"{(string.IsNullOrWhiteSpace(Record.ClientName) ? "Client" : Record.ClientName)} — {Record.StartedAt:dd/MM/yyyy HH:mm}";
    public string Detail => (Record.Mode == InterventionMode.AnalyseSeule ? "Bilan" : "Intervention")
                            + $" · {Record.MachineTitle} ({Record.Machine})"
                            + (Record.ScoreBefore is int b ? $" · santé {b}" + (Record.ScoreAfter is int a ? $" → {a}" : "") : "");
    public string? Pdf => Directory.Exists(Record.Folder)
        ? Directory.EnumerateFiles(Record.Folder, "*.pdf").OrderByDescending(f => f.Contains("Rapport") || f.Contains("Bilan")).FirstOrDefault()
        : null;
}

/// <summary>
/// Assistant « Intervention complète » : diagnostic avant, maintenance, tests, diagnostic après,
/// rapport client PDF. Mode « analyse seule » : bilan sans aucune modification (base de devis).
/// </summary>
public sealed partial class InterventionViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private CancellationTokenSource? _cts;
    private InterventionRecord? _record;

    public InterventionViewModel(AppServices services, MainViewModel main)
    {
        _services = services;
        _main = main;
        Steps =
        [
            new("diag1", "Diagnostic initial", "État de santé de départ (Windows, disques, écrans bleus, pilotes, sécurité…).", true),
            new("restore", "Point de restauration", "Filet de sécurité Windows avant toute modification.", true, completeOnly: true),
            new("cleanup", "Nettoyage des fichiers inutiles", "Fichiers temporaires, caches, corbeille… (catégories sans risque).", true),
            new("adware", "Anti-adware", "Recherche et retrait des logiciels indésirables (quarantaine restaurable).", true),
            new("debloat", "Optimisation de Windows", "Applique le profil de debloat choisi (publicités, confidentialité, confort).", true),
            new("details", "Santé des disques et connexion", "Tableau SMART, usure des SSD, test de la connexion Internet et du débit.", true),
            new("stress", "Test de stabilité", "Stress test processeur + mémoire + carte graphique avec arrêt automatique en cas de surchauffe.", false),
            new("bench", "Benchmark", "Score de performances, comparé aux PC déjà passés à l'atelier.", false),
            new("diag2", "Diagnostic final", "Mesure le résultat de l'intervention (score après).", true, completeOnly: true),
        ];
        Profiles = main.Debloat.Profiles.Select(p => p.Name).ToList();
        SelectedProfile = Profiles.FirstOrDefault(p => p == "Recommandé") ?? Profiles.FirstOrDefault() ?? "";
        RefreshHistory();
    }

    public ObservableCollection<InterventionStep> Steps { get; }
    public ObservableCollection<string> LogLines { get; } = [];
    public ObservableCollection<PastIntervention> History { get; } = [];

    public IReadOnlyList<string> Modes { get; } = ["Intervention complète", "Analyse seule (bilan, devis)"];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAnalysis), nameof(StartText))] private string _selectedMode = "Intervention complète";
    public bool IsAnalysis => SelectedMode.StartsWith("Analyse");
    public string StartText => IsAnalysis ? "Lancer le bilan" : "Lancer l'intervention";

    partial void OnSelectedModeChanged(string value)
    {
        foreach (var s in Steps.Where(s => s.CompleteOnly)) s.IsAvailable = !IsAnalysis;
    }

    public IReadOnlyList<string> Profiles { get; private set; }
    [ObservableProperty] private string _selectedProfile = "";
    public IReadOnlyList<string> StressDurations { get; } = ["5 min", "10 min", "15 min", "30 min"];
    [ObservableProperty] private string _selectedStressDuration = "10 min";

    [ObservableProperty] private string _clientName = "";
    [ObservableProperty] private string _clientContact = "";
    [ObservableProperty] private string _problem = "";
    [ObservableProperty] private string _notes = "";

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(RegenerateCommand))] private bool _isRunning;
    [ObservableProperty] private string _status = "Renseignez le client, choisissez les étapes puis lancez. Une seule confirmation est demandée au départ.";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RegenerateCommand))] private string _lastPdf = "";
    [ObservableProperty] private int _progress;

    private bool CanStart() => !IsRunning;
    private bool CanRegenerate() => !IsRunning && _record is not null;

    private void Log(string line)
    {
        var l = $"{DateTime.Now:HH:mm:ss}  {line}";
        LogLines.Add(l);
        _record?.Log.Add(l);
        AppLog.Info("Intervention : " + line);
    }

    private bool Selected(string id) => Steps.First(s => s.Id == id) is { IsSelected: true, IsAvailable: true };

    private void Mark(string id, Severity state, string result)
    {
        var s = Steps.First(x => x.Id == id);
        s.State = state;
        s.Result = result;
        s.IsCurrent = false;
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var analysis = IsAnalysis;
        var chosen = Steps.Where(s => s.IsSelected && s.IsAvailable).ToList();
        if (chosen.Count == 0) { Status = "Cochez au moins une étape."; return; }
        if (_main.Stress.IsRunning || _main.Benchmark.IsRunning) { Status = "Un stress test ou un benchmark est déjà en cours."; return; }

        var text = new StringBuilder();
        text.AppendLine(analysis
            ? "Lancer le bilan ? Rien ne sera modifié sur ce PC."
            : "Lancer l'intervention ? Les étapes suivantes seront enchaînées sans autre question :");
        text.AppendLine();
        foreach (var s in chosen)
            text.AppendLine("• " + s.Title + (s.Id == "debloat" && !analysis ? $" (profil « {SelectedProfile} »)" : "")
                            + (s.Id == "stress" ? $" ({SelectedStressDuration})" : ""));
        if (!analysis)
        {
            text.AppendLine();
            text.AppendLine("Un point de restauration est créé et chaque modification est sauvegardée : tout reste annulable depuis les pages Nettoyage, Anti-adware et Debloat.");
            if (Selected("adware")) text.AppendLine("Les désinstalleurs des logiciels indésirables peuvent ouvrir leurs fenêtres : refusez leurs offres.");
        }
        if (MessageBox.Show(text.ToString(), analysis ? "Bilan" : "Intervention", MessageBoxButton.OKCancel,
                analysis ? MessageBoxImage.Question : MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        IsRunning = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        LogLines.Clear();
        foreach (var s in Steps) { s.Result = ""; s.State = Severity.Unknown; s.IsCurrent = false; }
        var record = _record = new InterventionRecord
        {
            Mode = analysis ? InterventionMode.AnalyseSeule : InterventionMode.Complete,
            ClientName = ClientName.Trim(), ClientContact = ClientContact.Trim(), Problem = Problem.Trim(), Notes = Notes.Trim(),
        };
        record.Folder = Path.Combine(_services.Paths.ClientsDirectory, InterventionRecord.FolderName(record.ClientName, record.StartedAt));
        Directory.CreateDirectory(record.Folder);
        Log((analysis ? "Bilan" : "Intervention") + $" pour « {(record.ClientName.Length > 0 ? record.ClientName : "client")} » sur {Environment.MachineName}.");
        record.FreeSpaceBefore = FreeSpaceC();

        int done = 0;
        try
        {
            foreach (var step in chosen)
            {
                ct.ThrowIfCancellationRequested();
                step.IsCurrent = true;
                Status = $"Étape {done + 1}/{chosen.Count} : {step.Title}…";
                Progress = (int)(100.0 * done / chosen.Count);
                try
                {
                    await RunStepAsync(step.Id, record, analysis, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    AppLog.Error($"Intervention : {step.Title}", ex);
                    Mark(step.Id, Severity.Critical, "Erreur : " + ex.Message);
                    Log($"{step.Title} : ERREUR {ex.Message}");
                }
                done++;
                SaveRecord(record);
            }
            Progress = 100;
            Status = "Rapport…";
        }
        catch (OperationCanceledException)
        {
            Log("Interrompu par le technicien.");
            Status = "Interrompu : le rapport reprend ce qui a été fait.";
        }
        finally
        {
            foreach (var s in Steps) s.IsCurrent = false;
            _main.Cleanup.Files.Unattended = false;
            _main.Adware.Unattended = false;
            _main.Debloat.Unattended = false;
        }

        record.FreeSpaceAfter = FreeSpaceC();
        record.FinishedAt = DateTime.Now;
        await GenerateReportAsync(record, open: true);
        IsRunning = false;
        RefreshHistory();
    }

    private async Task RunStepAsync(string id, InterventionRecord r, bool analysis, CancellationToken ct)
    {
        switch (id)
        {
            case "diag1":
            case "diag2":
            {
                var after = id == "diag2";
                _main.Diagnostic.ClientName = r.ClientName;
                await _main.Diagnostic.RunCommand.ExecuteAsync(null);
                var rep = _main.Diagnostic.Report;
                if (rep is null) { Mark(id, Severity.Warning, "Diagnostic indisponible (voir la page Diagnostic)."); return; }
                if (!after)
                {
                    r.ScoreBefore = rep.Score;
                    r.ProblemsBefore = InterventionRecord.Summarize(rep);
                    r.MachineTitle = rep.MachineTitle;
                    r.Windows = rep.WindowsVersion;
                    r.HardwareSummary = rep.HardwareSummary;
                }
                else
                {
                    r.ScoreAfter = rep.Score;
                    r.ProblemsAfter = InterventionRecord.Summarize(rep);
                }
                var name = after ? "Diagnostic-apres" : analysis ? "Diagnostic" : "Diagnostic-avant";
                await _main.Diagnostic.SaveAsync(rep, r.Folder, Path.Combine(r.Folder, name + ".pdf"));
                MoveIfExists(Path.Combine(r.Folder, "diagnostic.json"), Path.Combine(r.Folder, name.ToLowerInvariant() + ".json"));
                var crit = rep.Problems.Count(p => p.Severity == Severity.Critical);
                var warn = rep.Problems.Count(p => p.Severity == Severity.Warning);
                Mark(id, HealthScore.Level(rep.Score), $"Score {rep.Score}/100 — {crit} urgent(s), {warn} à surveiller");
                Log($"Diagnostic {(after ? "final" : "initial")} : {rep.Score}/100 ({crit} urgent(s), {warn} à surveiller).");
                return;
            }

            case "restore":
            {
                var err = await _services.EnsureRestorePointAsync();
                Mark(id, err is null ? Severity.Ok : Severity.Warning, err is null ? "Créé" : "Non créé : " + err);
                Log(err is null ? "Point de restauration créé." : "Point de restauration non créé : " + err);
                return;
            }

            case "cleanup":
            {
                var files = _main.Cleanup.Files;
                await files.AnalyzeCommand.ExecuteAsync(null);
                var bytes = files.Categories.Where(c => c.IsSelected).Sum(c => c.Category.Analysis?.Bytes ?? 0);
                if (analysis)
                {
                    r.FreedBytes = bytes;
                    if (bytes > 100L << 20)
                        r.Proposals.Add(new("Nettoyage des fichiers inutiles", $"{Units.FormatBytes(bytes)} récupérables (temporaires, caches, corbeille…).", Severity.Info));
                    Mark(id, Severity.Ok, $"{Units.FormatBytes(bytes)} récupérables");
                    Log($"Nettoyage (analyse) : {Units.FormatBytes(bytes)} récupérables.");
                    return;
                }
                files.Unattended = true;
                await files.CleanCommand.ExecuteAsync(null);
                files.Unattended = false;
                r.FreedBytes += files.LastFreed;
                r.Actions.Add(new("Nettoyage des fichiers inutiles", $"{Units.FormatBytes(files.LastFreed)} libérés.", Severity.Ok));
                Mark(id, Severity.Ok, $"{Units.FormatBytes(files.LastFreed)} libérés");
                Log($"Nettoyage : {Units.FormatBytes(files.LastFreed)} libérés.");
                return;
            }

            case "adware":
            {
                var adw = _main.Adware;
                await adw.ScanAsync();
                var bad = adw.Detections.Where(d => d.Severity >= Severity.Warning).ToList();
                var selected = adw.Detections.Count(d => d.IsSelected && d.CanAct);
                var advised = adw.Repairs.Where(x => x.Advised).ToList();
                foreach (var rep in advised)
                    r.ProblemsBefore.Add(new FindingSummary("repair." + rep.Info.Kind, Severity.Warning, rep.Title + " conseillé", rep.Finding));
                if (analysis || selected == 0)
                {
                    if (bad.Count > 0)
                        r.Proposals.Add(new("Suppression des logiciels indésirables",
                            $"{bad.Count} élément(s) : {string.Join(", ", bad.Select(b => b.Name).Distinct().Take(6))}.", Severity.Warning));
                    Mark(id, bad.Count == 0 ? Severity.Ok : Severity.Warning, bad.Count == 0 ? "Rien d'indésirable" : $"{bad.Count} élément(s) trouvé(s)");
                    if (!analysis) r.Actions.Add(new("Recherche de logiciels indésirables", bad.Count == 0 ? "Aucun logiciel indésirable trouvé." : $"{bad.Count} élément(s) à vérifier, laissés en place.", Severity.Ok));
                    Log($"Anti-adware : {adw.Status}");
                    return;
                }
                var names = adw.Detections.Where(d => d.IsSelected && d.CanAct).Select(d => d.Name).Distinct().Take(8).ToList();
                adw.Unattended = true;
                await adw.TreatCommand.ExecuteAsync(null);
                adw.Unattended = false;
                var (doneCount, errors) = adw.LastTreatment;
                r.Actions.Add(new("Suppression des logiciels indésirables",
                    $"{doneCount} élément(s) retiré(s) : {string.Join(", ", names)}" + (errors > 0 ? $" ({errors} à finir à la main)" : "") + ". Mis en quarantaine, restaurables.",
                    errors > 0 ? Severity.Warning : Severity.Ok));
                Mark(id, errors > 0 ? Severity.Warning : Severity.Ok, $"{doneCount} élément(s) traité(s)");
                Log($"Anti-adware : {doneCount} traité(s), {errors} erreur(s).");
                return;
            }

            case "debloat":
            {
                var db = _main.Debloat;
                await db.EnsureScannedAsync();
                var profile = db.Profiles.FirstOrDefault(p => p.Name == SelectedProfile) ?? db.Profiles.First();
                db.LoadProfileCommand.Execute(profile);
                var todo = db.Rows.Where(x => x.IsSelected).ToList();
                if (analysis || todo.Count == 0)
                {
                    if (todo.Count > 0)
                        r.Proposals.Add(new("Optimisation de Windows", $"{todo.Count} réglage(s) : {string.Join(", ", todo.Select(t => t.Title).Take(6))}…", Severity.Info));
                    Mark(id, Severity.Ok, todo.Count == 0 ? "Déjà optimisé" : $"{todo.Count} réglage(s) applicable(s)");
                    if (!analysis) r.Actions.Add(new("Optimisation de Windows", "Déjà optimisé : rien à changer.", Severity.Ok));
                    Log($"Debloat : {todo.Count} réglage(s) applicable(s) (profil « {profile.Name} »).");
                    return;
                }
                db.Unattended = true;
                await db.ApplyCommand.ExecuteAsync(null);
                db.Unattended = false;
                r.Actions.Add(new("Optimisation de Windows",
                    $"{db.LastApplied.Count} réglage(s) (profil « {profile.Name} ») : {string.Join(", ", db.LastApplied.Take(10))}{(db.LastApplied.Count > 10 ? "…" : "")}.",
                    db.LastApplied.Count > 0 ? Severity.Ok : Severity.Warning));
                Mark(id, Severity.Ok, $"{db.LastApplied.Count} réglage(s) appliqué(s)");
                Log($"Debloat : {db.LastApplied.Count} réglage(s) appliqué(s). {db.Status}");
                return;
            }

            case "details":
            {
                var det = _main.Details;
                await det.RefreshCommand.ExecuteAsync(null);
                r.DiskHealth = det.Disks.Select(d => $"{d.Model} : {d.Verdict}"
                    + (d.Info.FirstOrDefault(i => i.Label.StartsWith("Usure"))?.Value is { } w ? $" (usure {w.Split(' ')[0]} %)" : "")).ToList();
                foreach (var d in det.Disks.Where(d => d.VerdictSeverity >= Severity.Warning))
                    r.ProblemsBefore.Add(new FindingSummary("smart." + d.Model, d.VerdictSeverity, $"Disque {d.Model} : {d.Verdict}", "Sauvegarder les données ; envisager le remplacement du disque."));
                await det.TestConnectionCommand.ExecuteAsync(null);
                var worst = det.ConnectionSteps.Count == 0 ? Severity.Unknown : det.ConnectionSteps.Max(s => s.Severity);
                var speed = det.ConnectionSteps.FirstOrDefault(s => s.Name.StartsWith("Débit"))?.Result;
                if (!analysis) r.Actions.Add(new("Contrôle des disques et de la connexion",
                    string.Join(" ; ", r.DiskHealth) + (speed is null ? "" : $" ; Internet : {det.ConnectionStatus} ({speed})"),
                    det.Disks.Any(d => d.VerdictSeverity == Severity.Critical) ? Severity.Critical : worst == Severity.Critical ? Severity.Warning : Severity.Ok));
                Mark(id, det.Disks.Count == 0 ? Severity.Unknown : det.Disks.Max(d => d.VerdictSeverity), $"{det.Disks.Count} disque(s) ; {det.ConnectionStatus}");
                Log($"Disques : {string.Join(" ; ", r.DiskHealth)}. Connexion : {det.ConnectionStatus} {speed}");
                return;
            }

            case "stress":
            {
                var minutes = int.Parse(SelectedStressDuration.Split(' ')[0]);
                var res = await _main.Stress.RunAsync(StressTargets.Cpu | StressTargets.Ram | StressTargets.Gpu, TimeSpan.FromMinutes(minutes),
                    CpuMode.Vectoriel, ramPercent: 50, pattern: LoadPattern.Variable);
                r.StressVerdict = string.IsNullOrWhiteSpace(_main.Stress.Verdict) ? "Non réalisé" : _main.Stress.Verdict.TrimStart('✔', '⚠', '✖', ' ');
                r.StressSeverity = _main.Stress.VerdictSeverity;
                if (res is not null) r.StressLines = StressViewModel.Lines(res);
                if (r.StressSeverity >= Severity.Warning)
                    r.ProblemsBefore.Add(new FindingSummary("stress", r.StressSeverity, "Test de stabilité : " + r.StressVerdict,
                        "Vérifier le refroidissement (pâte thermique, ventilateurs, poussière) et la mémoire."));
                Mark(id, r.StressSeverity, r.StressVerdict);
                Log("Stress test : " + r.StressVerdict);
                return;
            }

            case "bench":
            {
                _main.Benchmark.Label = r.ClientName;
                var run = await _main.Benchmark.RunAsync();
                if (run is null || run.TotalScore <= 0) { Mark(id, Severity.Warning, "Non réalisé : " + _main.Benchmark.Status); return; }
                r.BenchTotal = run.TotalScore;
                r.BenchGraphics = run.GraphicsScore;
                r.BenchCpu = run.CpuScore;
                r.BenchTier = BenchmarkScoring.Tier(run.TotalScore);
                Mark(id, Severity.Ok, $"Score {run.TotalScore} — {r.BenchTier}");
                Log($"Benchmark : {run.TotalScore} (graphique {run.GraphicsScore}, processeur {run.CpuScore}).");
                return;
            }
        }
    }

    private static void MoveIfExists(string from, string to)
    {
        try { if (File.Exists(from)) File.Move(from, to, true); }
        catch (Exception ex) { AppLog.Warn("Renommage " + from, ex); }
    }

    private static long? FreeSpaceC()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    private void SaveRecord(InterventionRecord r)
    {
        try { File.WriteAllText(Path.Combine(r.Folder, "intervention.json"), r.Serialize(), Encoding.UTF8); }
        catch (Exception ex) { AppLog.Warn("Enregistrement de l'intervention", ex); }
    }

    private async Task GenerateReportAsync(InterventionRecord r, bool open)
    {
        r.Notes = Notes.Trim();
        SaveRecord(r);
        try
        {
            var company = _services.Settings.Company;
            var logo = string.IsNullOrWhiteSpace(company.LogoPath) ? null : Path.Combine(_services.Paths.BaseDirectory, company.LogoPath);
            var pdf = Path.Combine(r.Folder, r.Mode == InterventionMode.AnalyseSeule ? "Bilan.pdf" : "Rapport-intervention.pdf");
            await Task.Run(() => InterventionPdf.Generate(r, company, logo, pdf));
            File.WriteAllLines(Path.Combine(r.Folder, "journal.txt"), r.Log, Encoding.UTF8);
            LastPdf = pdf;
            Status = $"Terminé. Rapport : {pdf}";
            Log("Rapport enregistré : " + Path.GetFileName(pdf));
            if (open) Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Rapport d'intervention", ex);
            Status = "Rapport impossible : " + ex.Message;
        }
    }

    /// <summary>Refait le PDF (après avoir complété les remarques, par exemple).</summary>
    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private Task RegenerateAsync() => _record is null ? Task.CompletedTask : GenerateReportAsync(_record, open: true);

    [RelayCommand]
    private void Stop()
    {
        _cts?.Cancel();
        if (_main.Stress.IsRunning) _main.Stress.Abort();
        if (_main.Benchmark.IsRunning) _main.Benchmark.StopCommand.Execute(null);
        Status = "Arrêt demandé : l'étape en cours se termine…";
    }

    [RelayCommand]
    private void OpenFolder(PastIntervention? past)
    {
        var dir = past?.Record.Folder ?? (string.IsNullOrEmpty(LastPdf) ? _services.Paths.ClientsDirectory : Path.GetDirectoryName(LastPdf)!);
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private void OpenPdf(PastIntervention? past)
    {
        var pdf = past?.Pdf ?? LastPdf;
        if (string.IsNullOrEmpty(pdf) || !File.Exists(pdf)) { Status = "Aucun rapport PDF."; return; }
        try { Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true }); }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void RefreshHistory()
    {
        History.Clear();
        try
        {
            if (!Directory.Exists(_services.Paths.ClientsDirectory)) return;
            var list = new List<InterventionRecord>();
            foreach (var dir in Directory.EnumerateDirectories(_services.Paths.ClientsDirectory))
            {
                var file = Path.Combine(dir, "intervention.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var rec = InterventionRecord.Deserialize(File.ReadAllText(file));
                    if (rec is null) continue;
                    rec.Folder = dir;
                    list.Add(rec);
                }
                catch (Exception ex) { AppLog.Warn("Intervention illisible : " + file, ex); }
            }
            foreach (var rec in list.OrderByDescending(x => x.StartedAt).Take(30)) History.Add(new PastIntervention(rec));
        }
        catch (Exception ex) { AppLog.Warn("Historique des interventions", ex); }
    }
}
