using Medgeek.Adware;
using Medgeek.Core;
using Medgeek.Core.Adware;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Medgeek.Core.Uninstall;
using Microsoft.Win32;

namespace Medgeek.Uninstaller;

/// <summary>Un élément resté après la désinstallation, proposé à la quarantaine.</summary>
public sealed record Leftover(Detection Detection, LeftoverConfidence Confidence, string Program, long SizeBytes = 0);

/// <summary>
/// Recherche des restes d'un programme désinstallé : dossiers (Program Files, ProgramData, AppData,
/// menu Démarrer), clés de registre (Software), tâches planifiées, services et raccourcis morts.
/// Ne modifie rien : le résultat passe ensuite par la quarantaine restaurable.
/// </summary>
public static class LeftoverScanner
{
    /// <summary>Clés de registre jamais proposées, même si leur nom correspond.</summary>
    private static readonly HashSet<string> SharedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications", "Windows", "Intel", "Google",
        "Mozilla", "Apple Inc.", "Apple Computer, Inc.", "Adobe", "Oracle", "JavaSoft", "NVIDIA Corporation", "AMD", "ATI Technologies",
        "Realtek", "Khronos", "ODBC", "Partner", "DefaultUserEnvironment", "Medgeek", "Valve", "Python", "Setup", "SyncIntegrationClients",
    };

    /// <summary>Clés système dans lesquelles on ne cherche jamais.</summary>
    private static readonly HashSet<string> NoDescend = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications",
    };

    /// <param name="target">Programme tel qu'il était avant la désinstallation.</param>
    /// <param name="stillInstalled">Programmes toujours présents : leurs dossiers et clés sont exclus.</param>
    public static List<Leftover> Scan(UninstallTarget target, IReadOnlyList<UninstallTarget> stillInstalled, CancellationToken ct)
    {
        var found = new Dictionary<string, Leftover>(StringComparer.OrdinalIgnoreCase);
        void Add(Leftover l)
        {
            if (!found.TryGetValue(l.Detection.Key, out var existing) || existing.Confidence < l.Confidence)
                found[l.Detection.Key] = l;
        }

        var others = stillInstalled.Where(o => !ReferenceEquals(o, target) && o.Name != target.Name).ToList();

        if (target.IsStore) ScanStore(target, Add);
        else
        {
            Safe("dossiers", () => ScanFolders(target, others, Add, ct));
            Safe("registre", () => ScanRegistry(target, others, Add, ct));
            Safe("tâches planifiées", () => ScanTasks(target, Add));
            Safe("services", () => ScanServices(target, Add));
            Safe("raccourcis", () => ScanShortcuts(target, Add));
        }

        // Dossiers imbriqués : on ne garde que le plus haut (déplacer le parent emporte l'enfant)
        var folders = found.Values.Where(l => l.Detection.Kind == DetectionKind.Dossier).Select(l => l.Detection.Location.TrimEnd('\\')).ToList();
        return found.Values
            .Where(l => l.Detection.Kind != DetectionKind.Dossier
                        || !folders.Any(f => l.Detection.Location.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(l => l.Confidence).ThenBy(l => l.Detection.Kind).ThenBy(l => l.Detection.Location)
            .ToList();
    }

    private static void Safe(string step, Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLog.Warn($"Recherche des restes ({step})", ex); }
    }

    private static Detection Make(UninstallTarget t, DetectionKind kind, string location, string detail, string? valueName = null) => new()
    {
        Kind = kind, Name = t.Name, Location = location, Severity = Severity.Info, Source = "Restes après désinstallation",
        Category = kind switch
        {
            DetectionKind.Dossier => "Dossier",
            DetectionKind.Fichier => "Fichier",
            DetectionKind.CleRegistre => "Registre",
            DetectionKind.Tache => "Tâche planifiée",
            DetectionKind.Service => "Service",
            _ => "",
        },
        Detail = detail, ValueName = valueName,
    };

    // ------------------------------------------------------------------ Dossiers

    private static IEnumerable<string> FolderRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(profile, "AppData", "LocalLow"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        ];
        return roots.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static void ScanFolders(UninstallTarget t, List<UninstallTarget> others, Action<Leftover> add, CancellationToken ct)
    {
        // 1. Le dossier d'installation déclaré, s'il est encore là
        var install = t.InstallLocation.TrimEnd('\\');
        if (install.Length > 0 && Directory.Exists(install) && UninstallRules.IsInside(install + "\\x", install) && !UsedByOthers(install, others))
            add(new Leftover(Make(t, DetectionKind.Dossier, install, "Dossier d'installation du programme"), LeftoverConfidence.Sur, t.Name, Size(install)));

        // 2. Dossiers au nom du programme (ou Éditeur\Programme) dans les emplacements habituels
        foreach (var root in FolderRoots())
        {
            ct.ThrowIfCancellationRequested();
            foreach (var dir in SafeDirs(root))
            {
                var name = Path.GetFileName(dir);
                var match = UninstallRules.MatchName(name, t.Name, t.Publisher);
                if (match is not null)
                {
                    if (!Excluded(dir, name, others))
                        add(new Leftover(Make(t, DetectionKind.Dossier, dir, $"Dossier « {name} »"), match.Value, t.Name, Size(dir)));
                    continue;
                }
                if (!UninstallRules.MatchesPublisher(name, t.Publisher)) continue;

                // Dossier de l'éditeur : on regarde dedans
                var subs = SafeDirs(dir).ToList();
                foreach (var sub in subs)
                {
                    var subName = Path.GetFileName(sub);
                    var m = UninstallRules.MatchName(subName, t.Name, t.Publisher);
                    if (m is null || Excluded(sub, subName, others)) continue;
                    // Seul occupant du dossier de l'éditeur (et pas de fichiers) : on propose l'éditeur entier
                    var alone = subs.Count == 1 && !SafeFiles(dir).Any() && !Excluded(dir, name, others) && !PublisherShared(name, t, others);
                    var location = alone ? dir : sub;
                    add(new Leftover(Make(t, DetectionKind.Dossier, location, alone ? $"Dossier de l'éditeur, qui ne contient que « {subName} »" : $"Dossier « {name}\\{subName} »"),
                        m.Value, t.Name, Size(location)));
                }
            }
        }
    }

    /// <summary>Appartient (aussi) à un programme toujours installé, ou emplacement protégé.</summary>
    private static bool Excluded(string dir, string name, List<UninstallTarget> others)
    {
        if (MaintenanceRules.IsProtectedPath(dir) || UninstallRules.IsSharedFolderName(name)) return true;
        if (UsedByOthers(dir, others)) return true;
        return others.Any(o => UninstallRules.MatchName(name, o.Name, o.Publisher) == LeftoverConfidence.Probable);
    }

    private static bool UsedByOthers(string dir, List<UninstallTarget> others)
    {
        var d = dir.TrimEnd('\\');
        return others.Any(o =>
        {
            var loc = o.InstallLocation.TrimEnd('\\');
            return loc.Length > 3 && (loc.Equals(d, StringComparison.OrdinalIgnoreCase)
                                       || loc.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase)
                                       || d.StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase));
        });
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception) { return []; }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return Directory.GetFiles(dir); }
        catch (Exception) { return []; }
    }

    private static long Size(string dir)
    {
        long total = 0;
        var budget = 50_000;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                total += f.Length;
                if (--budget == 0) break;
            }
        }
        catch (Exception) { /* taille inconnue */ }
        return total;
    }

    // ------------------------------------------------------------------ Registre

    private static void ScanRegistry(UninstallTarget t, List<UninstallTarget> others, Action<Leftover> add, CancellationToken ct)
    {
        // Clé de désinstallation orpheline
        if (t.RegistryKey.Length > 0)
        {
            var (hive, sub) = RegistryPaths.Split(t.RegistryKey);
            using var k = hive?.OpenSubKey(sub);
            if (k is not null)
                add(new Leftover(Make(t, DetectionKind.CleRegistre, t.RegistryKey, "Entrée restée dans « Applications installées »"), LeftoverConfidence.Sur, t.Name));
        }

        (RegistryKey Hive, string Label, string Path)[] roots =
        [
            (Registry.CurrentUser, "HKEY_CURRENT_USER", "Software"),
            (Registry.LocalMachine, "HKEY_LOCAL_MACHINE", "SOFTWARE"),
            (Registry.LocalMachine, "HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node"),
        ];
        foreach (var (hive, label, path) in roots)
        {
            ct.ThrowIfCancellationRequested();
            using var root = hive.OpenSubKey(path);
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                var full = $@"{label}\{path}\{name}";
                var match = SharedKeys.Contains(name) ? null : UninstallRules.MatchName(name, t.Name, t.Publisher);
                if (match is not null)
                {
                    if (!KeyUsedByOthers(name, others))
                        add(new Leftover(Make(t, DetectionKind.CleRegistre, full, $"Réglages du programme ({path}\\{name})"), match.Value, t.Name));
                    continue;
                }
                if (!UninstallRules.MatchesPublisher(name, t.Publisher) || NoDescend.Contains(name)) continue;
                try
                {
                    using var pub = root.OpenSubKey(name);
                    if (pub is null) continue;
                    var subs = pub.GetSubKeyNames();
                    foreach (var subName in subs)
                    {
                        var m = SharedKeys.Contains(subName) ? null : UninstallRules.MatchName(subName, t.Name, t.Publisher);
                        if (m is null || KeyUsedByOthers(subName, others)) continue;
                        var alone = subs.Length == 1 && pub.ValueCount == 0 && !SharedKeys.Contains(name)
                                    && !UninstallRules.IsSharedFolderName(name) && !KeyUsedByOthers(name, others) && !PublisherShared(name, t, others);
                        add(new Leftover(Make(t, DetectionKind.CleRegistre, alone ? full : $@"{full}\{subName}",
                            alone ? $"Clé de l'éditeur, qui ne contient que « {subName} »" : $"Réglages du programme ({name}\\{subName})"), m.Value, t.Name));
                    }
                }
                catch (Exception ex) { AppLog.Warn($"Lecture de {full}", ex); }
            }
        }
    }

    private static bool KeyUsedByOthers(string name, List<UninstallTarget> others) =>
        others.Any(o => UninstallRules.MatchName(name, o.Name, o.Publisher) == LeftoverConfidence.Probable);

    /// <summary>Un autre programme installé a le même éditeur : son dossier ou sa clé reste en place.</summary>
    private static bool PublisherShared(string name, UninstallTarget t, List<UninstallTarget> others) =>
        others.Any(o => UninstallRules.MatchesPublisher(name, o.Publisher));

    // ------------------------------------------------------------------ Tâches, services, raccourcis

    private static void ScanTasks(UninstallTarget t, Action<Leftover> add)
    {
        foreach (var (path, command) in TaskOps.ListNonMicrosoft())
        {
            var exe = AdwareRules.ExecutableOf(command);
            var taskName = path[(path.LastIndexOf('\\') + 1)..];
            if (UninstallRules.IsInside(exe, t.InstallLocation))
                add(new Leftover(Make(t, DetectionKind.Tache, path, $"Lance {exe}"), LeftoverConfidence.Sur, t.Name));
            else if (UninstallRules.MatchName(taskName, t.Name, t.Publisher) is { } m)
                add(new Leftover(Make(t, DetectionKind.Tache, path, $"Lance {command}"), m, t.Name));
        }
    }

    private static void ScanServices(UninstallTarget t, Action<Leftover> add)
    {
        if (t.InstallLocation.Length == 0) return;
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null) return;
        foreach (var name in services.GetSubKeyNames())
        {
            try
            {
                using var k = services.OpenSubKey(name);
                if (k?.GetValue("ImagePath") is not string image) continue;
                if ((k.GetValue("Start") as int?) == 4) continue; // déjà désactivé
                var exe = AdwareRules.ExecutableOf(Environment.ExpandEnvironmentVariables(image));
                if (UninstallRules.IsInside(exe, t.InstallLocation))
                    add(new Leftover(Make(t, DetectionKind.Service, name, $"Service lancé depuis {exe} (sera désactivé)"), LeftoverConfidence.Sur, t.Name));
            }
            catch (Exception) { /* service protégé */ }
        }
    }

    private static void ScanShortcuts(UninstallTarget t, Action<Leftover> add)
    {
        string[] places =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
        ];
        foreach (var place in places.Where(p => p.Length > 0 && Directory.Exists(p)))
        {
            foreach (var lnk in SafeFiles(place).Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
            {
                var (target, _) = ShortcutOps.Read(lnk);
                if (target.Length == 0 || File.Exists(target) || Directory.Exists(target)) continue; // raccourci valide
                if (UninstallRules.IsInside(target, t.InstallLocation)
                    || UninstallRules.MatchName(Path.GetFileNameWithoutExtension(lnk), t.Name, t.Publisher) is not null)
                    add(new Leftover(Make(t, DetectionKind.Fichier, lnk, $"Raccourci vers {target}, qui n'existe plus"), LeftoverConfidence.Sur, t.Name));
            }
        }
    }

    private static void ScanStore(UninstallTarget t, Action<Leftover> add)
    {
        // Données locales d'une appli du Store (normalement retirées par Windows)
        var family = t.PackageFullName.Split('_') is { Length: >= 5 } parts ? $"{parts[0]}_{parts[^1]}" : "";
        if (family.Length == 0) return;
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family);
        if (Directory.Exists(data))
            add(new Leftover(Make(t, DetectionKind.Dossier, data, "Données locales de l'application"), LeftoverConfidence.Sur, t.Name, Size(data)));
    }
}
