using System.Diagnostics;
using System.Runtime.InteropServices;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;
using Medgeek.Core.Stress;

namespace Medgeek.Stress;

/// <param name="RamPercent">Part de la mémoire libre à tester (une marge est toujours laissée à Windows).</param>
/// <param name="StopOnError">Arrêter à la première erreur (sinon : compter les erreurs, comme OCCT, sauf surchauffe).</param>
public sealed record StressOptions(
    StressTargets Targets,
    CpuMode CpuMode,
    TimeSpan Duration,
    StressLimits Limits,
    int RamPercent = 70,
    CpuDataSize CpuData = CpuDataSize.Petit,
    LoadPattern Pattern = LoadPattern.Constante,
    bool StopOnError = true);

public sealed record StressResult(
    StopReason Reason,
    StressStats Stats,
    TimeSpan Elapsed,
    StressOptions Options,
    int CpuThreads,
    long CpuChecks,
    long RamBytes,
    int RamPasses,
    string? GpuName,
    long GpuBatches,
    long VramBytes,
    int VramPasses,
    bool WheaMonitored,
    IReadOnlyList<StressError> Errors);

/// <summary>
/// Moteur des stress tests. Sécurité avant tout :
/// <list type="bullet">
/// <item>refus de démarrer sans température lisible ;</item>
/// <item>arrêt automatique sur seuil de température, capteur muet, erreur de calcul / mémoire / GPU, durée maximale ;</item>
/// <item>threads de charge en priorité basse (l'interface et le bouton Arrêter restent réactifs) ;</item>
/// <item>arrêt garanti à la fermeture de Medgeek (threads d'arrière-plan + annulation).</item>
/// </list>
/// </summary>
public sealed class StressEngine : IDisposable
{
    private readonly StressOptions _options;
    private readonly StressStats _stats = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private SafetyMonitor? _monitor;
    private StopReason? _reason;
    private StressSample? _last;
    private long _cpuChecks;
    private long _ramBytes;
    private int _ramPasses;
    private GpuStress? _gpu;
    private VramTest? _vram;
    private WheaWatcher? _whea;
    private readonly List<StressError> _errors = [];
    private DateTime _loadStart;
    private long _vramBytes;
    private int _vramPasses;

    /// <summary>Erreurs relevées jusqu'ici (copie).</summary>
    public IReadOnlyList<StressError> Errors { get { lock (_gate) return [.. _errors]; } }

    /// <summary>Phase de charge (vrai) ou de repos (charge variable).</summary>
    private bool Active() => _options.Pattern == LoadPattern.Constante || LoadSchedule.IsActive(DateTime.Now - _loadStart);

    /// <summary>
    /// Erreur matérielle ou de calcul : notée, et le test s'arrête si l'option est cochée.
    /// Les surchauffes, elles, arrêtent TOUJOURS le test (voir SafetyMonitor).
    /// </summary>
    private void ReportError(string component, string detail, StopKind kind)
    {
        lock (_gate)
        {
            if (_errors.Count < 1000) _errors.Add(new StressError(DateTime.Now, component, detail));
        }
        AppLog.Warn($"Stress test — {component} : {detail}");
        if (_options.StopOnError) Stop(new StopReason(kind, $"{component} : {detail}"));
    }

    public StressEngine(StressOptions options) => _options = options with { Limits = options.Limits.Sanitized() };

    /// <summary>Nouveau relevé pendant le test (thread des capteurs).</summary>
    public event Action<StressSample>? Sampled;

    public bool IsRunning => _monitor is not null && _reason is null;

    public StressSample? Last => _last;

    // =====================================================================================
    // Capteurs
    // =====================================================================================

    /// <summary>À appeler à chaque mise à jour des capteurs (même avant le démarrage).</summary>
    public void OnSensors(IReadOnlyList<SensorReading> readings)
    {
        // Fréquences des cœurs : « Core #1 » (AMD) ou « CPU Core #1 » (Intel), hors fréquence du bus
        var cpuClocks = readings.Where(r => r.Category == HardwareCategory.Cpu && r.Kind == SensorKind.Clock
                                            && r.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)
                                            && !r.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase) && r.Value is > 0)
                                .Select(r => r.Value!.Value).ToList();
        // Charge GPU : capteur « GPU Core » en priorité, sinon le plus haut des capteurs de charge (borné à 100 %)
        var gpuLoads = readings.Where(r => r.Category == HardwareCategory.Gpu && r.Kind == SensorKind.Load && r.Value is not null).ToList();
        var gpuLoad = Math.Min(100, gpuLoads.FirstOrDefault(r => r.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))?.Value
                                    ?? gpuLoads.Select(r => r.Value!.Value).DefaultIfEmpty().Max());
        var sample = new StressSample(
            DateTime.Now,
            SensorSummary.CpuTemperature(readings)?.Value,
            SensorSummary.GpuTemperature(readings)?.Value,
            cpuClocks.Count > 0 ? cpuClocks.Average() : null,
            SensorSummary.CpuLoad(readings)?.Value,
            SensorSummary.CpuPower(readings)?.Value,
            gpuLoad > 0 ? gpuLoad : null);
        _last = sample;

        var monitor = _monitor;
        if (monitor is null || _reason is not null) return;
        lock (_gate) _stats.Add(sample);
        Sampled?.Invoke(sample);
        if (monitor.Evaluate(sample) is { } stop) Stop(stop);
    }

    /// <summary>Arrêt (sécurité, erreur, fin ou utilisateur). Seul le premier motif est retenu.</summary>
    public void Stop(StopReason reason)
    {
        lock (_gate)
        {
            if (_reason is not null) return;
            _reason = reason;
        }
        AppLog.Info($"Stress test arrêté : {reason.Kind} — {reason.Message}");
        _cts.Cancel();
    }

    public void StopByUser() => Stop(new StopReason(StopKind.Utilisateur, "Arrêté par l'utilisateur."));

    // =====================================================================================
    // Déroulement
    // =====================================================================================

    public async Task<StressResult> RunAsync()
    {
        var o = _options;
        var sw = Stopwatch.StartNew();

        // 1. Pas de température = pas de test (on ne chauffe jamais à l'aveugle)
        for (int i = 0; i < 30 && !HasRequiredSensors(); i++) await Task.Delay(100);
        if (!HasRequiredSensors())
        {
            var missing = _last?.CpuTemp is null ? "du processeur" : "de la carte graphique";
            return Result(new StopReason(StopKind.CapteurMuet,
                $"Température {missing} illisible : test refusé par sécurité (pilote de capteurs non chargé ?)."), sw.Elapsed, 0);
        }

        // 2. Préparation (avant le chronomètre de sécurité : la compilation GPU peut prendre une seconde)
        if (o.Targets.HasFlag(StressTargets.Gpu))
        {
            try
            {
                _gpu = new GpuStress();
                await Task.Run(_gpu.Initialize);
            }
            catch (Exception ex)
            {
                AppLog.Error("Stress GPU : initialisation", ex);
                return Result(new StopReason(StopKind.ErreurGpu, "Impossible de préparer la carte graphique : " + ex.Message), sw.Elapsed, 0);
            }
        }
        if (o.Targets.HasFlag(StressTargets.Vram))
        {
            try
            {
                _vram = new VramTest();
                await Task.Run(_vram.Initialize);
                _vramBytes = _vram.TestedBytes;
            }
            catch (Exception ex)
            {
                AppLog.Error("Test VRAM : initialisation", ex);
                _gpu?.Dispose();
                return Result(new StopReason(StopKind.ErreurVram, "Impossible de préparer la mémoire de la carte graphique : " + ex.Message), sw.Elapsed, 0);
            }
        }

        // Erreurs matérielles signalées par Windows pendant le test
        _whea = new WheaWatcher(msg => ReportError("Matériel", msg, StopKind.ErreurWhea));
        _loadStart = DateTime.Now;

        _monitor = new SafetyMonitor(o.Limits, o.Targets, DateTime.Now, o.Duration);
        AppLog.Info($"Stress test démarré : {o.Targets}, {o.CpuMode}/{o.CpuData}, charge {o.Pattern}, {o.Duration.TotalMinutes:0} min, " +
                    $"limites CPU {o.Limits.CpuTempMax} °C / GPU {o.Limits.GpuTempMax} °C, arrêt sur erreur : {o.StopOnError}, WHEA : {_whea.IsActive}");
        var ct = _cts.Token;
        var threads = new List<Thread>();
        int cpuThreads = 0;

        if (o.Targets.HasFlag(StressTargets.Cpu))
        {
            // Avec un test RAM ou GPU en même temps, on laisse un cœur logique pour les nourrir
            cpuThreads = Math.Min(64, Math.Max(1, Environment.ProcessorCount - (o.Targets == StressTargets.Cpu ? 0 : 1)));
            for (int i = 0; i < cpuThreads; i++)
            {
                var seed = i;
                threads.Add(Start($"CPU {i}", () => CpuWorker(seed, ct)));
            }
        }
        if (o.Targets.HasFlag(StressTargets.Ram)) threads.Add(Start("RAM", () => RamWorker(ct)));
        if (_gpu is not null) threads.Add(Start("GPU", () => GpuWorker(ct)));
        if (_vram is not null) threads.Add(Start("VRAM", () => VramWorker(ct)));

        // 3. Minuterie de sécurité : durée et capteurs muets, même si les capteurs ne remontent plus rien
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { break; }
            if (_monitor.CheckClock(DateTime.Now) is { } stop) Stop(stop);
        }

        foreach (var t in threads) t.Join(TimeSpan.FromSeconds(10));
        _whea?.Dispose();
        _gpu?.Dispose();
        _vram?.Dispose();
        _gpuName ??= _gpu?.AdapterName;
        _gpu = null;
        _vram = null;
        GC.Collect(); // rend tout de suite la mémoire du test RAM à Windows
        return Result(_reason ?? new StopReason(StopKind.Termine, "Terminé."), sw.Elapsed, cpuThreads);
    }

    private bool HasRequiredSensors() =>
        _last?.CpuTemp is not null && (!_options.Targets.HasGpu() || _last.GpuTemp is not null);

    private StressResult Result(StopReason reason, TimeSpan elapsed, int cpuThreads)
    {
        lock (_gate)
        {
            _reason ??= reason;
            if (_reason.Kind is StopKind.Termine or StopKind.DureeMax or StopKind.Utilisateur && _errors.Count > 0)
                _reason = _reason with { Message = _reason.Message + $" {_errors.Count} erreur(s) relevée(s) pendant le test." };
            return new StressResult(_reason, _stats, elapsed, _options, cpuThreads, Interlocked.Read(ref _cpuChecks),
                Interlocked.Read(ref _ramBytes), _ramPasses, _gpu?.AdapterName ?? _gpuName ?? _vram?.AdapterName, _gpuBatches,
                _vramBytes, _vramPasses, _whea?.IsActive ?? false, [.. _errors]);
        }
    }

    private string? _gpuName;
    private long _gpuBatches;

    private Thread Start(string name, Action body)
    {
        var t = new Thread(() =>
        {
            try { body(); }
            catch (OperationCanceledException) { /* arrêt normal */ }
            catch (Exception ex)
            {
                AppLog.Error($"Stress test : {name}", ex);
                Stop(new StopReason(name switch { "GPU" => StopKind.ErreurGpu, "VRAM" => StopKind.ErreurVram, _ => StopKind.ErreurCalcul },
                    $"{name} : {ex.Message}"));
            }
        })
        {
            IsBackground = true, // ne retient jamais Medgeek à la fermeture
            Priority = ThreadPriority.BelowNormal,
            Name = $"Medgeek stress {name}",
        };
        t.Start();
        return t;
    }

    // ------------------------------------------------------------------ CPU

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    private void CpuWorker(int core, CancellationToken ct)
    {
        // Chaque fil est attaché à un cœur logique : en cas d'erreur, on sait lequel
        bool pinned = core < 64 && SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << core)) != UIntPtr.Zero;
        var where = pinned ? $"cœur logique n° {core}" : $"fil n° {core}";
        var mode = _options.CpuMode;
        var large = _options.CpuData == CpuDataSize.Grand ? new double[CpuWorkload.LargeDataLength] : null;
        const int iterations = 400_000; // quelques dizaines de ms par calcul

        ulong Compute() => large is null ? CpuWorkload.Run(mode, core, iterations) : CpuWorkload.LargeData(mode, core, large);
        var reference = Compute();
        long errors = 0;
        while (!ct.IsCancellationRequested)
        {
            if (!Active()) { Thread.Sleep(10); continue; }
            var r = Compute();
            if (r != reference)
            {
                errors++;
                ReportError("Processeur", $"erreur de calcul sur le {where} (résultat différent pour un même calcul) : " +
                                          "système instable (overclocking, tension, surchauffe ou mémoire).", StopKind.ErreurCalcul);
                if (_options.StopOnError || errors > 100) return; // un cœur qui se trompe sans cesse n'apporte plus rien
            }
            Interlocked.Increment(ref _cpuChecks);
        }
    }

    // ------------------------------------------------------------------ RAM

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    /// <summary>(total, libre) en octets.</summary>
    public static (long Total, long Available) MemoryStatus()
    {
        var s = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref s) ? ((long)s.ullTotalPhys, (long)s.ullAvailPhys) : (0, 0);
    }

    private void RamWorker(CancellationToken ct)
    {
        var (total, available) = MemoryStatus();
        var target = MemoryPattern.BytesToTest(total, available, _options.RamPercent);
        const int blockLongs = 8 * 1024 * 1024; // 64 Mo
        var blocks = new List<ulong[]>();
        try
        {
            for (long done = 0; done < target && !ct.IsCancellationRequested; done += blockLongs * 8L)
            {
                // Windows manque de mémoire libre : on s'arrête là, sans faire ramer le PC
                if (MemoryStatus().Available < 1024L * 1024 * 1024) break;
                blocks.Add(GC.AllocateUninitializedArray<ulong>(blockLongs));
                Interlocked.Add(ref _ramBytes, blockLongs * 8L);
            }
        }
        catch (OutOfMemoryException) { /* on teste ce qu'on a pu obtenir */ }
        AppLog.Info($"Stress RAM : {_ramBytes / (1024 * 1024)} Mo testés.");

        for (int pass = 0; !ct.IsCancellationRequested; pass++)
        {
            for (int b = 0; b < blocks.Count && !ct.IsCancellationRequested; b++)
                MemoryPattern.Fill(blocks[b], (long)b * blockLongs, pass);
            for (int b = 0; b < blocks.Count && !ct.IsCancellationRequested; b++)
            {
                var errors = MemoryPattern.Verify(blocks[b], (long)b * blockLongs, pass);
                if (errors > 0)
                {
                    ReportError("Mémoire vive", $"{errors} case(s) fausse(s) au passage {pass + 1} (bloc de 64 Mo n° {b + 1}) : " +
                                                "barrette défectueuse ou fréquence / XMP instable.", StopKind.ErreurMemoire);
                    if (_options.StopOnError) return;
                }
            }
            if (!ct.IsCancellationRequested) Interlocked.Increment(ref _ramPasses);
        }
    }

    // ------------------------------------------------------------------ GPU

    private void GpuWorker(CancellationToken ct)
    {
        var gpu = _gpu!;
        _gpuName = gpu.AdapterName;
        try { gpu.Run(ct, _options.Pattern == LoadPattern.Variable ? Active : null); }
        finally { _gpuBatches = gpu.Batches; }
    }

    private void VramWorker(CancellationToken ct)
    {
        var vram = _vram!;
        try
        {
            vram.Run(ct, (pass, errors) => ReportError("Mémoire de la carte graphique",
                $"{errors} case(s) fausse(s) au passage {pass + 1} : puce mémoire défaillante ou fréquence mémoire instable.", StopKind.ErreurVram),
                _options.Pattern == LoadPattern.Variable ? Active : null);
        }
        finally { _vramPasses = vram.Passes; }
    }

    public void Dispose()
    {
        if (_reason is null && _monitor is not null) Stop(new StopReason(StopKind.Utilisateur, "Medgeek fermé pendant le test."));
        _cts.Dispose();
    }
}
