using System.Text.Json;
using System.Text.Json.Serialization;
using Medgeek.Core.Logging;

namespace Medgeek.Core.Benchmark;

/// <summary>Résultat d'un test du benchmark (images par seconde, ou pas de simulation par seconde pour le CPU).</summary>
public sealed record BenchTestResult(string Name, double Fps, int Frames, double Seconds);

/// <summary>Un passage complet du benchmark, enregistré pour comparer les PC.</summary>
public sealed class BenchmarkRun
{
    public DateTime Date { get; set; }
    public string Machine { get; set; } = "";
    /// <summary>Libellé libre (nom du client, « PC atelier »…).</summary>
    public string Label { get; set; } = "";
    public string Cpu { get; set; } = "";
    public string Gpu { get; set; } = "";
    public string Ram { get; set; } = "";
    public int Version { get; set; } = BenchmarkScoring.Version;
    public List<BenchTestResult> Tests { get; set; } = [];
    public int GraphicsScore { get; set; }
    public int CpuScore { get; set; }
    public int TotalScore { get; set; }
    public double? CpuTempMax { get; set; }
    public double? GpuTempMax { get; set; }
    /// <summary>Interrompu (surchauffe, arrêt) : score non valable.</summary>
    public bool Valid { get; set; } = true;
    public string? Note { get; set; }
}

/// <summary>
/// Calcul des scores, sur le principe des benchmarks 3D connus : moyenne harmonique des tests
/// graphiques, puis score global pondéré 85 % graphique / 15 % processeur (moyenne harmonique
/// pondérée : un composant très faible fait baisser le total, comme en jeu).
/// Ces scores sont propres à Medgeek : ils se comparent entre PC testés avec Medgeek uniquement.
/// </summary>
public static class BenchmarkScoring
{
    /// <summary>Version des scènes et des coefficients : des scores de versions différentes ne se comparent pas.</summary>
    public const int Version = 1;

    public const double GraphicsFactor = 165.0;
    public const double CpuFactor = 300.0;
    public const double GraphicsWeight = 0.85;
    public const double CpuWeight = 0.15;

    public static double HarmonicMean(IEnumerable<double> values)
    {
        var list = values.Where(v => v > 0).ToList();
        return list.Count == 0 ? 0 : list.Count / list.Sum(v => 1.0 / v);
    }

    public static int Graphics(params double[] testFps) => (int)Math.Round(GraphicsFactor * HarmonicMean(testFps));

    /// <param name="cpuFps">« Images » de simulation par seconde du test processeur.</param>
    public static int Cpu(double cpuFps) => (int)Math.Round(CpuFactor * Math.Max(0, cpuFps));

    public static int Total(int graphics, int cpu)
    {
        if (graphics <= 0 && cpu <= 0) return 0;
        if (graphics <= 0) return 0;
        if (cpu <= 0) return graphics;
        return (int)Math.Round(1.0 / (GraphicsWeight / graphics + CpuWeight / cpu));
    }

    /// <summary>Position du score dans l'historique (1 = meilleur), parmi les passages valables de la même version.</summary>
    public static int Rank(BenchmarkRun run, IEnumerable<BenchmarkRun> history) =>
        1 + history.Count(h => h.Valid && h.Version == run.Version && h.TotalScore > run.TotalScore);

    /// <summary>Appréciation lisible pour un client.</summary>
    public static string Tier(int total) => total switch
    {
        <= 0 => "—",
        < 1500 => "Bureautique (jeux très légers uniquement)",
        < 4000 => "Jeu en 1080p, réglages bas",
        < 8000 => "Jeu en 1080p, réglages élevés",
        < 13000 => "Jeu en 1440p, réglages élevés",
        < 20000 => "Jeu en 1440p très fluide / 4K",
        _ => "Haut de gamme : 4K, réglages maximum",
    };
}

/// <summary>Historique des benchmarks, sur la clé (data\benchmarks.json) : comparer les PC des clients entre eux.</summary>
public sealed class BenchmarkHistory
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public BenchmarkHistory(string path) => FilePath = path;

    public string FilePath { get; }

    public List<BenchmarkRun> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            return JsonSerializer.Deserialize<List<BenchmarkRun>>(File.ReadAllText(FilePath), Options) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Historique des benchmarks illisible : {FilePath}", ex);
            return [];
        }
    }

    public bool Add(BenchmarkRun run)
    {
        try
        {
            var all = Load();
            all.Add(run);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Options));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Enregistrement du benchmark impossible", ex);
            return false;
        }
    }
}
