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
    private readonly List<double> _cpuHistory = [];
    private readonly List<double> _gpuHistory = [];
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
    [ObservableProperty] private Severity _cpuTempSeverity = Severity.Unknown;
    [ObservableProperty] private Severity _gpuTempSeverity = Severity.Unknown;

    // ------------------------------------------------------------------ Résultat

    [ObservableProperty] private string _verdict = "";
    [ObservableProperty] private Severity _verdictSeverity = Severity.Unknown;
    public ObservableCollection<string> ResultLines { get; } = [];

    private bool CanStart() => !IsRunning && (TestCpu || TestRam || TestGpu);
    private bool CanStop() => IsRunning;

    private StressTargets Targets =>
        (TestCpu ? StressTargets.Cpu : 0) | (TestRam ? StressTargets.Ram : 0) | (TestGpu ? StressTargets.Gpu : 0);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var text = $"Lancer un stress test de {SelectedDuration} min ({Describe(Targets)}) ?\n\n"
                   + "Le PC va chauffer et ventiler fort. Fermez les documents ouverts ; un portable doit être sur secteur.\n\n"
                   + LimitsText;
        if (MessageBox.Show(text, "Stress test", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await RunAsync(Targets, TimeSpan.FromMinutes(SelectedDuration), SelectedCpuMode.StartsWith("Vectoriel") ? CpuMode.Vectoriel : CpuMode.Scalaire);
    }

    /// <summary>Déroulement complet (aussi utilisé par le test automatique, sans confirmation).</summary>
    public async Task<StressResult?> RunAsync(StressTargets targets, TimeSpan duration, CpuMode mode, int ramPercent = 70)
    {
        if (IsRunning) return null;
        ResultLines.Clear();
        Verdict = "";
        _cpuHistory.Clear();
        _gpuHistory.Clear();
        IsRunning = true;
        Status = "Vérification des capteurs…";
        _start = DateTime.Now;

        var engine = new StressEngine(new StressOptions(targets, mode, duration, Limits, ramPercent));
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
    }

    private void OnSample(StressSample s)
    {
        CpuTemp = s.CpuTemp is double c ? $"{c:0} °C" : "—";
        GpuTemp = s.GpuTemp is double g ? $"{g:0} °C" : "—";
        CpuClock = s.CpuClockMhz is double f ? $"{f:0} MHz" : "—";
        CpuPower = s.CpuPowerW is double p ? $"{p:0} W" : "—";
        CpuTempSeverity = Grade(s.CpuTemp, Limits.CpuTempMax);
        GpuTempSeverity = Grade(s.GpuTemp, Limits.GpuTempMax);
        if (s.CpuTemp is double ct) { _cpuHistory.Add(ct); if (_cpuHistory.Count > 300) _cpuHistory.RemoveAt(0); CpuTempHistory = [.. _cpuHistory]; }
        if (s.GpuTemp is double gt) { _gpuHistory.Add(gt); if (_gpuHistory.Count > 300) _gpuHistory.RemoveAt(0); GpuTempHistory = [.. _gpuHistory]; }
    }

    private static Severity Grade(double? t, double max) => t switch
    {
        null => Severity.Unknown,
        _ when t >= max - 5 => Severity.Critical,
        _ when t >= max - 15 => Severity.Warning,
        _ => Severity.Ok,
    };

    private static string Describe(StressTargets t) =>
        string.Join(" + ", new[] { t.HasFlag(StressTargets.Cpu) ? "processeur" : null, t.HasFlag(StressTargets.Ram) ? "mémoire" : null, t.HasFlag(StressTargets.Gpu) ? "carte graphique" : null }
            .Where(x => x is not null));

    private void ShowResult(StressResult r)
    {
        foreach (var line in Lines(r)) ResultLines.Add(line);
        var throttle = r.Stats.Throttling(out var throttleText);
        (Verdict, VerdictSeverity) = r.Reason.Kind switch
        {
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
        if (s.Throttling(out var th)) lines.Add($"Baisse de fréquence : {th}");
        return lines;
    }
}
