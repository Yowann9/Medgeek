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
}
