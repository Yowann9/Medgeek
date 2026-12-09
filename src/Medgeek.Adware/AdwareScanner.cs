using System.Runtime.InteropServices;
using Medgeek.Cleanup;
using Medgeek.Core;
using Medgeek.Core.Adware;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Logging;
using Medgeek.Diagnostic;
using Microsoft.Win32;

namespace Medgeek.Adware;

/// <summary>
/// Analyse en lecture seule : règles JSON (programmes, dossiers, clés, tâches, services, démarrage,
/// extensions) puis heuristiques (raccourcis détournés, stratégies de navigateur, proxy, hosts,
/// exécutables non signés au démarrage, tâches suspectes). Rien n'est modifié.
/// </summary>
public static class AdwareScanner
{
    public sealed record ScanResult(List<Detection> Detections, int Whitelisted, List<string> Errors);

    public static ScanResult Scan(AdwareRuleSet rules, Whitelist whitelist, IProgress<string>? progress, CancellationToken ct)
    {
        var env = Environment();
        var found = new List<Detection>();
        var errors = new List<string>();

        void Step(string label, Action action)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(label);
            try { action(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{label} : {ex.Message}");
                AppLog.Warn($"Anti-adware — {label}", ex);
            }
        }

        Step("Programmes installés", () => ScanPrograms(rules, found));
        Step("Dossiers et fichiers", () => ScanPaths(rules, env, found));
        Step("Clés de registre", () => ScanKeys(rules, found));
        Step("Tâches planifiées", () => ScanTasks(rules, found));
        Step("Services", () => ScanServices(rules, found));
        Step("Programmes au démarrage", () => ScanStartup(rules, env, found));
        Step("Raccourcis des navigateurs", () => ScanShortcuts(found));
        Step("Stratégies des navigateurs", () => ScanBrowserPolicies(found));
        Step("Extensions des navigateurs", () => ScanExtensions(rules, env, found));
        Step("Proxy et fichier hosts", () => ScanNetwork(found));

        // Doublons (une même clé trouvée par deux règles) puis liste blanche
        var unique = found.GroupBy(d => d.Key).Select(g => g.OrderByDescending(d => d.Severity).First()).ToList();
        var kept = unique.Where(d => !AdwareRules.IsWhitelisted(d, whitelist)).ToList();
        return new ScanResult(
            kept.OrderByDescending(d => d.Severity).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            unique.Count - kept.Count, errors);
    }

    /// <summary>Variables d'environnement utiles aux règles, avec les dossiers « spéciaux ».</summary>
    public static Dictionary<string, string> Environment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in System.Environment.GetEnvironmentVariables())
            env[(string)e.Key] = (string?)e.Value ?? "";
        env["PROGRAMFILES"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        env["PROGRAMFILES(X86)"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86);
        env["PROGRAMDATA"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);
        env["APPDATA"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
        env["LOCALAPPDATA"] = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        env["TEMP"] = Path.GetTempPath().TrimEnd('\\');
        return env;
    }

    private static Detection FromRule(AdwareRule r, DetectionKind kind, string location, string detail = "",
        string? valueName = null, string? extra = null) => new()
    {
        Kind = kind, Name = r.Nom, Location = location, Severity = r.Gravite, Source = $"Règle : {r.Nom}",
        Category = r.Categorie, Detail = detail.Length > 0 ? detail : r.Description ?? "", ValueName = valueName, Extra = extra, RuleId = r.Id,
    };

    // =====================================================================================

    private static void ScanPrograms(AdwareRuleSet rules, List<Detection> found)
    {
        foreach (var p in ProgramInventory.List())
            foreach (var r in rules.Regles)
                if (AdwareRules.MatchesAny(r.Programmes, p.Name) || AdwareRules.MatchesAny(r.Editeurs, p.Publisher))
                {
                    found.Add(FromRule(r, DetectionKind.Programme, p.Name,
                        $"{r.Description} Éditeur : {(p.Publisher.Length > 0 ? p.Publisher : "inconnu")}, version {p.Version}.".Trim(),
                        extra: p.RegistryKey));
                    break;
                }
    }

    private static void ScanPaths(AdwareRuleSet rules, Dictionary<string, string> env, List<Detection> found)
    {
        foreach (var r in rules.Regles)
        {
            foreach (var path in Expand(r.Dossiers, env, directories: true))
                found.Add(FromRule(r, DetectionKind.Dossier, path));
            foreach (var path in Expand(r.Fichiers, env, directories: false))
                found.Add(FromRule(r, DetectionKind.Fichier, path));
        }
    }

    /// <summary>Chemins existants correspondant aux motifs (« * » accepté dans le dernier élément).</summary>
    private static IEnumerable<string> Expand(IEnumerable<string> patterns, Dictionary<string, string> env, bool directories)
    {
        foreach (var pattern in patterns)
        {
            var path = AdwareRules.ExpandPath(pattern, env);
            if (AdwareRules.HasUnresolvedVariable(path) || path.Length < 4) continue;
            var name = Path.GetFileName(path);
            var parent = Path.GetDirectoryName(path);
            if (name.Contains('*'))
            {
                if (parent is null || !Directory.Exists(parent)) continue;
                var items = directories ? Directory.GetDirectories(parent, name) : Directory.GetFiles(parent, name);
                foreach (var i in items) yield return i;
            }
            else if (directories ? Directory.Exists(path) : File.Exists(path)) yield return path;
        }
    }

    private static void ScanKeys(AdwareRuleSet rules, List<Detection> found)
    {
        foreach (var r in rules.Regles)
            foreach (var full in r.Cles)
            {
                var (hive, sub) = RegistryPaths.Split(full);
                if (hive is null || sub.Length == 0) continue;
                using var k = hive.OpenSubKey(sub);
                if (k is not null) found.Add(FromRule(r, DetectionKind.CleRegistre, RegistryPaths.Full(full)));
            }
    }

    private static void ScanTasks(AdwareRuleSet rules, List<Detection> found)
    {
        foreach (var (path, command) in TaskOps.ListNonMicrosoft())
        {
            var rule = rules.Regles.FirstOrDefault(r => AdwareRules.MatchesAny(r.Taches, path) || AdwareRules.MatchesAny(r.Taches, command));
            if (rule is not null)
                found.Add(FromRule(rule, DetectionKind.Tache, path, $"Lance : {command}"));
            else if (DiagnosticRules.IsSuspiciousCommand(command))
                found.Add(new Detection
                {
                    Kind = DetectionKind.Tache, Name = "Tâche planifiée suspecte", Location = path, Severity = Severity.Warning,
                    Source = "Heuristique : script caché ou programme lancé depuis un dossier temporaire",
                    Category = "Tâche planifiée", Detail = $"Lance : {command}",
                });
        }
    }

    private static void ScanServices(AdwareRuleSet rules, List<Detection> found)
    {
        if (!rules.Regles.Any(r => r.Services.Count > 0)) return;
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (root is null) return;
        foreach (var name in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(name);
            if (k?.GetValue("Type") is not int type || (type & 0x30) == 0) continue; // services Win32 uniquement
            var display = k.GetValue("DisplayName") as string ?? "";
            var rule = rules.Regles.FirstOrDefault(r => AdwareRules.MatchesAny(r.Services, name) || AdwareRules.MatchesAny(r.Services, display));
            if (rule is not null)
                found.Add(FromRule(rule, DetectionKind.Service, name, $"{display} — {k.GetValue("ImagePath")}"));
        }
    }

    /// <summary>Clé réelle d'une entrée de démarrage (les libellés viennent de StartupInventory).</summary>
    private static string? RunKeyOf(string label) => label switch
    {
        "HKLM\\Run" => @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        "HKLM\\Run (32 bits)" => @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        "HKCU\\Run" => @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run",
        _ => null,
    };

    private static void ScanStartup(AdwareRuleSet rules, Dictionary<string, string> env, List<Detection> found)
    {
        foreach (var e in StartupInventory.List())
        {
            var runKey = RunKeyOf(e.Location);
            // Entrée du registre : valeur de la clé Run ; dossier Démarrage : le raccourci lui-même
            var location = runKey ?? e.Command;
            var valueName = runKey is null ? null : e.Name;
            var rule = rules.Regles.FirstOrDefault(r => AdwareRules.MatchesAny(r.Demarrage, e.Name) || AdwareRules.MatchesAny(r.Demarrage, e.Command));
            if (rule is not null)
            {
                found.Add(FromRule(rule, DetectionKind.Demarrage, location, $"« {e.Name} » lance : {e.Command}", valueName));
                continue;
            }

            if (runKey is null) continue;
            var exe = System.Environment.ExpandEnvironmentVariables(AdwareRules.ExecutableOf(e.Command));
            if (AdwareRules.IsUserWritableLocation(exe, env) && File.Exists(exe) && !Authenticode.IsSigned(exe))
                found.Add(new Detection
                {
                    Kind = DetectionKind.Demarrage, Name = $"Programme non signé au démarrage : {e.Name}", Location = location,
                    ValueName = valueName, Severity = Severity.Warning,
                    Source = "Heuristique : exécutable sans signature dans un dossier utilisateur",
                    Category = "Démarrage", Detail = $"Lance : {e.Command}",
                });
        }
    }

    // ------------------------------------------------------------------ Raccourcis

    private static IEnumerable<string> ShortcutFolders()
    {
        string F(System.Environment.SpecialFolder f) => System.Environment.GetFolderPath(f);
        yield return F(System.Environment.SpecialFolder.DesktopDirectory);
        yield return F(System.Environment.SpecialFolder.CommonDesktopDirectory);
        yield return F(System.Environment.SpecialFolder.Programs);
        yield return F(System.Environment.SpecialFolder.CommonPrograms);
        yield return Path.Combine(F(System.Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch");
    }

    private static void ScanShortcuts(List<Detection> found)
    {
        var files = new List<string>();
        foreach (var folder in ShortcutFolders().Where(Directory.Exists))
        {
            try { files.AddRange(Directory.EnumerateFiles(folder, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 })); }
            catch (Exception ex) { AppLog.Warn($"Raccourcis de {folder}", ex); }
        }

        foreach (var lnk in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (target, args) = ShortcutOps.Read(lnk);
            var url = AdwareRules.HijackedShortcutUrl(target, args);
            if (url is null) continue;
            found.Add(new Detection
            {
                Kind = DetectionKind.Raccourci, Name = "Raccourci de navigateur détourné", Location = lnk, Severity = Severity.Critical,
                Source = "Heuristique : le navigateur s'ouvre sur une adresse imposée",
                Category = "Pirate de navigateur", Detail = $"Ouvre {Path.GetFileName(target)} sur {url}", Extra = url,
            });
        }
    }

    // ------------------------------------------------------------------ Navigateurs

    private static readonly (string Key, string Browser)[] PolicyRoots =
    [
        (@"SOFTWARE\Policies\Google\Chrome", "Chrome"),
        (@"SOFTWARE\Policies\Microsoft\Edge", "Edge"),
        (@"SOFTWARE\Policies\BraveSoftware\Brave", "Brave"),
    ];

    private static readonly string[] HijackValues =
        ["HomepageLocation", "NewTabPageLocation", "DefaultSearchProviderSearchURL", "DefaultSearchProviderName", "RestoreOnStartup"];

    private static void ScanBrowserPolicies(List<Detection> found)
    {
        foreach (var (hive, hiveName) in new[] { (Registry.LocalMachine, "HKEY_LOCAL_MACHINE"), (Registry.CurrentUser, "HKEY_CURRENT_USER") })
            foreach (var (key, browser) in PolicyRoots)
            {
                using var root = hive.OpenSubKey(key);
                if (root is null) continue;
                var full = $@"{hiveName}\{key}";

                foreach (var v in HijackValues)
                {
                    var data = root.GetValue(v)?.ToString();
                    if (string.IsNullOrWhiteSpace(data)) continue;
                    found.Add(new Detection
                    {
                        Kind = DetectionKind.ValeurRegistre, Name = $"{browser} : réglage imposé ({v})", Location = full, ValueName = v,
                        Severity = Severity.Warning, Source = "Heuristique : stratégie de navigateur",
                        Category = "Pirate de navigateur",
                        Detail = $"Valeur : {data}. Le navigateur affiche « Géré par votre organisation ». Normal seulement sur un PC d'entreprise.",
                    });
                }

                foreach (var sub in new[] { "ExtensionInstallForcelist", "RestoreOnStartupURLs" })
                {
                    using var list = root.OpenSubKey(sub);
                    if (list is null) continue;
                    foreach (var name in list.GetValueNames())
                    {
                        var data = list.GetValue(name)?.ToString() ?? "";
                        Severity sev = Severity.Warning;
                        string detail;
                        if (sub == "ExtensionInstallForcelist")
                        {
                            var (id, url, official) = AdwareRules.ParseForcedExtension(data);
                            sev = official ? Severity.Warning : Severity.Critical;
                            detail = $"Extension {id} installée de force{(official ? " depuis le magasin officiel" : $" depuis {url}")} : l'utilisateur ne peut pas la retirer.";
                        }
                        else detail = $"Page imposée au démarrage : {data}";
                        found.Add(new Detection
                        {
                            Kind = DetectionKind.ValeurRegistre, Name = $"{browser} : {(sub == "ExtensionInstallForcelist" ? "extension imposée" : "page de démarrage imposée")}",
                            Location = $@"{full}\{sub}", ValueName = name, Severity = sev,
                            Source = "Heuristique : stratégie de navigateur", Category = "Pirate de navigateur", Detail = detail,
                        });
                    }
                }
            }
    }

    private static void ScanExtensions(AdwareRuleSet rules, Dictionary<string, string> env, List<Detection> found)
    {
        var ids = rules.Regles.SelectMany(r => r.Extensions.Select(e => (Id: e.Trim().ToLowerInvariant(), Rule: r)))
                       .Where(x => AdwareRules.IsExtensionId(x.Id)).ToList();
        if (ids.Count == 0) return;
        var userData = new[]
        {
            ("Chrome", Path.Combine(env["LOCALAPPDATA"], @"Google\Chrome\User Data")),
            ("Edge", Path.Combine(env["LOCALAPPDATA"], @"Microsoft\Edge\User Data")),
            ("Brave", Path.Combine(env["LOCALAPPDATA"], @"BraveSoftware\Brave-Browser\User Data")),
        };
        foreach (var (browser, dir) in userData.Where(d => Directory.Exists(d.Item2)))
            foreach (var profile in Directory.GetDirectories(dir).Where(p => File.Exists(Path.Combine(p, "Preferences")) || File.Exists(Path.Combine(p, "Secure Preferences"))))
            {
                var exts = new List<AdwareRules.ChromiumExtension>();
                foreach (var file in new[] { "Preferences", "Secure Preferences" })
                {
                    var f = Path.Combine(profile, file);
                    if (!File.Exists(f)) continue;
                    try { exts.AddRange(AdwareRules.ParseChromiumExtensions(File.ReadAllText(f))); }
                    catch (IOException) { /* navigateur ouvert : fichier verrouillé */ }
                }
                foreach (var e in exts)
                {
                    var match = ids.FirstOrDefault(x => x.Id == e.Id);
                    if (match.Rule is null) continue;
                    found.Add(FromRule(match.Rule, DetectionKind.Extension, $@"{browser} — profil {Path.GetFileName(profile)} — {e.Id}",
                        $"Extension « {e.Name ?? e.Id} ». À retirer depuis la page des extensions du navigateur."));
                }
            }
    }

    private static void ScanNetwork(List<Detection> found)
    {
        const string inet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        using (var k = Registry.CurrentUser.OpenSubKey(inet))
        {
            if (k?.GetValue("ProxyEnable") is int pe && pe == 1)
                found.Add(new Detection
                {
                    Kind = DetectionKind.ValeurRegistre, Name = "Proxy activé", Location = $@"HKEY_CURRENT_USER\{inet}", ValueName = "ProxyEnable",
                    Severity = Severity.Warning, Source = "Heuristique : trafic Internet redirigé",
                    Category = "Réseau", Detail = $"Serveur : {k.GetValue("ProxyServer")}. Normal seulement en entreprise ; sinon, typique d'un adware.",
                });
            if (k?.GetValue("AutoConfigURL") is string pac && pac.Length > 0)
                found.Add(new Detection
                {
                    Kind = DetectionKind.ValeurRegistre, Name = "Script de configuration du proxy", Location = $@"HKEY_CURRENT_USER\{inet}", ValueName = "AutoConfigURL",
                    Severity = Severity.Warning, Source = "Heuristique : trafic Internet redirigé",
                    Category = "Réseau", Detail = $"Adresse : {pac}",
                });
        }

        var hosts = Path.Combine(System.Environment.SystemDirectory, @"drivers\etc\hosts");
        if (!File.Exists(hosts)) return;
        var entries = AdwareRules.CustomHostsEntries(File.ReadAllText(hosts));
        if (entries.Count == 0) return;
        var sensitive = entries.Where(AdwareRules.IsSensitiveHostsEntry).ToList();
        found.Add(new Detection
        {
            Kind = DetectionKind.Hosts, Name = sensitive.Count > 0 ? "Fichier hosts : sites sensibles redirigés" : "Fichier hosts modifié",
            Location = hosts, Severity = sensitive.Count > 0 ? Severity.Warning : Severity.Info,
            Source = "Heuristique : fichier hosts", Category = "Réseau",
            Detail = $"{entries.Count} entrée(s) personnalisée(s) : {string.Join(" | ", (sensitive.Count > 0 ? sensitive : entries).Take(5))}. À vérifier à la main (bloqueur de pub, logiciel piraté…).",
        });
    }
}

/// <summary>Chemins de registre complets (HKEY_… ou HKLM/HKCU).</summary>
internal static class RegistryPaths
{
    public static (RegistryKey? Hive, string SubKey) Split(string full)
    {
        var cut = full.IndexOf('\\');
        if (cut < 0) return (null, "");
        var hive = full[..cut].ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            "HKCR" or "HKEY_CLASSES_ROOT" => Registry.ClassesRoot,
            "HKU" or "HKEY_USERS" => Registry.Users,
            _ => null,
        };
        return (hive, full[(cut + 1)..].Trim('\\'));
    }

    /// <summary>Forme longue (HKEY_…) acceptée par reg.exe et lisible.</summary>
    public static string Full(string path)
    {
        var cut = path.IndexOf('\\');
        if (cut < 0) return path;
        var head = path[..cut].ToUpperInvariant() switch
        {
            "HKLM" => "HKEY_LOCAL_MACHINE",
            "HKCU" => "HKEY_CURRENT_USER",
            "HKCR" => "HKEY_CLASSES_ROOT",
            "HKU" => "HKEY_USERS",
            var h => h,
        };
        return head + path[cut..];
    }
}

/// <summary>Lecture et réparation des raccourcis .lnk (objet COM WScript.Shell de Windows).</summary>
internal static class ShortcutOps
{
    private static dynamic Shell() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell indisponible"))!;

    public static (string Target, string Arguments) Read(string lnk)
    {
        try
        {
            dynamic shell = Shell();
            dynamic sc = shell.CreateShortcut(lnk);
            return ((string)sc.TargetPath ?? "", (string)sc.Arguments ?? "");
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return ("", "");
        }
    }

    /// <summary>Retire l'adresse imposée des arguments du raccourci.</summary>
    public static void RemoveUrl(string lnk, string url)
    {
        dynamic shell = Shell();
        dynamic sc = shell.CreateShortcut(lnk);
        string args = sc.Arguments ?? "";
        sc.Arguments = args.Replace(url, "", StringComparison.OrdinalIgnoreCase).Replace("\"\"", "").Trim();
        sc.Save();
    }
}
