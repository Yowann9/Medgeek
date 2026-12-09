using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Medgeek.Core.Logging;

namespace Medgeek.Core.Adware;

/// <summary>Règles pures de l'anti-adware (testables sans Windows).</summary>
public static class AdwareRules
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    /// <summary>Le texte correspond-il à l'un des motifs (expressions régulières, insensibles à la casse) ?</summary>
    public static bool MatchesAny(IEnumerable<string> patterns, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            try
            {
                if (Regex.IsMatch(text, p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)) return true;
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                AppLog.Warn($"Motif de règle invalide ignoré : {p}");
            }
        }
        return false;
    }

    /// <summary>Remplace les %VARIABLES% avec le dictionnaire fourni (insensible à la casse).</summary>
    public static string ExpandPath(string pattern, IReadOnlyDictionary<string, string> env) =>
        Regex.Replace(pattern ?? "", "%([^%]+)%", m =>
            env.TryGetValue(m.Groups[1].Value, out var v) ? v.TrimEnd('\\') : m.Value);

    /// <summary>Le chemin contient-il encore une variable non résolue ?</summary>
    public static bool HasUnresolvedVariable(string path) => Regex.IsMatch(path, "%[^%]+%");

    public static string DetectionKey(DetectionKind kind, string location, string? valueName) =>
        $"{kind}|{location}|{valueName}".ToLowerInvariant();

    /// <summary>La détection est-elle couverte par la liste blanche ?</summary>
    public static bool IsWhitelisted(Detection d, Whitelist whitelist) =>
        whitelist.Entrees.Any(e =>
            MatchesAny([e.Motif], d.Key) || MatchesAny([e.Motif], d.Name) || MatchesAny([e.Motif], d.Location));

    /// <summary>Entrée de liste blanche qui couvre exactement cette détection.</summary>
    public static WhitelistEntry ExactEntry(Detection d, string reason) =>
        new() { Motif = "^" + Regex.Escape(d.Key) + "$", Raison = reason };

    // -------------------------------------------------------------------------------------
    // Heuristiques
    // -------------------------------------------------------------------------------------

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "iexplore.exe", "vivaldi.exe",
    };

    public static bool IsBrowser(string? targetPath) =>
        !string.IsNullOrWhiteSpace(targetPath) && Browsers.Contains(FileNameOf(targetPath.Trim().Trim('"')));

    /// <summary>Nom de fichier d'un chemin Windows (indépendant du système qui exécute les tests).</summary>
    public static string FileNameOf(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    private static readonly Regex UrlInArgs = new(@"(https?://|www\.)[^\s""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Raccourci de navigateur détourné : le navigateur est lancé avec une adresse imposée
    /// (page publicitaire ou moteur de recherche piégé). Renvoie l'adresse, ou null.
    /// Les applications web installées (--app=, --app-id=, --profile-directory seul) sont légitimes.
    /// </summary>
    public static string? HijackedShortcutUrl(string? target, string? arguments)
    {
        if (!IsBrowser(target) || string.IsNullOrWhiteSpace(arguments)) return null;
        if (arguments.Contains("--app=", StringComparison.OrdinalIgnoreCase)
            || arguments.Contains("--app-id=", StringComparison.OrdinalIgnoreCase)) return null;
        var m = UrlInArgs.Match(arguments);
        return m.Success ? m.Value : null;
    }

    /// <summary>
    /// Emplacement modifiable sans droits administrateur (où s'installent les logiciels indésirables) :
    /// Temp, AppData, Public, racine de ProgramData.
    /// </summary>
    public static bool IsUserWritableLocation(string? path, IReadOnlyDictionary<string, string> env)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Trim().Trim('"');
        foreach (var v in new[] { "TEMP", "APPDATA", "LOCALAPPDATA", "PUBLIC" })
            if (env.TryGetValue(v, out var root) && root.Length > 3 && p.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        // Exécutable posé directement dans ProgramData\<dossier>\ (pas dans Microsoft\…)
        if (env.TryGetValue("PROGRAMDATA", out var pd) && pd.Length > 3)
        {
            var prefix = pd.TrimEnd('\\') + "\\";
            if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && !p[prefix.Length..].StartsWith("Microsoft\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Extrait le chemin de l'exécutable d'une ligne de commande (guillemets ou premier « .exe »).</summary>
    public static string ExecutableOf(string? command)
    {
        var c = (command ?? "").Trim();
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    /// <summary>
    /// Lignes actives du fichier hosts qui ne sont pas les entrées standard (localhost).
    /// </summary>
    public static List<string> CustomHostsEntries(string content)
    {
        var result = new List<string>();
        foreach (var raw in (content ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (parts.Skip(1).All(h => h.Equals("localhost", StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(string.Join(' ', parts));
        }
        return result;
    }

    /// <summary>
    /// Entrée hosts qui vise un site sensible (moteur de recherche, mises à jour, antivirus, paiement) :
    /// redirection ou blocage typiques d'un logiciel malveillant.
    /// </summary>
    public static bool IsSensitiveHostsEntry(string entry) =>
        MatchesAny([@"\b(google|bing|microsoft|windowsupdate|avast|avg|kaspersky|malwarebytes|eset|bitdefender|norton|mcafee|virustotal|paypal)\.(com|net|fr|org)\b"], entry);

    // -------------------------------------------------------------------------------------
    // Extensions Chrome / Edge
    // -------------------------------------------------------------------------------------

    public sealed record ChromiumExtension(string Id, string? Name, int Location, bool FromWebstore, bool Enabled);

    /// <summary>
    /// Lit les extensions d'un fichier « Preferences » ou « Secure Preferences » de Chrome / Edge.
    /// Location : 1 = installée par l'utilisateur, 4 = décompressée, 5/10 = composant intégré,
    /// 2/3/6 = installée par un programme externe, 7 = imposée par une stratégie.
    /// </summary>
    public static List<ChromiumExtension> ParseChromiumExtensions(string json)
    {
        var list = new List<ChromiumExtension>();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("extensions", out var ext) || !ext.TryGetProperty("settings", out var settings)
                || settings.ValueKind != JsonValueKind.Object) return list;
            foreach (var p in settings.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                var location = p.Value.TryGetProperty("location", out var l) && l.TryGetInt32(out var li) ? li : 0;
                if (location is 5 or 10) continue; // composants du navigateur
                string? name = null;
                if (p.Value.TryGetProperty("manifest", out var man) && man.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    name = n.GetString();
                var webstore = p.Value.TryGetProperty("from_webstore", out var w) && w.ValueKind == JsonValueKind.True;
                var enabled = !(p.Value.TryGetProperty("state", out var s) && s.TryGetInt32(out var si) && si == 0);
                list.Add(new ChromiumExtension(p.Name, name, location, webstore, enabled));
            }
        }
        catch (JsonException) { /* fichier en cours d'écriture ou corrompu : ignoré */ }
        return list;
    }

    public static bool IsExtensionId(string s) => Regex.IsMatch(s ?? "", "^[a-p]{32}$");

    /// <summary>
    /// Entrée d'extension imposée par stratégie (« id;adresse de mise à jour »). Une adresse hors
    /// des magasins officiels est le signe d'une extension publicitaire forcée.
    /// </summary>
    public static (string Id, string? UpdateUrl, bool Official) ParseForcedExtension(string value)
    {
        var parts = (value ?? "").Split(';', 2);
        var id = parts[0].Trim();
        var url = parts.Length > 1 ? parts[1].Trim() : null;
        var official = url is null
                       || url.Contains("clients2.google.com", StringComparison.OrdinalIgnoreCase)
                       || url.Contains("edge.microsoft.com", StringComparison.OrdinalIgnoreCase);
        return (id, url, official);
    }

    // -------------------------------------------------------------------------------------
    // Fichiers de règles et de liste blanche
    // -------------------------------------------------------------------------------------

    /// <summary>Charge les règles ; si le fichier n'existe pas, il est créé avec les règles par défaut.</summary>
    public static AdwareRuleSet LoadRules(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var set = JsonSerializer.Deserialize<AdwareRuleSet>(File.ReadAllText(path), JsonOptions);
                if (set is { Regles.Count: > 0 })
                {
                    // Règles d'une version plus ancienne : on ajoute les nouvelles règles intégrées,
                    // sans toucher à celles (éventuellement modifiées) déjà présentes dans le fichier.
                    if (UpgradeRules(set, AdwareDefaults.Rules())) TrySave(path, set);
                    return set;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Règles anti-adware illisibles ({path}) : règles intégrées utilisées.", ex);
            return AdwareDefaults.Rules();
        }
        var defaults = AdwareDefaults.Rules();
        TrySave(path, defaults);
        return defaults;
    }

    /// <summary>Complète un fichier de règles ancien avec les règles intégrées qui lui manquent.</summary>
    public static bool UpgradeRules(AdwareRuleSet file, AdwareRuleSet defaults)
    {
        if (file.Version >= defaults.Version) return false;
        var ids = new HashSet<string>(file.Regles.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        file.Regles.AddRange(defaults.Regles.Where(r => !ids.Contains(r.Id)));
        file.Version = defaults.Version;
        return true;
    }

    public static Whitelist LoadWhitelist(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Whitelist>(File.ReadAllText(path), JsonOptions) ?? AdwareDefaults.WhitelistDefaults();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Liste blanche illisible ({path}) : liste par défaut utilisée.", ex);
            return AdwareDefaults.WhitelistDefaults();
        }
        var defaults = AdwareDefaults.WhitelistDefaults();
        TrySave(path, defaults);
        return defaults;
    }

    public static bool TrySave<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Enregistrement impossible : {path}", ex);
            return false;
        }
    }
}

/// <summary>Séances de quarantaine (un dossier par séance, avec quarantaine.json).</summary>
public sealed class QuarantineStore
{
    public const string FileName = "quarantaine.json";

    public QuarantineStore(string root) => Root = root;

    public string Root { get; }

    public string FolderOf(QuarantineSession s) => Path.Combine(Root, s.Id);

    public void Save(QuarantineSession session)
    {
        var path = Path.Combine(FolderOf(session), FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(session));
        File.Move(tmp, path, overwrite: true);
    }

    public List<QuarantineSession> LoadAll()
    {
        var result = new List<QuarantineSession>();
        if (!Directory.Exists(Root)) return result;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var file = Path.Combine(dir, FileName);
            if (!File.Exists(file)) continue;
            try
            {
                if (Deserialize(File.ReadAllText(file)) is { } s) result.Add(s);
            }
            catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
            {
                AppLog.Warn($"Fichier de quarantaine illisible : {file}", ex);
            }
        }
        return result.OrderByDescending(s => s.Date).ToList();
    }

    public static string Serialize(QuarantineSession s) => JsonSerializer.Serialize(s, AdwareRules.JsonOptions);
    public static QuarantineSession? Deserialize(string json) => JsonSerializer.Deserialize<QuarantineSession>(json, AdwareRules.JsonOptions);
}
