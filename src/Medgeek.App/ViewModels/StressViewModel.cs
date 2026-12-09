using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;
using Medgeek.Core.Stress;
using Medgeek.Stress;

namespace Medgeek.App.ViewModels;

/// <summary>Page Stress tests : charge CPU / RAM / GPU avec arrêt automatique de sécurité.</summary>
public sealed partial class StressViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _services;
    private StressEngine? _engine;
    private DateTime _start;
    private readonly List<double> _cpuTempH = [], _gpuTempH = [], _clockH = [], _powerH = [], _cpuLoadH = [], _gpuLoadH = [];
    private System.Windows.Threading.DispatcherTimer? _timer;

    public StressViewModel(AppServices services)
    {
        _services = services;
        // Les relevés arrivent sur le thread des capteurs : on les transmet au moteur (sécurité) sans passer par l'interface
        _services.Sensors.Updated += r => _engine?.OnSensors(r);
    }

    public StressLimits Limits => _services.Settings.Stress;
    public string LimitsText => $"Arrêt automatique : processeur ≥ {Limits.CpuTempMax:0} °C, carte graphique ≥ {Limits.GpuTempMax:0} °C, " +
                                $"capteur muet {Limits.SensorTimeoutSeconds} s, erreur de calcul ou mémoire, durée max {Limits.MaxMinutes} min (réglable dans settings.json).";

    // ------------------------------------------------------------------ Choix

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand))] private bool _testCpu = true;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand))] private bool _testRam;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand))] private bool _testGpu;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand))] private bool _testVram;

    public IReadOnlyList<string> DataSizes { get; } = ["Petit (cœurs et cache L1/L2)", "Grand (cache L3 et contrôleur mémoire)"];
    [ObservableProperty] private string _selectedDataSize = "Petit (cœurs et cache L1/L2)";

    public IReadOnlyList<string> Patterns { get; } = ["Constante", "Variable (pics de charge)"];
    [ObservableProperty] private string _selectedPattern = "Constante";

    [ObservableProperty] private bool _stopOnError = true;

    public IReadOnlyList<string> Presets { get; } = ["Processeur", "Mémoire vive", "Carte graphique", "VRAM", "Alimentation (CPU + GPU)", "PC complet"];

    /// <summary>Préréglages façon OCCT.</summary>
    [RelayCommand]
    private void ApplyPreset(string? preset)
    {
        if (IsRunning || preset is null) return;
        TestCpu = preset is "Processeur" or "Alimentation (CPU + GPU)" or "PC complet";
        TestRam = preset is "Mémoire vive" or "PC complet";
        TestGpu = preset is "Carte graphique" or "Alimentation (CPU + GPU)" or "PC complet";
        TestVram = preset is "VRAM";
        SelectedCpuMode = CpuModes[0];
        SelectedDataSize = preset == "Alimentation (CPU + GPU)" ? DataSizes[1] : DataSizes[0];
        SelectedPattern = preset == "Alimentation (CPU + GPU)" ? Patterns[1] : Patterns[0];
        Status = $"Préréglage « {preset} » : ajustez si besoin puis « Démarrer ».";
    }

    public IReadOnlyList<string> CpuModes { get; } = ["Vectoriel (AVX) — chauffe maximale", "Scalaire (sans AVX) — charge réaliste"];
    [ObservableProperty] private string _selectedCpuMode = "Vectoriel (AVX) — chauffe maximale";

    public IReadOnlyList<int> Durations { get; } = [1, 5, 10, 15, 30, 60];
    [ObservableProperty] private int _selectedDuration = 10;

    // ------------------------------------------------------------------ Suivi

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))] private bool _isRunning;
    [ObservableProperty] private string _status = "Choisissez les composants et la durée, puis « Démarrer ».";
    [ObservableProperty] private string _cpuTemp = "—";
    [ObservableProperty] private string _gpuTemp = "—";
    [ObservableProperty] private string _cpuClock = "—";
    [ObservableProperty] private string _cpuPower = "—";
    [ObservableProperty] private string _elapsed = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private double[]? _cpuTempHistory;
    [ObservableProperty] private double[]? _gpuTempHistory;
    [ObservableProperty] private double[]? _clockHistory;
    [ObservableProperty] private double[]? _powerHistory;
    [ObservableProperty] private double[]? _cpuLoadHistory;
    [ObservableProperty] private double[]? _gpuLoadHistory;
    [ObservableProperty] private string _errorCount = "0";
    public ObservableCollection<string> Errors { get; } = [];
    [ObservableProperty] private string _reportPath = "";
    [ObservableProperty] private Severity _cpuTempSeverity = Severity.Unknown;
    [ObservableProperty] private Severity _gpuTempSeverity = Severity.Unknown;

    // ------------------------------------------------------------------ Résultat

    [ObservableProperty] private string _verdict = "";
    [ObservableProperty] private Severity _verdictSeverity = Severity.Unknown;
    public ObservableCollection<string> ResultLines { get; } = [];

    private bool CanStart() => !IsRunning && (TestCpu || TestRam || TestGpu || TestVram);
    private bool CanStop() => IsRunning;

    private StressTargets Targets =>
        (TestCpu ? StressTargets.Cpu : 0) | (TestRam ? StressTargets.Ram : 0) | (TestGpu ? StressTargets.Gpu : 0) | (TestVram ? StressTargets.Vram : 0);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var text = $"Lancer un stress test de {SelectedDuration} min ({Describe(Targets)}) ?\n\n"
                   + "Le PC va chauffer et ventiler fort. Fermez les documents ouverts ; un portable doit être sur secteur.\n\n"
                   + LimitsText;
        if (MessageBox.Show(text, "Stress test", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await RunAsync(Targets, TimeSpan.FromMinutes(SelectedDuration), SelectedCpuMode.StartsWith("Vectoriel") ? CpuMode.Vectoriel : CpuMode.Scalaire,
            data: SelectedDataSize.StartsWith("Grand") ? CpuDataSize.Grand : CpuDataSize.Petit,
            pattern: SelectedPattern.StartsWith("Variable") ? LoadPattern.Variable : LoadPattern.Constante,
            stopOnError: StopOnError);
    }

    /// <summary>Déroulement complet (aussi utilisé par le test automatique, sans confirmation).</summary>
    public async Task<StressResult?> RunAsync(StressTargets targets, TimeSpan duration, CpuMode mode, int ramPercent = 70,
        CpuDataSize data = CpuDataSize.Petit, LoadPattern pattern = LoadPattern.Constante, bool stopOnError = true)
    {
        if (IsRunning) return null;
        ResultLines.Clear();
        Errors.Clear();
        ErrorCount = "0";
        Verdict = "";
        ReportPath = "";
        foreach (var l in new[] { _cpuTempH, _gpuTempH, _clockH, _powerH, _cpuLoadH, _gpuLoadH }) l.Clear();
        IsRunning = true;
        Status = "Vérification des capteurs…";
        _start = DateTime.Now;

        var engine = new StressEngine(new StressOptions(targets, mode, duration, Limits, ramPercent, data, pattern, stopOnError));
        engine.Sampled += s => Application.Current?.Dispatcher.BeginInvoke(new Action(() => OnSample(s)));
        _engine = engine;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick(duration);
        _timer.Start();

        StressResult? result = null;
        try
        {
            Status = $"Test en cours : {Describe(targets)}…";
            result = await engine.RunAsync();
            _services.StressResults.Add(result);
            ShowResult(result);
            ReportPath = SaveReport(result, Verdict);
        }
        catch (Exception ex)
        {
            AppLog.Error("Stress test", ex);
            Verdict = "Erreur : " + ex.Message;
            VerdictSeverity = Severity.Critical;
        }
        finally
        {
            _timer?.Stop();
            _engine = null;
            engine.Dispose();
            IsRunning = false;
            Status = "Test terminé.";
        }
        return result;
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _engine?.StopByUser();

    /// <summary>Arrêt d'urgence (fermeture de Medgeek).</summary>
    public void Abort() => _engine?.StopByUser();

    private void Tick(TimeSpan duration)
    {
        var e = DateTime.Now - _start;
        var planned = duration > TimeSpan.FromMinutes(Limits.MaxMinutes) ? TimeSpan.FromMinutes(Limits.MaxMinutes) : duration;
        Elapsed = $"{e:mm\\:ss} / {planned:mm\\:ss}";
        Progress = Math.Clamp(e.TotalSeconds / Math.Max(1, planned.TotalSeconds) * 100, 0, 100);
        var errors = _engine?.Errors;
        if (errors is not null && errors.Count != Errors.Count)
        {
            foreach (var err in errors.Skip(Errors.Count)) Errors.Add($"{err.Time:HH:mm:ss}  {err.Component} — {err.Detail}");
            ErrorCount = errors.Count.ToString(Fr);
        }
    }

    private void OnSample(StressSample s)
    {
        CpuTemp = s.CpuTemp is double c ? $"{c:0} °C" : "—";
        GpuTemp = s.GpuTemp is double g ? $"{g:0} °C" : "—";
        CpuClock = s.CpuClockMhz is double f ? $"{f:0} MHz" : "—";
        CpuPower = s.CpuPowerW is double p ? $"{p:0} W" : "—";
        CpuTempSeverity = Grade(s.CpuTemp, Limits.CpuTempMax);
        GpuTempSeverity = Grade(s.GpuTemp, Limits.GpuTempMax);
        Push(_cpuTempH, s.CpuTemp); CpuTempHistory = [.. _cpuTempH];
        Push(_gpuTempH, s.GpuTemp); GpuTempHistory = [.. _gpuTempH];
        Push(_clockH, s.CpuClockMhz); ClockHistory = [.. _clockH];
        Push(_powerH, s.CpuPowerW); PowerHistory = [.. _powerH];
        Push(_cpuLoadH, s.CpuLoad); CpuLoadHistory = [.. _cpuLoadH];
        Push(_gpuLoadH, s.GpuLoad); GpuLoadHistory = [.. _gpuLoadH];
    }

    private static void Push(List<double> list, double? v)
    {
        list.Add(v ?? double.NaN);
        if (list.Count > 7200) list.RemoveAt(0); // 2 h à une mesure par seconde
    }

    private static Severity Grade(double? t, double max) => t switch
    {
        null => Severity.Unknown,
        _ when t >= max - 5 => Severity.Critical,
        _ when t >= max - 15 => Severity.Warning,
        _ => Severity.Ok,
    };

    private static string Describe(StressTargets t) =>
        string.Join(" + ", new[]
        {
            t.HasFlag(StressTargets.Cpu) ? "processeur" : null, t.HasFlag(StressTargets.Ram) ? "mémoire" : null,
            t.HasFlag(StressTargets.Gpu) ? "carte graphique" : null, t.HasFlag(StressTargets.Vram) ? "VRAM" : null,
        }.Where(x => x is not null));

    private void ShowResult(StressResult r)
    {
        foreach (var line in Lines(r)) ResultLines.Add(line);
        var throttle = r.Stats.Throttling(out var throttleText);
        (Verdict, VerdictSeverity) = r.Reason.Kind switch
        {
            StopKind.Termine or StopKind.DureeMax or StopKind.Utilisateur when r.Errors.Count > 0 =>
                ($"✖ Instable : {r.Errors.Count} erreur(s) pendant le test. Première : {r.Errors[0].Component} — {r.Errors[0].Detail}", Severity.Critical),
            StopKind.Termine or StopKind.DureeMax when throttle =>
                ($"⚠ Stable, mais le processeur ralentit en chauffant ({throttleText}) : refroidissement à vérifier.", Severity.Warning),
            StopKind.Termine or StopKind.DureeMax =>
                ($"✔ Stable : aucun problème pendant {r.Elapsed.TotalMinutes:0.#} min.", Severity.Ok),
            StopKind.Utilisateur => ($"Arrêté par l'utilisateur après {r.Elapsed.TotalMinutes:0.#} min, sans problème jusque-là.", Severity.Info),
            StopKind.CapteurMuet when r.Stats.Count == 0 => ("Test refusé : " + r.Reason.Message, Severity.Warning),
            _ => ("✖ " + r.Reason.Message, Severity.Critical),
        };
        AppLog.Info($"Stress test — {Verdict}");
    }

    private string ReportsFolder => System.IO.Path.Combine(_services.Paths.LogsDirectory, "stress");

    /// <summary>Rapport texte + relevés seconde par seconde (CSV, ouvrable dans Excel) dans logs\stress.</summary>
    private string SaveReport(StressResult r, string verdict)
    {
        try
        {
            System.IO.Directory.CreateDirectory(ReportsFolder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var txt = System.IO.Path.Combine(ReportsFolder, $"stress-{stamp}.txt");
            var csv = System.IO.Path.Combine(ReportsFolder, $"stress-{stamp}.csv");
            System.IO.File.WriteAllLines(txt, new[] { $"Medgeek — stress test du {DateTime.Now:dd/MM/yyyy HH:mm} sur {Environment.MachineName}", verdict, "" }.Concat(Lines(r)),
                System.Text.Encoding.UTF8);
            var sb = new System.Text.StringBuilder("Heure;Temp CPU (°C);Temp GPU (°C);Fréquence CPU (MHz);Charge CPU (%);Puissance CPU (W);Charge GPU (%)\r\n");
            string F(double? v) => v is double d ? d.ToString("0.#", Fr) : "";
            foreach (var x in r.Stats.Samples)
                sb.Append($"{x.Time:HH:mm:ss};{F(x.CpuTemp)};{F(x.GpuTemp)};{F(x.CpuClockMhz)};{F(x.CpuLoad)};{F(x.CpuPowerW)};{F(x.GpuLoad)}\r\n");
            System.IO.File.WriteAllText(csv, sb.ToString(), new System.Text.UTF8Encoding(true));
            return txt;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Rapport de stress test", ex);
            return "";
        }
    }

    [RelayCommand]
    private void OpenReports()
    {
        try
        {
            System.IO.Directory.CreateDirectory(ReportsFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ReportsFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Ouverture des rapports de stress", ex); }
    }

    /// <summary>Détail chiffré du résultat (repris dans le rapport).</summary>
    public static List<string> Lines(StressResult r)
    {
        var s = r.Stats;
        var lines = new List<string>
        {
            $"Composants : {Describe(r.Options.Targets)} ; durée {r.Elapsed:mm\\:ss} ; arrêt : {r.Reason.Message}",
        };
        if (s.CpuTempMax is double ct) lines.Add($"Processeur : {ct:0} °C au maximum" + (s.CpuPowerMax is double pw ? $", {pw:0} W" : "")
                                                 + (s.CpuClockAvg is double ca ? $", fréquence moyenne {ca:0} MHz (mini {s.CpuClockMin:0})" : ""));
        if (r.CpuThreads > 0) lines.Add($"Calcul : {r.CpuThreads} fils, {r.CpuChecks.ToString("N0", Fr)} calculs vérifiés ({(r.Options.CpuMode == CpuMode.Vectoriel ? "vectoriel/AVX" : "scalaire")})");
        if (r.RamBytes > 0) lines.Add($"Mémoire : {r.RamBytes / (1024.0 * 1024 * 1024):0.0} Go testés, {r.RamPasses} passage(s) complet(s)");
        if (r.GpuName is not null) lines.Add($"Carte graphique : {r.GpuName}" + (s.GpuTempMax is double gt ? $", {gt:0} °C au maximum" : "") + $", {r.GpuBatches.ToString("N0", Fr)} lots de calcul");
        if (r.VramBytes > 0) lines.Add($"VRAM : {r.VramBytes / (1024.0 * 1024 * 1024):0.0} Go testés, {r.VramPasses} passage(s) complet(s)");
        lines.Add($"Options : calcul {(r.Options.CpuMode == CpuMode.Vectoriel ? "vectoriel" : "scalaire")}, données {(r.Options.CpuData == CpuDataSize.Grand ? "grandes" : "petites")}, " +
                  $"charge {(r.Options.Pattern == LoadPattern.Variable ? "variable" : "constante")}, {(r.Options.StopOnError ? "arrêt à la première erreur" : "erreurs comptées")}, " +
                  $"surveillance WHEA {(r.WheaMonitored ? "active" : "indisponible")}");
        if (s.Throttling(out var th)) lines.Add($"Baisse de fréquence : {th}");
        lines.Add(r.Errors.Count == 0 ? "Erreurs : aucune" : $"Erreurs : {r.Errors.Count}");
        foreach (var e in r.Errors.Take(20)) lines.Add($"   {e.Time:HH:mm:ss} {e.Component} — {e.Detail}");
        return lines;
    }
}
