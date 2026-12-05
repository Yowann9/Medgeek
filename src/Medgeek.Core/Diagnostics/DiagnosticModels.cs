namespace Medgeek.Core.Diagnostics;

/// <summary>Une rubrique du diagnostic (Système, Disques, Écrans bleus…).</summary>
public sealed class DiagnosticSection
{
    public DiagnosticSection(string id, string title, string glyph)
    {
        Id = id;
        Title = title;
        Glyph = glyph;
    }

    public string Id { get; }
    public string Title { get; }
    /// <summary>Icône (police Segoe Fluent Icons).</summary>
    public string Glyph { get; }
    public List<Finding> Findings { get; } = [];

    /// <summary>Le contrôle a-t-il pu s'exécuter ? (sinon la rubrique est grisée)</summary>
    public bool Completed { get; set; } = true;

    /// <summary>Pire gravité de la rubrique (Ok si aucun constat).</summary>
    public Severity Worst
    {
        get
        {
            if (!Completed) return Severity.Unknown;
            // Une simple information ne colore pas la rubrique : seuls Ok / orange / rouge comptent
            var graded = Findings.Where(f => f.Severity is Severity.Ok or Severity.Warning or Severity.Critical).ToList();
            return graded.Count == 0 ? Severity.Ok : graded.Max(f => f.Severity);
        }
    }

    public void Add(Severity severity, string id, string title, string detail, string? suggestion = null) =>
        Findings.Add(new Finding($"{Id}.{id}", severity, title, detail, suggestion));

    public void Ok(string id, string title, string detail = "") => Add(Severity.Ok, id, title, detail);
}

/// <summary>Résultat complet d'un diagnostic.</summary>
public sealed class DiagnosticReport
{
    public DateTime StartedAt { get; init; } = DateTime.Now;
    public DateTime FinishedAt { get; set; }
    public string MachineTitle { get; set; } = "";
    public string ComputerName { get; set; } = "";
    public string WindowsVersion { get; set; } = "";
    public string ClientName { get; set; } = "";
    /// <summary>Fiche matérielle en texte (une ligne par composant).</summary>
    public string HardwareSummary { get; set; } = "";
    public List<DiagnosticSection> Sections { get; } = [];

    public IEnumerable<Finding> AllFindings => Sections.SelectMany(s => s.Findings);

    /// <summary>Problèmes à traiter (orange et rouge), du plus grave au moins grave.</summary>
    public IReadOnlyList<Finding> Problems =>
        AllFindings.Where(f => f.Severity >= Severity.Warning)
                   .OrderByDescending(f => f.Severity)
                   .ThenBy(f => f.Title)
                   .ToList();

    public int Score => HealthScore.Compute(AllFindings);
}
