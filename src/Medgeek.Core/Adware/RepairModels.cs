using System.Text.Json;
using System.Text.Json.Serialization;
using Medgeek.Core.Debloat;

namespace Medgeek.Core.Adware;

/// <summary>Réparations système façon AdwCleaner (réinitialisations après une infection).</summary>
public enum RepairKind
{
    Dns,
    Proxy,
    BrowserPolicies,
    Hosts,
    Winsock,
    TcpIp,
    Firewall,
    WindowsUpdate,
}

/// <summary>Une réparation proposée et ce que l'analyse en dit.</summary>
public sealed record RepairInfo(RepairKind Kind, string Title, string Description, bool NeedsReboot, string? Warning)
{
    /// <summary>L'analyse a trouvé un signe concret qui justifie la réparation.</summary>
    public bool Advised { get; init; }
    /// <summary>Ce que l'analyse a vu (vide si rien).</summary>
    public string Finding { get; init; } = "";
}

/// <summary>Sauvegarde prise avant une réparation, pour pouvoir revenir en arrière.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RegistryBackup), "registre")]
[JsonDerivedType(typeof(FileBackup), "fichier")]
[JsonDerivedType(typeof(FirewallBackup), "pare-feu")]
[JsonDerivedType(typeof(FolderRenameBackup), "dossier")]
public abstract class RepairBackup
{
    public bool Restored { get; set; }
    public abstract string Describe();
}

/// <summary>Clé exportée avec reg.exe (réimportée à l'identique).</summary>
public sealed class RegistryBackup : RepairBackup
{
    public string Key { get; set; } = "";
    public string ExportFile { get; set; } = "";
    /// <summary>La clé n'existait pas : la restauration consiste à la supprimer si elle a été recréée.</summary>
    public bool Absent { get; set; }
    public override string Describe() => "Registre : " + Key;
}

public sealed class FileBackup : RepairBackup
{
    public string Original { get; set; } = "";
    public string Copy { get; set; } = "";
    public override string Describe() => "Fichier : " + Original;
}

public sealed class FirewallBackup : RepairBackup
{
    public string ExportFile { get; set; } = "";
    public override string Describe() => "Règles du pare-feu Windows";
}

public sealed class FolderRenameBackup : RepairBackup
{
    public string Original { get; set; } = "";
    public string Renamed { get; set; } = "";
    public override string Describe() => "Dossier : " + Original;
}

/// <summary>Séance de réparations (enregistrée sur le PC, dans la quarantaine Medgeek).</summary>
public sealed class RepairSession
{
    public string Id { get; set; } = "";
    public DateTime Date { get; set; } = DateTime.Now;
    public string Machine { get; set; } = Environment.MachineName;
    public string User { get; set; } = Environment.UserName;
    public List<RepairKind> Repairs { get; set; } = [];
    public List<RepairBackup> Backups { get; set; } = [];
    [JsonIgnore] public string Folder { get; set; } = "";
    [JsonIgnore] public bool FullyRestored => Backups.Count == 0 || Backups.All(b => b.Restored);

    public static string Serialize(RepairSession s) => JsonSerializer.Serialize(s, AdwareRules.JsonOptions);
    public static RepairSession? Deserialize(string json) => JsonSerializer.Deserialize<RepairSession>(json, AdwareRules.JsonOptions);
}

public static class RepairCatalog
{
    public static IReadOnlyList<RepairInfo> All() =>
    [
        new(RepairKind.Proxy, "Réinitialiser le proxy",
            "Supprime un proxy ou un script de configuration imposé (souvent posé par un adware pour espionner ou détourner la navigation).",
            false, "Ne pas utiliser sur un PC d'entreprise qui passe volontairement par un proxy."),
        new(RepairKind.BrowserPolicies, "Supprimer les stratégies imposées aux navigateurs",
            "Retire le message « Géré par votre organisation » : page d'accueil, moteur de recherche ou extensions forcés dans Chrome, Edge, Brave et Firefox. Les réglages posés par le debloat de Medgeek sont conservés.",
            false, "Ne pas utiliser sur un PC géré par une entreprise ou une école."),
        new(RepairKind.Hosts, "Remettre le fichier hosts d'origine",
            "Annule les redirections de sites ou les blocages de sites de sécurité ajoutés au fichier hosts.",
            false, null),
        new(RepairKind.Dns, "Vider le cache DNS",
            "Oublie les adresses de sites mémorisées (utile après un changement de DNS ou de hosts).",
            false, null),
        new(RepairKind.Winsock, "Réinitialiser Winsock",
            "Répare la couche réseau de Windows quand Internet ne fonctionne plus après la suppression d'un logiciel indésirable ou d'un VPN.",
            true, null),
        new(RepairKind.TcpIp, "Réinitialiser TCP/IP",
            "Remet les réglages réseau de Windows par défaut.",
            true, "Une adresse IP fixe éventuelle sera perdue (notez-la avant)."),
        new(RepairKind.Firewall, "Réinitialiser le pare-feu Windows",
            "Supprime les règles ajoutées par des logiciels (y compris indésirables) et réactive le pare-feu. Les règles actuelles sont exportées avant.",
            false, "Certains jeux ou logiciels redemanderont l'autorisation au premier lancement."),
        new(RepairKind.WindowsUpdate, "Réinitialiser Windows Update",
            "Vide le cache des mises à jour (SoftwareDistribution, catroot2) quand Windows Update reste bloqué ou en erreur. Les anciens dossiers sont renommés, pas supprimés.",
            true, null),
    ];

    /// <summary>Contenu d'origine du fichier hosts de Windows (sans aucune entrée active).</summary>
    public const string DefaultHosts =
        "# Copyright (c) 1993-2009 Microsoft Corp.\r\n" +
        "#\r\n" +
        "# This is a sample HOSTS file used by Microsoft TCP/IP for Windows.\r\n" +
        "#\r\n" +
        "# localhost name resolution is handled within DNS itself.\r\n" +
        "#\t127.0.0.1       localhost\r\n" +
        "#\t::1             localhost\r\n";

    /// <summary>Clés de stratégies de navigateurs (sous HKLM et HKCU).</summary>
    public static readonly string[] BrowserPolicyKeys =
    [
        @"SOFTWARE\Policies\Google\Chrome",
        @"SOFTWARE\Policies\Microsoft\Edge",
        @"SOFTWARE\Policies\BraveSoftware\Brave",
        @"SOFTWARE\Policies\Mozilla\Firefox",
        @"SOFTWARE\Policies\Chromium",
        @"SOFTWARE\Policies\Opera Software\Opera",
    ];

    /// <summary>Valeurs de stratégies posées par le debloat de Medgeek, à ne pas retirer (clé → noms).</summary>
    public static Dictionary<string, HashSet<string>> MedgeekPolicyValues()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in DebloatCatalog.Default().SelectMany(t => t.Actions).OfType<RegistryValueAction>())
        {
            if (!BrowserPolicyKeys.Any(k => a.Key.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
            if (!map.TryGetValue(a.Key, out var set)) map[a.Key] = set = new(StringComparer.OrdinalIgnoreCase);
            set.Add(a.Name);
        }
        return map;
    }

    /// <summary>
    /// Stratégies typiques d'un détournement de navigateur (page d'accueil, recherche, extensions forcées, proxy).
    /// Les autres (souvent posées par un outil d'optimisation) sont signalées sans être conseillées.
    /// </summary>
    public static bool IsHijackPolicy(string name)
    {
        var n = name.ToLowerInvariant();
        return n.StartsWith("homepage") || n.StartsWith("restoreonstartup") || n.StartsWith("defaultsearchprovider")
               || n.StartsWith("newtabpage") || n.StartsWith("extensioninstallforcelist") || n.StartsWith("extensionsettings")
               || n.StartsWith("proxy") || n is "searchengines" or "homepage" or "extensions" or "startpage";
    }

    /// <summary>Doit-on retirer cette valeur de stratégie ? (non si posée par Medgeek avec la même donnée)</summary>
    public static bool ShouldRemovePolicy(string key, string name, IReadOnlyDictionary<string, HashSet<string>> kept) =>
        !(kept.TryGetValue(key, out var set) && set.Contains(name));

    /// <summary>Proxy WinHTTP défini dans la valeur binaire « WinHttpSettings » (null si connexion directe).</summary>
    public static string? WinHttpProxy(byte[]? data)
    {
        if (data is null || data.Length < 16) return null;
        int len = BitConverter.ToInt32(data, 12);
        if (len <= 0 || 16 + len > data.Length) return null;
        return System.Text.Encoding.ASCII.GetString(data, 16, len);
    }

    /// <summary>Chemin de la DLL d'une entrée du catalogue Winsock (début de « PackedCatalogItem », texte ANSI).</summary>
    public static string? WinsockProviderPath(byte[]? packed)
    {
        if (packed is null || packed.Length == 0) return null;
        int end = Array.IndexOf(packed, (byte)0);
        if (end <= 0) return null;
        return System.Text.Encoding.Default.GetString(packed, 0, Math.Min(end, 260));
    }

    /// <summary>Fournisseur Winsock de Windows (mswsock, rsvpsp, winrnr, napinsp, pnrpnsp, nlansp, wshbth…) ?</summary>
    public static bool IsWindowsWinsockProvider(string path)
    {
        var p = path.Replace('/', '\\').ToLowerInvariant();
        return p.Contains(@"\system32\") || p.Contains(@"\syswow64\");
    }
}
