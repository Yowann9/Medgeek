namespace Medgeek.Core.Diagnostics;

/// <summary>
/// Score de santé sur 100. Chaque problème retire des points selon sa gravité,
/// avec un plafond par gravité pour qu'une avalanche de petits défauts ne masque pas l'essentiel.
/// </summary>
public static class HealthScore
{
    public const int CriticalPenalty = 20;
    public const int WarningPenalty = 6;
    public const int MaxWarningPenalty = 30;

    public static int Compute(IEnumerable<Finding> findings)
    {
        var list = findings.ToList();
        int critical = list.Count(f => f.Severity == Severity.Critical);
        int warning = list.Count(f => f.Severity == Severity.Warning);
        int penalty = critical * CriticalPenalty + Math.Min(warning * WarningPenalty, MaxWarningPenalty);
        int score = Math.Clamp(100 - penalty, 0, 100);
        // Un seul problème critique suffit à interdire le "vert"
        if (critical > 0) score = Math.Min(score, 69);
        return score;
    }

    /// <summary>Couleur associée au score : vert ≥ 80, orange ≥ 50, rouge en dessous.</summary>
    public static Severity Level(int score) => score switch
    {
        >= 80 => Severity.Ok,
        >= 50 => Severity.Warning,
        _ => Severity.Critical,
    };

    /// <summary>Phrase compréhensible par un client.</summary>
    public static string Verdict(int score) => Level(score) switch
    {
        Severity.Ok => "Votre ordinateur est en bon état.",
        Severity.Warning => "Votre ordinateur fonctionne, mais quelques points méritent une intervention.",
        _ => "Votre ordinateur présente des problèmes qui nécessitent une intervention.",
    };
}
