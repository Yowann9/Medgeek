using Medgeek.Adware;
using Medgeek.Core.Adware;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Medgeek.Core.Utilities;
using Microsoft.Win32;

namespace Medgeek.Utilities;

/// <summary>Raccourci dont la cible n'existe plus.</summary>
public sealed record BrokenShortcut(string Path, string Target, bool DriveMissing);

/// <summary>Raccourcis cassés, menu contextuel, extensions de navigateur et sauvegarde des pilotes.</summary>
public static class ShellTools
{
    // ------------------------------------------------------------------ Raccourcis cassés

    public static List<BrokenShortcut> FindBrokenShortcuts(CancellationToken ct)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] places =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch"),
            Path.Combine(appData, @"Microsoft\Windows\SendTo"),
        ];
        var fixedDrives = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.Name.ToUpperInvariant()).ToHashSet();
        var result = new List<BrokenShortcut>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var place in places.Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var lnk in Directory.EnumerateFiles(place, "*.lnk", options))
            {
                ct.ThrowIfCancellationRequested();
                var (target, _) = ShortcutOps.Read(lnk);
                // Raccourcis vers un emplacement spécial (Panneau de configuration, appli du Store…) : cible vide, ignorés
                if (target.Length < 3 || target.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathRooted(target)) continue;
                var expanded = Environment.ExpandEnvironmentVariables(target);
                if (File.Exists(expanded) || Directory.Exists(expanded)) continue;
                // %windir%\Sysnative et Program Files 32/64 bits : Windows redirige, on vérifie l'autre forme
                var alt = expanded.Replace(@"\Program Files (x86)\", @"\Program Files\", StringComparison.OrdinalIgnoreCase);
                if (alt != expanded && (File.Exists(alt) || Directory.Exists(alt))) continue;
                var root = Path.GetPathRoot(expanded)?.ToUpperInvariant() ?? "";
                result.Add(new BrokenShortcut(lnk, target, !fixedDrives.Contains(root)));
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ Menu contextuel

    private const string BlockedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    public static List<ContextMenuEntry> ListContextMenu()
    {
        var blocked = BlockedClsids();
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var result = new List<ContextMenuEntry>();
        foreach (var (key, scope) in ContextMenuRules.Locations)
        {
            // Verbes (« shell »)
            using (var shell = Registry.ClassesRoot.OpenSubKey($@"{key}\shell"))
            {
                foreach (var verb in shell?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    if (ContextMenuRules.IsSystemVerb(verb)) continue;
                    try
                    {
                        using var k = shell!.OpenSubKey(verb);
                        if (k is null) continue;
                        using var cmd = k.OpenSubKey("command");
                        var command = cmd?.GetValue(null) as string ?? (k.GetValue("ExplorerCommandHandler") as string ?? "");
                        var exe = AdwareRules.ExecutableOf(Environment.ExpandEnvironmentVariables(command));
                        var fromWindows = exe.StartsWith(windir, StringComparison.OrdinalIgnoreCase);
                        result.Add(new ContextMenuEntry
                        {
                            Scope = scope, Name = ContextMenuRules.DisplayName(verb, k.GetValue("MUIVerb") as string, k.GetValue(null) as string),
                            KeyPath = $@"HKEY_CLASSES_ROOT\{key}\shell\{verb}", Target = command,
                            Enabled = k.GetValue("LegacyDisable") is null && k.GetValue("ProgrammaticAccessOnly") is null,
                            FromMicrosoft = fromWindows,
                        });
                    }
                    catch (Exception ex) { AppLog.Warn($"Menu contextuel {key}\\shell\\{verb}", ex); }
                }
            }

            // Gestionnaires (« shellex\ContextMenuHandlers »)
            using var handlers = Registry.ClassesRoot.OpenSubKey($@"{key}\shellex\ContextMenuHandlers");
            foreach (var name in handlers?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                try
                {
                    using var k = handlers!.OpenSubKey(name);
                    var clsid = ContextMenuRules.Clsid(name, k?.GetValue(null) as string);
                    if (clsid is null) continue;
                    using var cls = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}");
                    using var server = cls?.OpenSubKey("InprocServer32");
                    var dll = Environment.ExpandEnvironmentVariables(server?.GetValue(null) as string ?? "");
                    var fromWindows = dll.Length == 0 || dll.StartsWith(windir, StringComparison.OrdinalIgnoreCase)
                                      || !dll.Contains('\\'); // DLL système sans chemin (ex. « shell32.dll »)
                    var display = cls?.GetValue(null) as string;
                    result.Add(new ContextMenuEntry
                    {
                        Scope = scope, Name = string.IsNullOrWhiteSpace(display) ? name : $"{display} ({name})",
                        KeyPath = $@"HKEY_CLASSES_ROOT\{key}\shellex\ContextMenuHandlers\{name}", Target = dll.Length > 0 ? dll : clsid,
                        IsHandler = true, Enabled = !blocked.Contains(clsid), FromMicrosoft = fromWindows,
                    });
                }
                catch (Exception ex) { AppLog.Warn($"Menu contextuel {key}\\shellex\\{name}", ex); }
            }
        }
        // Un même gestionnaire peut être déclaré pour plusieurs emplacements : une ligne par entrée suffit
        return result.DistinctBy(e => e.KeyPath, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(e => e.FromMicrosoft).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static HashSet<string> BlockedClsids()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var k = hive.OpenSubKey(BlockedKey);
            foreach (var v in k?.GetValueNames() ?? Array.Empty<string>()) set.Add(v.ToUpperInvariant());
        }
        return set;
    }

    /// <summary>
    /// Active ou désactive une entrée, de façon réversible : valeur « LegacyDisable » pour un verbe,
    /// liste « Blocked » de Windows pour un gestionnaire. Prend effet au prochain clic droit
    /// (après redémarrage de l'Explorateur pour les gestionnaires).
    /// </summary>
    public static void SetContextMenuEnabled(ContextMenuEntry e, bool enabled)
    {
        if (e.IsHandler)
        {
            var clsid = ContextMenuRules.Clsid(e.Target, null) ?? ContextMenuRules.Clsid(e.KeyPath, null) ?? ClsidOf(e.KeyPath);
            if (clsid is null) throw new InvalidOperationException("CLSID introuvable.");
            using var k = Registry.LocalMachine.CreateSubKey(BlockedKey, writable: true);
            if (enabled)
            {
                k.DeleteValue(clsid, throwOnMissingValue: false);
                using var cu = Registry.CurrentUser.OpenSubKey(BlockedKey, writable: true);
                cu?.DeleteValue(clsid, throwOnMissingValue: false);
            }
            else k.SetValue(clsid, "Désactivé par Medgeek", RegistryValueKind.String);
        }
        else
        {
            var sub = e.KeyPath["HKEY_CLASSES_ROOT\\".Length..];
            using var k = Registry.ClassesRoot.OpenSubKey(sub, writable: true) ?? throw new InvalidOperationException("Entrée introuvable.");
            if (enabled) k.DeleteValue("LegacyDisable", throwOnMissingValue: false);
            else k.SetValue("LegacyDisable", "", RegistryValueKind.String);
        }
        AppLog.Info($"Menu contextuel : « {e.Name} » {(enabled ? "activé" : "désactivé")} ({e.KeyPath})");
    }

    private static string? ClsidOf(string handlerKeyPath)
    {
        var sub = handlerKeyPath["HKEY_CLASSES_ROOT\\".Length..];
        using var k = Registry.ClassesRoot.OpenSubKey(sub);
        return ContextMenuRules.Clsid(Path.GetFileName(sub), k?.GetValue(null) as string);
    }

    // ------------------------------------------------------------------ Extensions de navigateur

    public static List<BrowserExtension> ListBrowserExtensions()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var result = new List<BrowserExtension>();
        (string Browser, string Dir)[] chromium =
        [
            ("Chrome", Path.Combine(local, @"Google\Chrome\User Data")),
            ("Edge", Path.Combine(local, @"Microsoft\Edge\User Data")),
            ("Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data")),
            ("Vivaldi", Path.Combine(local, @"Vivaldi\User Data")),
            ("Opera", Path.Combine(roaming, @"Opera Software")),
        ];
        foreach (var (browser, dir) in chromium.Where(c => Directory.Exists(c.Dir)))
        {
            IEnumerable<string> profiles;
            try { profiles = Directory.GetDirectories(dir).Where(p => File.Exists(Path.Combine(p, "Preferences")) || File.Exists(Path.Combine(p, "Secure Preferences"))); }
            catch (Exception) { continue; }
            foreach (var profile in profiles)
            {
                var exts = new Dictionary<string, AdwareRules.ChromiumExtension>();
                foreach (var file in new[] { "Secure Preferences", "Preferences" })
                {
                    var f = Path.Combine(profile, file);
                    if (!File.Exists(f)) continue;
                    try
                    {
                        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(s);
                        foreach (var e in AdwareRules.ParseChromiumExtensions(reader.ReadToEnd())) exts.TryAdd(e.Id, e);
                    }
                    catch (IOException) { /* verrouillé */ }
                }
                foreach (var e in exts.Values)
                {
                    var folder = Path.Combine(profile, "Extensions", e.Id);
                    var name = e.Name ?? ManifestName(folder) ?? e.Id;
                    if (name.StartsWith("__MSG_", StringComparison.Ordinal)) name = ManifestName(folder) ?? e.Id;
                    result.Add(new BrowserExtension(browser, Path.GetFileName(profile), e.Id, name, e.Enabled, e.FromWebstore, Origin(e.Location), folder));
                }
            }
        }

        // Firefox
        var ff = Path.Combine(roaming, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(ff))
            foreach (var profile in Directory.GetDirectories(ff))
            {
                var f = Path.Combine(profile, "extensions.json");
                if (!File.Exists(f)) continue;
                try
                {
                    foreach (var (id, name, active, location) in FirefoxExtensions.Parse(File.ReadAllText(f)))
                        result.Add(new BrowserExtension("Firefox", Path.GetFileName(profile), id, name, active, location == "app-profile",
                            location == "app-profile" ? "Installée par l'utilisateur" : $"Ajoutée par un programme ({location})", Path.Combine(profile, "extensions")));
                }
                catch (IOException) { /* verrouillé */ }
            }
        return result.OrderBy(e => e.FromStore).ThenBy(e => e.Browser).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Origin(int location) => location switch
    {
        1 => "Installée par l'utilisateur",
        4 => "Décompressée (mode développeur)",
        2 or 3 or 6 => "Installée par un programme",
        7 or 8 or 9 => "Imposée par une stratégie",
        _ => $"Origine {location}",
    };

    private static string? ManifestName(string extensionFolder)
    {
        try
        {
            if (!Directory.Exists(extensionFolder)) return null;
            var version = Directory.GetDirectories(extensionFolder).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            var manifest = version is null ? null : Path.Combine(version, "manifest.json");
            if (manifest is null || !File.Exists(manifest)) return null;
            return ChromiumManifest.Name(File.ReadAllText(manifest), locale =>
            {
                var m = Path.Combine(version!, "_locales", locale, "messages.json");
                return File.Exists(m) ? File.ReadAllText(m) : null;
            });
        }
        catch (Exception) { return null; }
    }

    /// <summary>Ouvre la page des extensions du navigateur (où le technicien les retire).</summary>
    public static void OpenExtensionsPage(string browser)
    {
        var (exe, url) = browser switch
        {
            "Chrome" => ("chrome.exe", "chrome://extensions"),
            "Edge" => ("msedge.exe", "edge://extensions"),
            "Brave" => ("brave.exe", "brave://extensions"),
            "Vivaldi" => ("vivaldi.exe", "vivaldi://extensions"),
            "Opera" => ("opera.exe", "opera://extensions"),
            _ => ("firefox.exe", "about:addons"),
        };
        using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}")
                      ?? Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
        var path = k?.GetValue(null) as string ?? exe;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, url) { UseShellExecute = true });
    }

    // ------------------------------------------------------------------ Pilotes

    /// <summary>Exporte tous les pilotes tiers (oem*.inf) avec pnputil. Renvoie le nombre de pilotes exportés.</summary>
    public static async Task<int> BackupDriversAsync(string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var r = await ProcessRunner.RunAsync(pnputil, $"/export-driver * \"{folder}\"", ct, TimeSpan.FromMinutes(20));
        var count = Directory.Exists(folder) ? Directory.GetDirectories(folder).Length : 0;
        AppLog.Info($"Sauvegarde des pilotes dans {folder} : code {r.ExitCode}, {count} pilote(s).");
        if (r.ExitCode != 0 && count == 0)
            throw new InvalidOperationException($"pnputil a échoué (code {r.ExitCode}) : {r.Output.Trim().Split('\n').LastOrDefault()}");
        await File.WriteAllTextAsync(Path.Combine(folder, "LISEZMOI.txt"),
            $"Pilotes exportés par Medgeek le {DateTime.Now:dd/MM/yyyy HH:mm} sur {Environment.MachineName}.\r\n" +
            "Pour les réinstaller : Medgeek > Utilitaires > Pilotes > Restaurer, ou en administrateur :\r\n" +
            $"pnputil /add-driver \"{folder}\\*.inf\" /subdirs /install\r\n", ct);
        return count;
    }

    /// <summary>Réinstalle les pilotes d'un dossier de sauvegarde.</summary>
    public static async Task<string> RestoreDriversAsync(string folder, CancellationToken ct)
    {
        var pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var r = await ProcessRunner.RunAsync(pnputil, $"/add-driver \"{Path.Combine(folder, "*.inf")}\" /subdirs /install", ct, TimeSpan.FromMinutes(30));
        AppLog.Info($"Restauration des pilotes depuis {folder} : code {r.ExitCode}\n{r.Output}");
        var lines = r.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return lines.Count > 0 ? string.Join(" ", lines.TakeLast(3)) : $"Terminé (code {r.ExitCode}).";
    }
}
