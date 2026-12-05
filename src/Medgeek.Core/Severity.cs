namespace Medgeek.Core;

/// <summary>Niveau de gravité affiché sous forme de voyant.</summary>
public enum Severity
{
    /// <summary>Pas de valeur ou non évalué (gris).</summary>
    Unknown = 0,
    /// <summary>Tout va bien (vert).</summary>
    Ok = 1,
    /// <summary>Information neutre (bleu).</summary>
    Info = 2,
    /// <summary>À surveiller (orange).</summary>
    Warning = 3,
    /// <summary>Problème sérieux (rouge).</summary>
    Critical = 4,
}

/// <summary>Un problème ou constat détecté par un module.</summary>
/// <param name="Id">Identifiant stable (ex. "disk.smart.reallocated").</param>
/// <param name="Severity">Gravité.</param>
/// <param name="Title">Titre court lisible par un client.</param>
/// <param name="Detail">Détail technique.</param>
/// <param name="Suggestion">Correction proposée, si applicable.</param>
public sealed record Finding(string Id, Severity Severity, string Title, string Detail, string? Suggestion = null);
