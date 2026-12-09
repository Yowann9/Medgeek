using System.Text.Json;
using System.Text.Json.Serialization;
using Medgeek.Core.Diagnostics;

namespace Medgeek.Core.Intervention;

public enum InterventionMode
{
    /// <summary>Bilan sans aucune modification (base d'un devis).</summary>
    AnalyseSeule,
    /// <summary>Intervention complète : nettoyage, anti-adware, debloat…</summary>
    Complete,
}

/// <summary>Un point du diagnostic, résumé pour l'intervention (avant / après).</summary>
public sealed record FindingSummary(string Id, Severity Severity, string Title, string? Suggestion);

/// <summary>Une action de l'intervention et son résultat.</summary>
public sealed record InterventionAction(string Title, string Result, Severity Severity);

/// <summary>Journal complet d'une intervention (intervention.json dans le dossier du client).</summary>
public sealed class InterventionRecord
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    public InterventionMode Mode { get; set; } = InterventionMode.Complete;
    public string ClientName { get; set; } = "";
    public string ClientContact { get; set; } = "";
    public string Problem { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
    public string Machine { get; set; } = Environment.MachineName;
    public string MachineTitle { get; set; } = "";
    public string Windows { get; set; } = "";
    public string HardwareSummary { get; set; } = "";

    public int? ScoreBefore { get; set; }
    public int? ScoreAfter { get; set; }
    public List<FindingSummary> ProblemsBefore { get; set; } = [];
    public List<FindingSummary> ProblemsAfter { get; set; } = [];

    public long? FreeSpaceBefore { get; set; }
    public long? FreeSpaceAfter { get; set; }
    public long FreedBytes { get; set; }

    public List<InterventionAction> Actions { get; set; } = [];
    /// <summary>Ce qui pourrait être fait (mode analyse seule) : base du devis.</summary>
    public List<InterventionAction> Proposals { get; set; } = [];

    public string? StressVerdict { get; set; }
    public Severity StressSeverity { get; set; } = Severity.Unknown;
    public List<string> StressLines { get; set; } = [];

    public int? BenchTotal { get; set; }
    public int? BenchGraphics { get; set; }
    public int? BenchCpu { get; set; }
    public string? BenchTier { get; set; }

    public List<string> DiskHealth { get; set; } = [];
    public List<string> Log { get; set; } = [];

    [JsonIgnore] public string Folder { get; set; } = "";

    /// <summary>Problèmes du diagnostic initial qui ont disparu au diagnostic final.</summary>
    [JsonIgnore]
    public IReadOnlyList<FindingSummary> Fixed =>
        ScoreAfter is null ? [] : ProblemsBefore.Where(b => ProblemsAfter.All(a => a.Id != b.Id)).ToList();

    /// <summary>Points restants (après si disponible, sinon avant), du plus grave au moins grave.</summary>
    [JsonIgnore]
    public IReadOnlyList<FindingSummary> Remaining =>
        (ScoreAfter is null ? ProblemsBefore : ProblemsAfter).OrderByDescending(p => p.Severity).ThenBy(p => p.Title).ToList();

    public static List<FindingSummary> Summarize(DiagnosticReport report) =>
        report.Problems.Select(p => new FindingSummary(p.Id, p.Severity, p.Title, p.Suggestion)).ToList();

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Serialize() => JsonSerializer.Serialize(this, Json);
    public static InterventionRecord? Deserialize(string json) => JsonSerializer.Deserialize<InterventionRecord>(json, Json);

    /// <summary>Dossier du client sur la clé : Clients\Nom_AAAA-MM-JJ_HHmm.</summary>
    public static string FolderName(string client, DateTime date)
    {
        var name = string.IsNullOrWhiteSpace(client) ? "Client" : client.Trim();
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (safe.Length > 50) safe = safe[..50].Trim();
        return $"{(safe.Length == 0 ? "Client" : safe)}_{date:yyyy-MM-dd_HHmm}";
    }
}
