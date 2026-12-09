using System.Text.Json.Serialization;
using Medgeek.Core.Maintenance;

namespace Medgeek.Core.Debloat;

/// <summary>Ruche de registre utilisée par un réglage.</summary>
public enum RegHive
{
    /// <summary>HKEY_CURRENT_USER : l'utilisateur qui a lancé Medgeek.</summary>
    CurrentUser,
    /// <summary>HKEY_LOCAL_MACHINE : tout le PC.</summary>
    LocalMachine,
}

/// <summary>Type de valeur de registre géré par le debloat.</summary>
public enum RegKind
{
    DWord,
    String,
}

/// <summary>Type de démarrage d'un service Windows (valeur « Start » du registre).</summary>
public enum ServiceStart
{
    Automatique = 2,
    Manuel = 3,
    Desactive = 4,
}

/// <summary>Famille de réglages, pour regrouper l'affichage.</summary>
public enum DebloatCategory
{
    /// <summary>Applications préinstallées.</summary>
    Applications,
    Confidentialite,
    Interface,
    Performance,
    /// <summary>Réglages de Windows Update.</summary>
    MiseAJour,
}

/// <summary>État d'un réglage sur le PC analysé.</summary>
public enum TweakState
{
    /// <summary>Pas encore analysé.</summary>
    Inconnu,
    /// <summary>Le PC est dans l'état d'origine : le réglage peut être appliqué.</summary>
    NonApplique,
    /// <summary>Une partie seulement est en place.</summary>
    Partiel,
    /// <summary>Déjà en place (par Medgeek, un autre outil ou l'utilisateur).</summary>
    Applique,
    /// <summary>Rien à faire sur ce PC (application absente, tâche inexistante…).</summary>
    NonConcerne,
}

// =========================================================================================
// Actions élémentaires d'un réglage
// =========================================================================================

/// <summary>Une modification élémentaire. Chaque action sait décrire son effet en français.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RegistryValueAction), "registre")]
[JsonDerivedType(typeof(ServiceStartAction), "service")]
[JsonDerivedType(typeof(ScheduledTaskAction), "tache")]
[JsonDerivedType(typeof(AppxRemoveAction), "appx")]
public abstract record TweakAction
{
    public abstract string Describe();
}

/// <summary>Écrit une valeur de registre. <paramref name="Data"/> : nombre décimal pour un DWORD, texte sinon.</summary>
public sealed record RegistryValueAction(RegHive Hive, string Key, string Name, RegKind Kind, string Data) : TweakAction
{
    public string HiveName => Hive == RegHive.CurrentUser ? "HKCU" : "HKLM";
    public override string Describe() =>
        $@"Registre {HiveName}\{Key} : {(Name.Length == 0 ? "(par défaut)" : Name)} = {(Kind == RegKind.String ? $"\"{Data}\"" : Data)}";
}

/// <summary>Change le type de démarrage d'un service.</summary>
public sealed record ServiceStartAction(string Service, ServiceStart Start) : TweakAction
{
    public override string Describe() => $"Service {Service} : démarrage {DebloatRules.StartText(Start)}";
}

/// <summary>Active ou désactive une tâche planifiée (chemin complet, ex. \Microsoft\Windows\…\Nom).</summary>
public sealed record ScheduledTaskAction(string TaskPath, bool Enabled = false) : TweakAction
{
    public override string Describe() => $"Tâche planifiée {TaskPath} : {(Enabled ? "activée" : "désactivée")}";
}

/// <summary>
/// Retire une application du Store pour l'utilisateur courant. <paramref name="PackagePattern"/>
/// accepte les jokers « * ». L'application reste dans Windows : elle peut être réinscrite à l'identique.
/// <paramref name="StoreId"/> : identifiant Microsoft Store pour réinstaller en secours.
/// </summary>
public sealed record AppxRemoveAction(string PackagePattern, string DisplayName, string? StoreId = null) : TweakAction
{
    public override string Describe() => $"Application {DisplayName} ({PackagePattern}) : retirée";
}

// =========================================================================================
// Réglage complet
// =========================================================================================

/// <summary>Un réglage proposé à l'utilisateur (une case à cocher).</summary>
public sealed record TweakDefinition
{
    public required string Id { get; init; }
    public required DebloatCategory Category { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Faible;
    /// <summary>Coché par défaut (réglage recommandé sur un PC client).</summary>
    public bool Recommended { get; init; }
    /// <summary>Mise en garde affichée en orange.</summary>
    public string? Warning { get; init; }
    /// <summary>Uniquement sous Windows 11 (build 22000 et plus).</summary>
    public bool Windows11Only { get; init; }
    /// <summary>Effet visible après redémarrage de l'Explorateur ou de la session.</summary>
    public bool NeedsExplorerRestart { get; init; }
    public required IReadOnlyList<TweakAction> Actions { get; init; }
}

// =========================================================================================
// Annulation
// =========================================================================================

/// <summary>Ce qu'il faut savoir pour remettre une action dans son état d'origine.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RegistryUndo), "registre")]
[JsonDerivedType(typeof(ServiceUndo), "service")]
[JsonDerivedType(typeof(TaskUndo), "tache")]
[JsonDerivedType(typeof(AppxUndo), "appx")]
public abstract record UndoEntry
{
    /// <summary>Réglage à l'origine de la modification.</summary>
    public required string TweakId { get; init; }
    /// <summary>Remis en état avec succès.</summary>
    public bool Restored { get; set; }
    public abstract string Describe();
}

/// <summary>
/// Valeur de registre avant modification. <see cref="Existed"/> faux : la valeur n'existait pas
/// et sera supprimée. <see cref="CreatedKey"/> : clé créée par Medgeek, supprimée à l'annulation.
/// </summary>
public sealed record RegistryUndo : UndoEntry
{
    public required RegHive Hive { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public bool Existed { get; init; }
    /// <summary>Type d'origine, tel que renvoyé par Windows (DWord, String, QWord, ExpandString, Binary, MultiString).</summary>
    public string? OriginalKind { get; init; }
    /// <summary>Valeur d'origine (DWORD/QWORD en décimal, binaire en hexadécimal, multi-chaînes séparées par \n).</summary>
    public string? OriginalData { get; init; }
    public string? CreatedKey { get; init; }
    public override string Describe() => $@"{(Hive == RegHive.CurrentUser ? "HKCU" : "HKLM")}\{Key} : {(Name.Length == 0 ? "(par défaut)" : Name)}";
}

public sealed record ServiceUndo : UndoEntry
{
    public required string Service { get; init; }
    public required int OriginalStart { get; init; }
    public bool OriginalDelayed { get; init; }
    public override string Describe() => $"Service {Service}";
}

public sealed record TaskUndo : UndoEntry
{
    public required string TaskPath { get; init; }
    public required bool OriginalEnabled { get; init; }
    public override string Describe() => $"Tâche {TaskPath}";
}

public sealed record AppxUndo : UndoEntry
{
    public required string PackageName { get; init; }
    public required string PackageFullName { get; init; }
    public string? InstallLocation { get; init; }
    public string? DisplayName { get; init; }
    public string? StoreId { get; init; }
    public override string Describe() => $"Application {DisplayName ?? PackageName}";
}

/// <summary>Une séance de debloat : tout ce qui a été modifié, dans l'ordre.</summary>
public sealed class UndoSession
{
    public string Id { get; set; } = "";
    public DateTime Date { get; set; }
    public string Machine { get; set; } = "";
    public string User { get; set; } = "";
    /// <summary>Titres des réglages appliqués, pour l'affichage.</summary>
    public List<string> Tweaks { get; set; } = [];
    public List<UndoEntry> Entries { get; set; } = [];

    /// <summary>Plus rien à annuler (tout a été rétabli, ou rien n'avait été modifié).</summary>
    [JsonIgnore]
    public bool FullyRestored => Entries.All(e => e.Restored);
}
