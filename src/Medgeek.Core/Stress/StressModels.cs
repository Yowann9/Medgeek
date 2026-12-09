using System.Globalization;
using System.Numerics;

namespace Medgeek.Core.Stress;

/// <summary>Composants à solliciter.</summary>
[Flags]
public enum StressTargets
{
    None = 0,
    Cpu = 1,
    Ram = 2,
    Gpu = 4,
    /// <summary>Mémoire de la carte graphique (écriture / relecture de motifs).</summary>
    Vram = 8,
}

/// <summary>Taille des données du calcul processeur.</summary>
public enum CpuDataSize
{
    /// <summary>Tient dans les registres et le cache L1 : chauffe et sollicite les cœurs au maximum.</summary>
    Petit,
    /// <summary>Plusieurs Mo par cœur : sollicite aussi le cache L3 et le contrôleur mémoire.</summary>
    Grand,
}

/// <summary>Forme de la charge dans le temps.</summary>
public enum LoadPattern
{
    /// <summary>100 % en continu.</summary>
    Constante,
    /// <summary>Alternance brutale charge / repos : piège les instabilités de tension (transitoires).</summary>
    Variable,
}

/// <summary>Erreur relevée pendant le test (sans forcément l'arrêter).</summary>
public sealed record StressError(DateTime Time, string Component, string Detail);

/// <summary>
/// Planning de la charge variable : phases de charge de 1 à 4 s et de repos de 0,3 à 1,5 s,
/// pseudo-aléatoires mais reproductibles. Tous les fils suivent le même planning, pour que la
/// consommation saute d'un coup (c'est ce qui stresse les étages d'alimentation).
/// </summary>
public static class LoadSchedule
{
    public static bool IsActive(TimeSpan elapsed, int seed = 0)
    {
        var t = elapsed.TotalSeconds;
        double cursor = 0;
        for (uint cycle = 0; ; cycle++)
        {
            var h = Hash(cycle, seed);
            var on = 1.0 + (h % 3000) / 1000.0;          // 1 à 4 s
            var off = 0.3 + ((h >> 16) % 1200) / 1000.0; // 0,3 à 1,5 s
            if (t < cursor + on) return true;
            if (t < cursor + on + off) return false;
            cursor += on + off;
        }
    }

    private static uint Hash(uint x, int seed)
    {
        unchecked
        {
            x ^= (uint)seed * 0x9E3779B9u;
            x = (x ^ 61) ^ (x >> 16);
            x *= 9;
            x ^= x >> 4;
            x *= 0x27d4eb2d;
            x ^= x >> 15;
            return x;
        }
    }
}

public static class StressTargetsExtensions
{
    /// <summary>La carte graphique est sollicitée (calcul ou VRAM) : sa température est surveillée.</summary>
    public static bool HasGpu(this StressTargets t) => (t & (StressTargets.Gpu | StressTargets.Vram)) != 0;
}

/// <summary>Variante de calcul processeur.</summary>
public enum CpuMode
{
    /// <summary>Instructions vectorielles (AVX/AVX2 si présentes) : chauffe le plus.</summary>
    Vectoriel,
    /// <summary>Calcul scalaire classique : charge plus réaliste, moins de chaleur.</summary>
    Scalaire,
}

/// <summary>Seuils de sécurité. Le test s'arrête TOUT SEUL dès que l'un d'eux est atteint.</summary>
public sealed record StressLimits
{
    public double CpuTempMax { get; init; } = 95;
    public double GpuTempMax { get; init; } = 90;
    /// <summary>Durée maximale, quoi que demande l'utilisateur.</summary>
    public int MaxMinutes { get; init; } = 60;
    /// <summary>Capteur de température muet plus longtemps que ça = arrêt (on ne chauffe pas à l'aveugle).</summary>
    public int SensorTimeoutSeconds { get; init; } = 10;

    /// <summary>Valeurs bornées (fichier de paramètres modifié à la main).</summary>
    public StressLimits Sanitized() => this with
    {
        CpuTempMax = Math.Clamp(CpuTempMax, 60, 100),
        GpuTempMax = Math.Clamp(GpuTempMax, 60, 95),
        MaxMinutes = Math.Clamp(MaxMinutes, 1, 180),
        SensorTimeoutSeconds = Math.Clamp(SensorTimeoutSeconds, 3, 30),
    };
}

/// <summary>Un relevé pendant le test.</summary>
public sealed record StressSample(
    DateTime Time,
    double? CpuTemp,
    double? GpuTemp,
    double? CpuClockMhz,
    double? CpuLoad,
    double? CpuPowerW,
    double? GpuLoad);

/// <summary>Raison d'arrêt d'un test.</summary>
public enum StopKind
{
    Termine,
    Utilisateur,
    TemperatureCpu,
    TemperatureGpu,
    CapteurMuet,
    ErreurCalcul,
    ErreurMemoire,
    ErreurGpu,
    ErreurVram,
    ErreurWhea,
    DureeMax,
}

public sealed record StopReason(StopKind Kind, string Message)
{
    /// <summary>Arrêt de sécurité (et non fin normale ou demande de l'utilisateur).</summary>
    public bool IsSafetyStop => Kind is not (StopKind.Termine or StopKind.Utilisateur);

    /// <summary>Le matériel est en cause (instabilité, surchauffe), pas seulement une limite atteinte.</summary>
    public bool IsFailure => Kind is StopKind.TemperatureCpu or StopKind.TemperatureGpu or StopKind.ErreurCalcul
                                     or StopKind.ErreurMemoire or StopKind.ErreurGpu or StopKind.ErreurVram or StopKind.ErreurWhea;
}

/// <summary>
/// Surveillance de sécurité : décide à chaque relevé s'il faut tout arrêter. Logique pure,
/// testée unitairement — c'est la pièce qui protège le matériel du client.
/// </summary>
public sealed class SafetyMonitor
{
    private readonly StressLimits _limits;
    private readonly StressTargets _targets;
    private readonly DateTime _start;
    private readonly TimeSpan _planned;
    private DateTime _lastCpuTemp;
    private DateTime _lastGpuTemp;

    public SafetyMonitor(StressLimits limits, StressTargets targets, DateTime start, TimeSpan planned)
    {
        _limits = limits.Sanitized();
        _targets = targets;
        _start = start;
        _planned = planned > TimeSpan.FromMinutes(_limits.MaxMinutes) ? TimeSpan.FromMinutes(_limits.MaxMinutes) : planned;
        _lastCpuTemp = _lastGpuTemp = start;
    }

    public TimeSpan Planned => _planned;

    /// <summary>
    /// Température du CPU surveillée dans tous les cas (même un test RAM ou GPU chauffe le CPU).
    /// Celle du GPU seulement si le GPU est testé.
    /// </summary>
    public StopReason? Evaluate(StressSample s)
    {
        if (s.CpuTemp is double ct)
        {
            _lastCpuTemp = s.Time;
            if (ct >= _limits.CpuTempMax)
                return new(StopKind.TemperatureCpu, $"Processeur à {ct:0} °C (limite {_limits.CpuTempMax:0} °C) : arrêt immédiat.");
        }
        if (s.GpuTemp is double gt)
        {
            _lastGpuTemp = s.Time;
            if (_targets.HasGpu() && gt >= _limits.GpuTempMax)
                return new(StopKind.TemperatureGpu, $"Carte graphique à {gt:0} °C (limite {_limits.GpuTempMax:0} °C) : arrêt immédiat.");
        }
        return CheckClock(s.Time);
    }

    /// <summary>Contrôle sans relevé (minuterie) : durée et capteurs muets.</summary>
    public StopReason? CheckClock(DateTime now)
    {
        var timeout = TimeSpan.FromSeconds(_limits.SensorTimeoutSeconds);
        if (now - _lastCpuTemp > timeout)
            return new(StopKind.CapteurMuet, "Température du processeur illisible : arrêt par sécurité.");
        if (_targets.HasGpu() && now - _lastGpuTemp > timeout)
            return new(StopKind.CapteurMuet, "Température de la carte graphique illisible : arrêt par sécurité.");
        if (now - _start >= _planned)
            return _planned >= TimeSpan.FromMinutes(_limits.MaxMinutes) && _planned > TimeSpan.Zero
                ? new(StopKind.DureeMax, $"Durée maximale atteinte ({_limits.MaxMinutes} min).")
                : new(StopKind.Termine, "Durée prévue écoulée.");
        return null;
    }
}

/// <summary>Statistiques du test (affichées et reprises dans le rapport).</summary>
public sealed class StressStats
{
    private readonly List<StressSample> _samples = [];
    private readonly TimeSpan _warmup;

    public StressStats(TimeSpan? warmup = null) => _warmup = warmup ?? TimeSpan.FromSeconds(20);

    public int Count => _samples.Count;
    public double? CpuTempMax => _samples.Max(s => s.CpuTemp);
    public double? GpuTempMax => _samples.Max(s => s.GpuTemp);
    public double? CpuPowerMax => _samples.Max(s => s.CpuPowerW);
    public double? CpuClockMin => LoadedClocks().Any() ? LoadedClocks().Min() : null;
    public double? CpuClockAvg => LoadedClocks().Any() ? LoadedClocks().Average() : null;
    public IReadOnlyList<StressSample> Samples => _samples;

    public void Add(StressSample s) => _samples.Add(s);

    private IEnumerable<double> LoadedClocks() =>
        _samples.Where(s => s.CpuClockMhz is > 0 && s.CpuLoad is >= 80).Select(s => s.CpuClockMhz!.Value);

    /// <summary>
    /// Baisse de fréquence sous charge (throttling) : après la mise en température, la fréquence
    /// tombe à moins de 80 % de celle du début du test. Signe d'un refroidissement insuffisant
    /// (pâte thermique, ventilateur, poussière) ou d'une alimentation limitée.
    /// </summary>
    public bool Throttling(out string detail)
    {
        detail = "";
        var loaded = _samples.Where(s => s.CpuClockMhz is > 0 && s.CpuLoad is >= 80).ToList();
        if (loaded.Count < 10) return false;
        var start = loaded[0].Time;
        var early = loaded.Where(s => s.Time - start <= _warmup).Select(s => s.CpuClockMhz!.Value).ToList();
        var late = loaded.Where(s => s.Time - start > _warmup).Select(s => s.CpuClockMhz!.Value).ToList();
        if (early.Count < 3 || late.Count < 5) return false;
        var reference = early.Average();
        var lowLate = late.OrderBy(x => x).Take(Math.Max(1, late.Count / 4)).Average(); // quart le plus bas
        if (lowLate >= reference * 0.80) return false;
        detail = string.Create(CultureInfo.GetCultureInfo("fr-FR"),
            $"fréquence passée de {reference:0} MHz à {lowLate:0} MHz sous charge (−{(1 - lowLate / reference) * 100:0} %)");
        return true;
    }
}

/// <summary>
/// Calcul processeur déterministe : le même calcul doit TOUJOURS donner le même résultat.
/// Un résultat différent pendant le test = erreur de calcul = processeur ou mémoire instable
/// (overclocking, tension, surchauffe).
/// </summary>
public static class CpuWorkload
{
    /// <summary>Calcul scalaire (FMA + racines) ; renvoie une empreinte du résultat.</summary>
    public static ulong Scalar(int seed, int iterations)
    {
        double a = 1.0 + seed * 1e-6, b = 0.9999991, c = 1.0000003, acc = 0;
        ulong h = 1469598103934665603UL ^ (ulong)seed;
        for (int i = 0; i < iterations; i++)
        {
            a = Math.FusedMultiplyAdd(a, b, 1e-7);
            c = Math.FusedMultiplyAdd(c, 0.9999997, Math.Sqrt(a) * 1e-9);
            acc += a * c;
            if ((i & 1023) == 1023)
            {
                h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(acc)) * 1099511628211UL;
                acc = 0;
                if (a > 1e6 || a < 1e-6) a = 1.0;
            }
        }
        return h ^ (ulong)BitConverter.DoubleToInt64Bits(a + c);
    }

    /// <summary>Calcul vectoriel (Vector&lt;double&gt; : AVX2/AVX-512 si le processeur les a).</summary>
    public static ulong Vectorized(int seed, int iterations)
    {
        var n = Vector<double>.Count;
        Span<double> init = stackalloc double[n];
        for (int k = 0; k < n; k++) init[k] = 1.0 + (seed + k) * 1e-6;
        var a = new Vector<double>(init);
        var b = new Vector<double>(0.9999991);
        var c = new Vector<double>(1.0000003);
        var d = new Vector<double>(0.9999997);
        var e = new Vector<double>(1e-7);
        var acc = Vector<double>.Zero;
        ulong h = 1469598103934665603UL ^ (ulong)seed;
        for (int i = 0; i < iterations; i++)
        {
            a = a * b + e;
            c = c * d + e;
            acc += a * c;
            if ((i & 1023) == 1023)
            {
                for (int k = 0; k < n; k++)
                    h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(acc[k])) * 1099511628211UL;
                acc = Vector<double>.Zero;
            }
        }
        for (int k = 0; k < n; k++) h ^= (ulong)BitConverter.DoubleToInt64Bits(a[k] + c[k]);
        return h;
    }

    public static ulong Run(CpuMode mode, int seed, int iterations) =>
        mode == CpuMode.Vectoriel ? Vectorized(seed, iterations) : Scalar(seed, iterations);

    /// <summary>Nombre de doubles du grand jeu de données (4 Mo par fil).</summary>
    public const int LargeDataLength = 512 * 1024;

    /// <summary>
    /// Grand jeu de données : réinitialise puis parcourt plusieurs fois un tableau de 4 Mo
    /// (lecture, calcul, écriture) — le résultat sollicite caches et mémoire, et reste déterministe.
    /// </summary>
    public static ulong LargeData(CpuMode mode, int seed, double[] buffer, int passes = 4)
    {
        for (int i = 0; i < buffer.Length; i++) buffer[i] = 1.0 + ((i * 2654435761u + (uint)seed) % 1000) * 1e-3;
        var k = new Vector<double>(0.999999);
        var e = new Vector<double>(1e-6);
        for (int p = 0; p < passes; p++)
        {
            if (mode == CpuMode.Vectoriel)
            {
                var span = System.Runtime.InteropServices.MemoryMarshal.Cast<double, Vector<double>>(buffer.AsSpan());
                for (int i = 1; i < span.Length; i++) span[i] = span[i] * k + span[i - 1] * e;
            }
            else
            {
                for (int i = 1; i < buffer.Length; i++) buffer[i] = Math.FusedMultiplyAdd(buffer[i], 0.999999, buffer[i - 1] * 1e-6);
            }
            // Parcours à grands pas (accès dispersés : défauts de cache)
            for (int i = 0, j = 0; i < buffer.Length; i++, j = (j + 4099) % buffer.Length)
                buffer[j] = buffer[j] * 0.9999999 + buffer[i] * 1e-7;
        }
        ulong h = 1469598103934665603UL ^ (ulong)seed;
        for (int i = 0; i < buffer.Length; i += 61) h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(buffer[i])) * 1099511628211UL;
        return h;
    }
}

/// <summary>Motifs du test mémoire : chaque case reçoit une valeur dépendant de sa position et du passage.</summary>
public static class MemoryPattern
{
    private static ulong Value(long index, int pass)
    {
        // Alternance de motifs : bits alternés, bits inversés, valeur pseudo-aléatoire dépendant de l'adresse
        ulong x = (ulong)index * 0x9E3779B97F4A7C15UL + (ulong)pass * 0xD1B54A32D192ED03UL;
        x ^= x >> 31;
        return (pass % 3) switch
        {
            0 => x,
            1 => ~x,
            _ => (index & 1) == 0 ? 0xAAAAAAAAAAAAAAAAUL ^ (ulong)pass : 0x5555555555555555UL ^ (ulong)pass,
        };
    }

    public static void Fill(Span<ulong> block, long offset, int pass)
    {
        for (int i = 0; i < block.Length; i++) block[i] = Value(offset + i, pass);
    }

    /// <summary>Nombre de cases qui ne contiennent plus la valeur écrite.</summary>
    public static long Verify(ReadOnlySpan<ulong> block, long offset, int pass)
    {
        long errors = 0;
        for (int i = 0; i < block.Length; i++)
            if (block[i] != Value(offset + i, pass)) errors++;
        return errors;
    }

    /// <summary>
    /// Quantité de mémoire à tester : la mémoire libre moins une marge pour Windows (1,5 Go
    /// ou 10 % de la RAM), plafonnée au pourcentage demandé de la mémoire libre.
    /// </summary>
    public static long BytesToTest(long totalPhysical, long availablePhysical, int percentOfAvailable)
    {
        var margin = Math.Max(1536L * 1024 * 1024, totalPhysical / 10);
        var usable = Math.Max(0, availablePhysical - margin);
        var wanted = availablePhysical * Math.Clamp(percentOfAvailable, 10, 90) / 100;
        var bytes = Math.Min(usable, wanted);
        const long block = 64L * 1024 * 1024;
        return bytes / block * block; // multiple de 64 Mo
    }
}
