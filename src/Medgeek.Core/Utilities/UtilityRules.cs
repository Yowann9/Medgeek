using Medgeek.Core.Maintenance;

namespace Medgeek.Core.Utilities;

/// <summary>Un fichier vu par l'analyseur (chemin et taille).</summary>
public sealed record FileEntry(string Path, long Size, DateTime LastWrite);

/// <summary>Un groupe de fichiers identiques (même contenu).</summary>
public sealed record DuplicateGroup(long Size, string Hash, IReadOnlyList<FileEntry> Files)
{
    /// <summary>Place récupérable en ne gardant qu'un exemplaire.</summary>
    public long Wasted => Size * (Files.Count - 1);
}

/// <summary>Taille cumulée d'un dossier (analyseur d'espace disque).</summary>
public sealed class FolderNode
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path;
    public long Size { get; set; }
    public int Files { get; set; }
    public List<FolderNode> Children { get; } = [];
    public bool Inaccessible { get; set; }
}

/// <summary>Règles pures des utilitaires (doublons, dossiers vides, analyse d'espace), testables sans Windows.</summary>
public static class UtilityRules
{
    /// <summary>Taille minimale par défaut pour chercher des doublons (les petits fichiers ne valent pas le coup).</summary>
    public const long DefaultDuplicateMinSize = 1024 * 1024;

    /// <summary>Fichiers qu'on ne propose jamais comme doublons à supprimer (système, programmes).</summary>
    public static bool IsDuplicateCandidate(string path)
    {
        var p = path.Replace('/', '\\').ToLowerInvariant();
        string[] excluded =
        [
            @"\windows\", @"\program files\", @"\program files (x86)\", @"\programdata\", @"\appdata\", @"\$recycle.bin\",
            @"\system volume information\", @"\windowsapps\", @"\.git\", @"\node_modules\",
        ];
        if (excluded.Any(e => p.Contains(e))) return false;
        var ext = System.IO.Path.GetExtension(p);
        return ext is not (".dll" or ".sys" or ".exe" or ".lnk" or ".ini" or ".tmp" or ".pf");
    }

    /// <summary>
    /// Étape 1 des doublons : ne garder que les fichiers dont la taille est partagée par au moins un autre
    /// (deux fichiers de tailles différentes ne peuvent pas être identiques).
    /// </summary>
    public static List<List<FileEntry>> GroupBySize(IEnumerable<FileEntry> files, long minSize) =>
        files.Where(f => f.Size >= minSize)
             .GroupBy(f => f.Size)
             .Where(g => g.Count() > 1)
             .Select(g => g.ToList())
             .OrderByDescending(g => g[0].Size)
             .ToList();

    /// <summary>
    /// Étape 2 : regrouper par empreinte (hash fourni par l'appelant, partiel puis complet).
    /// Les groupes d'un seul fichier sont écartés.
    /// </summary>
    public static List<List<FileEntry>> GroupByHash(IEnumerable<FileEntry> files, Func<FileEntry, string?> hash) =>
        files.Select(f => (f, h: hash(f)))
             .Where(x => x.h is not null)
             .GroupBy(x => x.h!)
             .Where(g => g.Count() > 1)
             .Select(g => g.Select(x => x.f).ToList())
             .ToList();

    /// <summary>
    /// Exemplaire à garder dans un groupe de doublons : le plus ancien (souvent l'original), puis le chemin
    /// le plus court. Les autres sont proposés.
    /// </summary>
    public static FileEntry Keeper(IReadOnlyList<FileEntry> group) =>
        group.OrderBy(f => f.LastWrite).ThenBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First();

    /// <summary>Dossier à ne jamais proposer comme « dossier vide » (Windows s'en sert même vide).</summary>
    public static bool IsEmptyFolderCandidate(string path)
    {
        if (MaintenanceRules.IsProtectedPath(path)) return false;
        var p = path.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
        // Emplacements système : ni eux ni leur contenu
        string[] system =
        [
            @"\windows", @"\program files\windowsapps", @"\$recycle.bin", @"\system volume information", @"\appdata\local\packages",
            @"\appdata\local\microsoft", @"\appdata\roaming\microsoft", @"\appdata\local\temp", @"\programdata\microsoft",
            @"\.git", @"\onedrive", @"\appdata",
        ];
        if (system.Any(e => p.EndsWith(e) || p.Contains(e + "\\"))) return false;
        // Dossiers personnels connus : jamais eux-mêmes (leurs sous-dossiers vides, oui)
        string[] library =
        [
            @"\desktop", @"\documents", @"\downloads", @"\music", @"\pictures", @"\videos", @"\favorites",
            @"\saved games", @"\searches", @"\links", @"\contacts", @"\3d objects", @"\bureau", @"\téléchargements",
        ];
        if (library.Any(e => p.EndsWith(e))) return false;
        // Un dossier à la racine d'un profil ou d'un disque n'est jamais proposé
        return p.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length >= 3;
    }

    /// <summary>Trie récursivement les enfants par taille décroissante.</summary>
    public static void SortBySize(FolderNode node)
    {
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        foreach (var c in node.Children) SortBySize(c);
    }

    /// <summary>Part (0 à 1) d'un nœud dans son parent, pour la barre de l'analyseur.</summary>
    public static double Share(long part, long total) => total <= 0 ? 0 : Math.Clamp((double)part / total, 0, 1);

    /// <summary>Extension regroupée pour le résumé par type (« .MP4 », « (sans extension) »).</summary>
    public static string ExtensionLabel(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return string.IsNullOrEmpty(ext) ? "(sans extension)" : ext.ToUpperInvariant();
    }
}

/// <summary>Extension de navigateur installée (affichage, avec signalement des sources douteuses).</summary>
public sealed record BrowserExtension(string Browser, string Profile, string Id, string Name, bool Enabled, bool FromStore, string Origin, string Folder);

/// <summary>Lecture des extensions Firefox (fichier extensions.json du profil).</summary>
public static class FirefoxExtensions
{
    public static List<(string Id, string Name, bool Active, string Location)> Parse(string json)
    {
        var list = new List<(string, string, bool, string)>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("addons", out var addons) || addons.ValueKind != System.Text.Json.JsonValueKind.Array) return list;
            foreach (var a in addons.EnumerateArray())
            {
                if (Str(a, "type") is not ("extension" or null)) continue;
                var location = Str(a, "location") ?? "";
                if (location is "app-builtin" or "app-system-defaults" or "app-system-addons") continue; // composants de Firefox
                var id = Str(a, "id") ?? "";
                var name = a.TryGetProperty("defaultLocale", out var dl) ? Str(dl, "name") : null;
                var active = a.TryGetProperty("active", out var act) && act.ValueKind == System.Text.Json.JsonValueKind.True;
                list.Add((id, name ?? id, active, location));
            }
        }
        catch (System.Text.Json.JsonException) { /* fichier en cours d'écriture */ }
        return list;
    }

    private static string? Str(System.Text.Json.JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Nom lisible d'une extension Chromium à partir de son manifest.json (avec les traductions « __MSG_x__ »).</summary>
public static class ChromiumManifest
{
    public static string? Name(string manifestJson, Func<string, string?> readLocale)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(manifestJson, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("name", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.String) return null;
            var name = n.GetString() ?? "";
            if (!name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal)) return name;
            var key = name[6..^2];
            var def = doc.RootElement.TryGetProperty("default_locale", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String ? d.GetString() : "en";
            foreach (var locale in new[] { "fr", def ?? "en", "en" }.Distinct())
            {
                var messages = readLocale(locale);
                if (messages is null) continue;
                using var m = System.Text.Json.JsonDocument.Parse(messages, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
                foreach (var p in m.RootElement.EnumerateObject())
                    if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var msg))
                        return msg.GetString();
            }
            return key;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>Une entrée du menu contextuel de l'Explorateur.</summary>
public sealed record ContextMenuEntry
{
    /// <summary>Où l'entrée apparaît (« Fichiers », « Dossiers », « Fond de dossier », « Lecteurs »).</summary>
    public required string Scope { get; init; }
    public required string Name { get; init; }
    /// <summary>Clé de registre complète de l'entrée.</summary>
    public required string KeyPath { get; init; }
    /// <summary>Commande (verbe « shell ») ou CLSID du gestionnaire (« shellex »).</summary>
    public required string Target { get; init; }
    public bool IsHandler { get; init; }
    public bool Enabled { get; init; }
    public bool FromMicrosoft { get; init; }
}

/// <summary>Règles du gestionnaire de menu contextuel.</summary>
public static class ContextMenuRules
{
    /// <summary>Emplacements du registre (sous HKEY_CLASSES_ROOT) et leur libellé.</summary>
    public static readonly (string Key, string Scope)[] Locations =
    [
        ("*", "Fichiers"),
        ("AllFilesystemObjects", "Fichiers et dossiers"),
        ("Directory", "Dossiers"),
        ("Directory\\Background", "Fond de dossier"),
        ("Folder", "Dossiers"),
        ("Drive", "Lecteurs"),
    ];

    /// <summary>Verbes de Windows à ne pas proposer (ils font partie du système).</summary>
    private static readonly HashSet<string> SystemVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennewwindow", "opennewprocess", "opennewtab", "explore", "find", "print", "printto", "edit", "runas", "runasuser",
        "cmd", "powershell", "pintohome", "pintostartscreen", "properties", "openinwt", "UpdateEncryptionSettings",
        "change-passphrase", "change-pin", "encrypt-bde", "encrypt-bde-elev", "manage-bde", "resume-bde", "resume-bde-elev", "unlock-bde",
        "format", "eject", "Library Location", "Sharing", "WorkFolders", "EncryptionContextMenuHandler", "OfflineFilesContextMenu",
    };

    public static bool IsSystemVerb(string verb) => SystemVerbs.Contains(verb);

    /// <summary>Nom d'affichage d'un verbe : MUIVerb, sinon valeur par défaut sans « &amp; », sinon le nom de la clé.</summary>
    public static string DisplayName(string keyName, string? muiVerb, string? defaultValue)
    {
        string? candidate = !string.IsNullOrWhiteSpace(muiVerb) && !muiVerb.StartsWith('@') ? muiVerb : defaultValue;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith('@') || candidate.StartsWith('{')) candidate = keyName;
        return candidate.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();
    }

    /// <summary>CLSID présent dans la valeur par défaut d'un gestionnaire (ou dans le nom de sa clé).</summary>
    public static string? Clsid(string keyName, string? defaultValue)
    {
        foreach (var s in new[] { defaultValue, keyName })
        {
            var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"\{[0-9A-Fa-f-]{36}\}");
            if (m.Success) return m.Value.ToUpperInvariant();
        }
        return null;
    }
}
