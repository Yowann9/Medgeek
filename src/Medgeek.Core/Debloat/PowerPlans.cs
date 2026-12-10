using System.Text.RegularExpressions;

namespace Medgeek.Core.Debloat;

/// <summary>Mode de gestion de l'alimentation (sortie de « powercfg /list »).</summary>
public sealed record PowerPlan(Guid Id, string Name, bool Active);

public static partial class PowerPlans
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    /// <summary>« Superpositions » du curseur d'alimentation de Windows : pas de vrais modes.</summary>
    public static readonly HashSet<Guid> Overlays =
    [
        new("961cc777-2547-4f9d-8174-7d86181b8a7a"),
        new("3af9b8d9-7c97-431d-ad78-34a8bfea439f"),
        new("ded574b5-45a0-4f42-8737-46345c09c238"),
    ];

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*(?:\((.*)\))?\s*(\*)?\s*$")]
    private static partial Regex LineRegex();

    /// <summary>Lit la sortie de « powercfg /list » (quelle que soit la langue de Windows).</summary>
    public static IReadOnlyList<PowerPlan> ParseList(string output)
    {
        var list = new List<PowerPlan>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r', ' ');
            var m = LineRegex().Match(line);
            if (!m.Success) continue;
            var id = Guid.Parse(m.Groups[1].Value);
            var name = m.Groups[2].Success ? m.Groups[2].Value.Trim() : id.ToString();
            if (list.Any(p => p.Id == id)) continue;
            list.Add(new PowerPlan(id, name, m.Groups[3].Success));
        }
        return list;
    }

    /// <summary>Extrait le GUID créé par « powercfg -duplicatescheme ».</summary>
    public static Guid? ParseDuplicated(string output)
    {
        var m = LineRegex().Match(output.Split('\n').FirstOrDefault(l => LineRegex().IsMatch(l.TrimEnd('\r', ' ')))?.TrimEnd('\r', ' ') ?? "");
        return m.Success ? Guid.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>Courte explication pour les modes connus.</summary>
    public static string Explain(PowerPlan plan, Guid? origin = null)
    {
        var name = plan.Name.ToLowerInvariant();
        if (plan.Id == Balanced) return "Mode par défaut de Windows : bon compromis, conseillé pour un portable.";
        if (plan.Id == PowerSaver) return "Réduit les performances pour économiser la batterie.";
        if (plan.Id == HighPerformance || name.Contains("hautes perf") || name.Contains("high perf"))
            return "Processeur toujours prêt : plus réactif, consomme davantage.";
        if (name.Contains("optimales") || name.Contains("ultimate"))
            return "Performances maximales sans aucune économie : pour PC fixe de jeu ou de travail lourd.";
        return "Mode personnalisé (fabricant ou utilisateur).";
    }
}
