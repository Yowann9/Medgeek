using Medgeek.Core.Stress;
using Xunit;

namespace Medgeek.Core.Tests;

public class StressTests
{
    private static readonly DateTime T0 = new(2026, 12, 9, 16, 0, 0);

    private static StressSample S(double sec, double? cpu = 60, double? gpu = 50, double? clock = null, double? load = null) =>
        new(T0.AddSeconds(sec), cpu, gpu, clock, load, null, null);

    [Fact]
    public void Arret_sur_temperature_CPU()
    {
        var m = new SafetyMonitor(new StressLimits { CpuTempMax = 90 }, StressTargets.Cpu, T0, TimeSpan.FromMinutes(10));
        Assert.Null(m.Evaluate(S(1, cpu: 89.9)));
        var stop = m.Evaluate(S(2, cpu: 90));
        Assert.NotNull(stop);
        Assert.Equal(StopKind.TemperatureCpu, stop!.Kind);
        Assert.True(stop.IsSafetyStop);
        Assert.True(stop.IsFailure);
    }

    [Fact]
    public void Temperature_GPU_surveillee_seulement_si_GPU_teste()
    {
        var cpuOnly = new SafetyMonitor(new StressLimits(), StressTargets.Cpu, T0, TimeSpan.FromMinutes(10));
        Assert.Null(cpuOnly.Evaluate(S(1, gpu: 99)));
        var gpu = new SafetyMonitor(new StressLimits { GpuTempMax = 85 }, StressTargets.Gpu, T0, TimeSpan.FromMinutes(10));
        Assert.Equal(StopKind.TemperatureGpu, gpu.Evaluate(S(1, gpu: 86))!.Kind);
    }

    [Fact]
    public void Arret_si_capteur_muet()
    {
        var m = new SafetyMonitor(new StressLimits { SensorTimeoutSeconds = 5 }, StressTargets.Cpu | StressTargets.Gpu, T0, TimeSpan.FromMinutes(10));
        Assert.Null(m.Evaluate(S(1)));
        Assert.Null(m.CheckClock(T0.AddSeconds(5)));
        // Le GPU continue d'envoyer, le CPU se tait
        Assert.Null(m.Evaluate(S(4, cpu: null)));
        var stop = m.CheckClock(T0.AddSeconds(7));
        Assert.Equal(StopKind.CapteurMuet, stop!.Kind);
        Assert.Contains("processeur", stop.Message);
    }

    [Fact]
    public void Duree_prevue_puis_duree_max()
    {
        var m = new SafetyMonitor(new StressLimits(), StressTargets.Ram, T0, TimeSpan.FromSeconds(30));
        Assert.Null(m.Evaluate(S(29)));
        var end = m.Evaluate(S(30));
        Assert.Equal(StopKind.Termine, end!.Kind);
        Assert.False(end.IsSafetyStop);

        // Durée demandée au-delà du maximum : ramenée au maximum
        var capped = new SafetyMonitor(new StressLimits { MaxMinutes = 2 }, StressTargets.Cpu, T0, TimeSpan.FromHours(5));
        Assert.Equal(TimeSpan.FromMinutes(2), capped.Planned);
        Assert.Null(capped.Evaluate(S(115)));
        Assert.Equal(StopKind.DureeMax, capped.CheckClock(T0.AddMinutes(2))!.Kind);
    }

    [Fact]
    public void Limites_bornees()
    {
        var l = new StressLimits { CpuTempMax = 150, GpuTempMax = 10, MaxMinutes = 0, SensorTimeoutSeconds = 999 }.Sanitized();
        Assert.Equal(100, l.CpuTempMax);
        Assert.Equal(60, l.GpuTempMax);
        Assert.Equal(1, l.MaxMinutes);
        Assert.Equal(30, l.SensorTimeoutSeconds);
    }

    [Fact]
    public void Detection_du_throttling()
    {
        var ok = new StressStats(TimeSpan.FromSeconds(10));
        var bad = new StressStats(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 60; i++)
        {
            ok.Add(S(i, clock: 4500 - i, load: 100));
            bad.Add(S(i, clock: i < 20 ? 4500 : 2800, load: 100));
        }
        Assert.False(ok.Throttling(out _));
        Assert.True(bad.Throttling(out var detail));
        Assert.Contains("4500", detail);
        Assert.Equal(2800, bad.CpuClockMin);

        var empty = new StressStats();
        Assert.False(empty.Throttling(out _));
        Assert.Null(empty.CpuClockAvg);
        Assert.Null(empty.CpuTempMax);
    }

    [Fact]
    public void Calcul_CPU_deterministe()
    {
        foreach (var mode in new[] { CpuMode.Scalaire, CpuMode.Vectoriel })
        {
            var a = CpuWorkload.Run(mode, 3, 50_000);
            var b = CpuWorkload.Run(mode, 3, 50_000);
            Assert.Equal(a, b);
            Assert.NotEqual(a, CpuWorkload.Run(mode, 4, 50_000));
        }
    }

    [Fact]
    public void Motifs_memoire()
    {
        var block = new ulong[4096];
        for (int pass = 0; pass < 4; pass++)
        {
            MemoryPattern.Fill(block, 1000, pass);
            Assert.Equal(0L, MemoryPattern.Verify(block, 1000, pass));
        }
        MemoryPattern.Fill(block, 0, 1);
        block[17] ^= 1UL << 40; // un bit qui bascule = cellule défaillante
        Assert.Equal(1L, MemoryPattern.Verify(block, 0, 1));
        Assert.True(MemoryPattern.Verify(block, 0, 2) > 0); // mauvais passage = tout faux
    }

    [Fact]
    public void Quantite_de_memoire_testee()
    {
        const long G = 1024L * 1024 * 1024;
        // 32 Go, 20 Go libres, 70 % → 14 Go (marge de 3,2 Go respectée)
        Assert.Equal(14 * G, MemoryPattern.BytesToTest(32 * G, 20 * G, 70));
        // 8 Go, 2 Go libres → marge de 1,5 Go : il ne reste que 512 Mo
        Assert.Equal(G / 2, MemoryPattern.BytesToTest(8 * G, 2 * G, 90));
        // Pas assez de mémoire libre : rien
        Assert.Equal(0L, MemoryPattern.BytesToTest(4 * G, G, 70));
        Assert.Equal(0L, MemoryPattern.BytesToTest(32 * G, 20 * G, 70) % (64L * 1024 * 1024));
    }

    [Fact]
    public void Charge_variable_alterne()
    {
        int on = 0, off = 0, switches = 0;
        bool prev = true;
        for (int ms = 0; ms < 120_000; ms += 50)
        {
            var a = LoadSchedule.IsActive(TimeSpan.FromMilliseconds(ms));
            if (a) on++; else off++;
            if (a != prev) switches++;
            prev = a;
        }
        Assert.True(LoadSchedule.IsActive(TimeSpan.Zero));               // commence par une phase de charge
        Assert.True(on > off * 1.2);                                     // plus de charge que de repos
        Assert.True(off > 0);
        Assert.True(switches >= 40);                                     // ~ toutes les 1,5 à 5,5 s
        Assert.Equal(LoadSchedule.IsActive(TimeSpan.FromSeconds(77.7)), LoadSchedule.IsActive(TimeSpan.FromSeconds(77.7))); // reproductible
    }

    [Fact]
    public void Grand_jeu_de_donnees_deterministe()
    {
        var buf = new double[CpuWorkload.LargeDataLength];
        foreach (var mode in new[] { CpuMode.Scalaire, CpuMode.Vectoriel })
        {
            var a = CpuWorkload.LargeData(mode, 2, buf, passes: 1);
            var b = CpuWorkload.LargeData(mode, 2, buf, passes: 1);
            Assert.Equal(a, b);
            Assert.NotEqual(a, CpuWorkload.LargeData(mode, 5, buf, passes: 1));
        }
    }

    [Fact]
    public void Cibles_GPU()
    {
        Assert.True(StressTargets.Vram.HasGpu());
        Assert.True((StressTargets.Cpu | StressTargets.Gpu).HasGpu());
        Assert.False((StressTargets.Cpu | StressTargets.Ram).HasGpu());
        // La température GPU est surveillée pendant un test VRAM seul
        var m = new SafetyMonitor(new StressLimits { GpuTempMax = 80 }, StressTargets.Vram, T0, TimeSpan.FromMinutes(5));
        Assert.Equal(StopKind.TemperatureGpu, m.Evaluate(S(1, gpu: 81))!.Kind);
        Assert.True(new StopReason(StopKind.ErreurWhea, "x").IsFailure);
    }
}

public class BenchmarkTests
{
    [Fact]
    public void Scores()
    {
        Assert.Equal(0, Medgeek.Core.Benchmark.BenchmarkScoring.Graphics());
        // Moyenne harmonique de 60 et 120 = 80
        Assert.Equal((int)Math.Round(165.0 * 80), Medgeek.Core.Benchmark.BenchmarkScoring.Graphics(60, 120));
        Assert.Equal(9000, Medgeek.Core.Benchmark.BenchmarkScoring.Cpu(50));
        // Global : pondération 85/15, harmonique
        var total = Medgeek.Core.Benchmark.BenchmarkScoring.Total(13200, 9000);
        Assert.True(total < 13200 && total > 9000);
        Assert.Equal((int)Math.Round(1 / (0.85 / 13200 + 0.15 / 9000)), total);
        Assert.Equal(0, Medgeek.Core.Benchmark.BenchmarkScoring.Total(0, 9000));
        Assert.Equal(5000, Medgeek.Core.Benchmark.BenchmarkScoring.Total(5000, 0));
    }

    [Fact]
    public void Classement_et_historique()
    {
        var dir = Path.Combine(Path.GetTempPath(), "medgeek-bench-" + Guid.NewGuid().ToString("N"));
        try
        {
            var h = new Medgeek.Core.Benchmark.BenchmarkHistory(Path.Combine(dir, "benchmarks.json"));
            Assert.Empty(h.Load());
            h.Add(new Medgeek.Core.Benchmark.BenchmarkRun { TotalScore = 10000, Machine = "A" });
            h.Add(new Medgeek.Core.Benchmark.BenchmarkRun { TotalScore = 5000, Machine = "B" });
            h.Add(new Medgeek.Core.Benchmark.BenchmarkRun { TotalScore = 99999, Machine = "C", Valid = false });
            var all = h.Load();
            Assert.Equal(3, all.Count);
            var mine = new Medgeek.Core.Benchmark.BenchmarkRun { TotalScore = 7000 };
            Assert.Equal(2, Medgeek.Core.Benchmark.BenchmarkScoring.Rank(mine, all)); // le passage non valable ne compte pas
            Assert.Equal("Jeu en 1440p, réglages élevés", Medgeek.Core.Benchmark.BenchmarkScoring.Tier(10000));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
