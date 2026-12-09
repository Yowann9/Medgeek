using Medgeek.Core.Benchmark;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;
using Medgeek.Core.Stress;

namespace Medgeek.Stress;

/// <summary>Avancement du benchmark (pour l'interface).</summary>
public sealed record BenchProgress(string Test, int Index, int Count, double Seconds, double Duration, double CurrentFps);

/// <summary>
/// Déroulement du benchmark : 2 tests graphiques puis 1 test processeur, avec la même
/// surveillance de sécurité que les stress tests (températures, capteurs muets).
/// </summary>
public sealed class BenchmarkRunner : IDisposable
{
    private static readonly SceneSettings Gt1 = new("Test graphique 1 — géométrie", 1000, 20, 0, 2);
    private static readonly SceneSettings Gt2 = new("Test graphique 2 — éclairage et effets", 160, 200, 8, 12);

    private readonly StressLimits _limits;
    private readonly CancellationTokenSource _cts = new();
    private SafetyMonitor? _monitor;
    private StopReason? _stop;
    private double? _cpuMax, _gpuMax;

    public BenchmarkRunner(StressLimits limits) => _limits = limits.Sanitized();

    public TimeSpan Warmup { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan TestDuration { get; init; } = TimeSpan.FromSeconds(20);

    public event Action<BenchProgress>? Progress;
    /// <summary>Image d'aperçu BGRA (GraphicsBench.PreviewWidth × PreviewHeight).</summary>
    public event Action<byte[]>? Preview;

    public static int PreviewWidth => GraphicsBench.PreviewWidth;
    public static int PreviewHeight => GraphicsBench.PreviewHeight;

    /// <summary>À appeler à chaque relevé des capteurs.</summary>
    public void OnSensors(IReadOnlyList<SensorReading> readings)
    {
        var cpu = SensorSummary.CpuTemperature(readings)?.Value;
        var gpu = SensorSummary.GpuTemperature(readings)?.Value;
        if (cpu is double c) _cpuMax = Math.Max(_cpuMax ?? c, c);
        if (gpu is double g) _gpuMax = Math.Max(_gpuMax ?? g, g);
        if (_monitor?.Evaluate(new StressSample(DateTime.Now, cpu, gpu, null, null, null, null)) is { } stop) Stop(stop);
    }

    public void Stop(StopReason reason)
    {
        if (_stop is not null) return;
        _stop = reason;
        AppLog.Info($"Benchmark arrêté : {reason.Message}");
        _cts.Cancel();
    }

    public void StopByUser() => Stop(new StopReason(StopKind.Utilisateur, "Arrêté par l'utilisateur."));

    public async Task<BenchmarkRun> RunAsync(string cpuName, string gpuName, string ram)
    {
        var run = new BenchmarkRun
        {
            Date = DateTime.Now, Machine = Environment.MachineName, Cpu = cpuName, Gpu = gpuName, Ram = ram,
        };
        var total = Warmup * 3 + TestDuration * 3 + TimeSpan.FromMinutes(2);
        _monitor = new SafetyMonitor(_limits, StressTargets.Cpu | StressTargets.Gpu, DateTime.Now, total);
        var ct = _cts.Token;

        // Minuterie de sécurité (capteurs muets), en parallèle des tests
        var watchdog = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(500, ct); } catch (OperationCanceledException) { return; }
                if (_monitor.CheckClock(DateTime.Now) is { Kind: not StopKind.Termine and not StopKind.DureeMax } stop) Stop(stop);
            }
        });

        try
        {
            await Task.Run(() =>
            {
                using var gfx = new GraphicsBench();
                gfx.Initialize();
                if (string.IsNullOrWhiteSpace(run.Gpu)) run.Gpu = gfx.AdapterName;
                int i = 0;
                foreach (var scene in new[] { Gt1, Gt2 })
                {
                    i++;
                    var index = i;
                    var (frames, seconds) = gfx.Run(scene, Warmup, TestDuration, ct,
                        bytes => Preview?.Invoke(bytes),
                        (s, fps) => Progress?.Invoke(new BenchProgress(scene.Name, index, 3, s, TestDuration.TotalSeconds, fps)));
                    run.Tests.Add(new BenchTestResult(scene.Name, frames / seconds, frames, seconds));
                    AppLog.Info($"Benchmark — {scene.Name} : {frames / seconds:0.0} i/s");
                }
            }, ct);

            await Task.Run(() =>
            {
                const string name = "Test processeur — simulation physique";
                var cpu = new CpuBench();
                var (frames, seconds) = cpu.Run(Warmup, TestDuration, ct,
                    (s, fps) => Progress?.Invoke(new BenchProgress(name, 3, 3, s, TestDuration.TotalSeconds, fps)));
                run.Tests.Add(new BenchTestResult(name, frames / seconds, frames, seconds));
                AppLog.Info($"Benchmark — {name} : {frames / seconds:0.0} étapes/s");
            }, ct);

            run.GraphicsScore = BenchmarkScoring.Graphics(run.Tests[0].Fps, run.Tests[1].Fps);
            run.CpuScore = BenchmarkScoring.Cpu(run.Tests[2].Fps);
            run.TotalScore = BenchmarkScoring.Total(run.GraphicsScore, run.CpuScore);
        }
        catch (OperationCanceledException)
        {
            run.Valid = false;
            run.Note = _stop?.Message ?? "Interrompu.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark", ex);
            run.Valid = false;
            run.Note = "Erreur : " + ex.Message;
        }
        finally
        {
            _cts.Cancel();
            await watchdog;
        }
        run.CpuTempMax = _cpuMax;
        run.GpuTempMax = _gpuMax;
        AppLog.Info($"Benchmark : global {run.TotalScore}, graphique {run.GraphicsScore}, processeur {run.CpuScore}, valable : {run.Valid}");
        return run;
    }

    public void Dispose() => _cts.Dispose();
}
