using System.Text.Json.Serialization;

namespace Medgeek.Core.Adware;

/// <summary>Nature de l'élément détecté (détermine l'action de quarantaine).</summary>
public enum DetectionKind
{
    Programme,
    Dossier,
    Fichier,
    CleRegistre,
    ValeurRegistre,
    Tache,
    Service,
    Demarrage,
    Raccourci,
    Extension,
    Proxy,
    Hosts,
    Defender,
}

/// <summary>
/// Une règle de détection (fichier data\regles-adware.json, modifiable).
/// Les noms sont des expressions régulières insensibles à la casse ; les chemins acceptent
/// les variables d'environnement (%LOCALAPPDATA%…) et « * » dans le dernier élément.
/// </summary>
public sealed class AdwareRule
{
    public string Id { get; set; } = "";
    public string Nom { get; set; } = "";
    /// <summary>Ex. « Navigateur publicitaire », « Barre d'outils », « Optimiseur douteux ».</summary>
    public string Categorie { get; set; } = "";
    /// <summary>Critical = indésirable à retirer ; Warning = à vérifier ; Info = signalé seulement.</summary>
    public Severity Gravite { get; set; } = Severity.Warning;
    public string? Description { get; set; }
    /// <summary>Nom affiché dans « Applications installées ».</summary>
    public List<string> Programmes { get; set; } = [];
    /// <summary>Éditeur dans « Applications installées ».</summary>
    public List<string> Editeurs { get; set; } = [];
    public List<string> Dossiers { get; set; } = [];
    public List<string> Fichiers { get; set; } = [];
    /// <summary>Clés complètes, ex. HKCU\Software\Editeur.</summary>
    public List<string> Cles { get; set; } = [];
    /// <summary>Chemin ou nom de la tâche planifiée.</summary>
    public List<string> Taches { get; set; } = [];
    /// <summary>Nom interne ou nom affiché du service.</summary>
    public List<string> Services { get; set; } = [];
    /// <summary>Nom ou commande d'une entrée de démarrage.</summary>
    public List<string> Demarrage { get; set; } = [];
    /// <summary>Identifiants d'extensions Chrome / Edge (32 lettres).</summary>
    public List<string> Extensions { get; set; } = [];
}

public sealed class AdwareRuleSet
{
    public int Version { get; set; } = 1;
    public string? Commentaire { get; set; }
    public List<AdwareRule> Regles { get; set; } = [];
}

/// <summary>Un élément trouvé par l'analyse.</summary>
public sealed record Detection
{
    public required DetectionKind Kind { get; init; }
    /// <summary>Nom de la menace ou de l'anomalie (ex. « Wave Browser », « Raccourci détourné »).</summary>
    public required string Name { get; init; }
    /// <summary>Emplacement : chemin, clé, tâche, service…</summary>
    public required string Location { get; init; }
    public required Severity Severity { get; init; }
    /// <summary>« Règle : … », « Heuristique : … » ou « Microsoft Defender ».</summary>
    public required string Source { get; init; }
    public string Category { get; init; } = "";
    public string Detail { get; init; } = "";
    /// <summary>Valeur de registre visée (ValeurRegistre, Demarrage dans une clé Run).</summary>
    public string? ValueName { get; init; }
    /// <summary>Données complémentaires (clé de désinstallation d'un programme, cible d'un raccourci…).</summary>
    public string? Extra { get; init; }
    public string? RuleId { get; init; }

    /// <summary>Identifiant stable, utilisé par la liste blanche.</summary>
    public string Key => AdwareRules.DetectionKey(Kind, Location, ValueName);

    /// <summary>Medgeek sait traiter l'élément (quarantaine ou désinstallation).</summary>
    public bool CanAct => Kind is not (DetectionKind.Defender or DetectionKind.Hosts or DetectionKind.Extension);
}

/// <summary>Exception de la liste blanche : jamais signalée.</summary>
public sealed class WhitelistEntry
{
    /// <summary>Expression régulière comparée à la clé, au nom et à l'emplacement de la détection.</summary>
    public string Motif { get; set; } = "";
    public string Raison { get; set; } = "";
}

public sealed class Whitelist
{
    public List<WhitelistEntry> Entrees { get; set; } = [];
}

// =========================================================================================
// Quarantaine
// =========================================================================================

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(FileQuarantine), "fichier")]
[JsonDerivedType(typeof(RegistryQuarantine), "registre")]
[JsonDerivedType(typeof(TaskQuarantine), "tache")]
[JsonDerivedType(typeof(ServiceQuarantine), "service")]
[JsonDerivedType(typeof(ShortcutQuarantine), "raccourci")]
[JsonDerivedType(typeof(ProgramRemoval), "programme")]
public abstract record QuarantineItem
{
    public required string DetectionName { get; init; }
    public bool Restored { get; set; }
    /// <summary>Peut être remis en place (une désinstallation ne l'est pas).</summary>
    [JsonIgnore] public virtual bool Restorable => true;
    public abstract string Describe();
}

/// <summary>Fichier ou dossier déplacé dans la quarantaine.</summary>
public sealed record FileQuarantine : QuarantineItem
{
    public required string OriginalPath { get; init; }
    public required string StoredPath { get; init; }
    public bool IsDirectory { get; init; }
    public override string Describe() => (IsDirectory ? "Dossier " : "Fichier ") + OriginalPath;
}

/// <summary>Clé ou valeur supprimée après export .reg.</summary>
public sealed record RegistryQuarantine : QuarantineItem
{
    public required string KeyPath { get; init; }
    public string? ValueName { get; init; }
    public required string RegFile { get; init; }
    public override string Describe() => ValueName is null ? $"Clé {KeyPath}" : $"Valeur {KeyPath} : {ValueName}";
}

/// <summary>Tâche planifiée supprimée après export XML.</summary>
public sealed record TaskQuarantine : QuarantineItem
{
    public required string TaskPath { get; init; }
    public required string XmlFile { get; init; }
    public override string Describe() => $"Tâche {TaskPath}";
}

/// <summary>Service arrêté et désactivé (pas supprimé).</summary>
public sealed record ServiceQuarantine : QuarantineItem
{
    public required string Service { get; init; }
    public required int OriginalStart { get; init; }
    public bool OriginalDelayed { get; init; }
    public override string Describe() => $"Service {Service}";
}

/// <summary>Raccourci réparé (copie d'origine conservée).</summary>
public sealed record ShortcutQuarantine : QuarantineItem
{
    public required string ShortcutPath { get; init; }
    public required string BackupFile { get; init; }
    public override string Describe() => $"Raccourci {ShortcutPath}";
}

/// <summary>Programme désinstallé par son désinstalleur officiel (trace seulement).</summary>
public sealed record ProgramRemoval : QuarantineItem
{
    public required string Program { get; init; }
    public int ExitCode { get; init; }
    [JsonIgnore] public override bool Restorable => false;
    public override string Describe() => $"Programme {Program} (désinstallé)";
}

public sealed class QuarantineSession
{
    public string Id { get; set; } = "";
    public DateTime Date { get; set; }
    public string Machine { get; set; } = "";
    public string User { get; set; } = "";
    public List<QuarantineItem> Items { get; set; } = [];

    [JsonIgnore] public bool FullyRestored => Items.Where(i => i.Restorable).All(i => i.Restored);
}
