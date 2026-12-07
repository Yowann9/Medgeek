using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Microsoft.Win32;

namespace Medgeek.Cleanup;

/// <summary>Une catégorie de fichiers inutiles.</summary>
public sealed class CleanupCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Faible;
    /// <summary>Cochée par défaut ?</summary>
    public bool DefaultSelected { get; init; } = true;
    /// <summary>Avertissement affiché (ex. « fermer les navigateurs »).</summary>
    public string? Warning { get; init; }
    /// <summary>Taille récupérable (null tant que non analysée).</summary>
    public SweepResult? Analysis { get; set; }
    public required Func<SweepResult> Analyze { get; init; }
    public required Func<CancellationToken, SweepResult> Clean { get; init; }
}

/// <summary>Catalogue des catégories de nettoyage et exécution.</summary>
public sealed class CleanupService
{
    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);
    private static readonly TimeSpan OneWeek = TimeSpan.FromDays(7);

    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>Construit la liste des catégories applicables à ce PC.</summary>
    public List<CleanupCategory> BuildCategories()
    {
        var list = new List<CleanupCategory>
        {
            Folders("wintemp", "Fichiers temporaires de Windows", "Dossier Windows\\Temp (fichiers de plus de 24 h).",
                () => [Path.Combine(Win, "Temp")], OneDay),
            Folders("usertemp", "Fichiers temporaires des utilisateurs", "Dossier Temp de chaque compte (fichiers de plus de 24 h).",
                () => FileSweeper.UserProfiles().Select(p => Path.Combine(p, @"AppData\Local\Temp")), OneDay),
        };

        // Un élément par navigateur installé (cache uniquement : ni mots de passe, ni historique, ni cookies)
        foreach (var browser in BrowserCaches.Detect())
            list.Add(Folders($"browser.{browser.Name}", $"Cache de {browser.Name}",
                "Fichiers de cache Internet. Les mots de passe, l'historique et les sessions sont conservés.",
                () => browser.CacheFolders, null, warning: $"Fermer {browser.Name} avant le nettoyage (les fichiers ouverts sont ignorés)."));

        list.Add(new CleanupCategory
        {
            Id = "wucache",
            Name = "Cache de Windows Update",
            Description = "Mises à jour déjà installées et téléchargées (SoftwareDistribution\\Download).",
            Analyze = () => FileSweeper.Measure(FileSweeper.Enumerate(Path.Combine(Win, @"SoftwareDistribution\Download"))),
            Clean = ct => WithServicesStopped(["wuauserv", "bits"],
                () => SweepAndPrune(Path.Combine(Win, @"SoftwareDistribution\Download"), null, ct)),
        });

        list.Add(Folders("thumbs", "Miniatures", "Cache des aperçus d'images de l'Explorateur (recréé automatiquement).",
            () => FileSweeper.UserProfiles().Select(p => Path.Combine(p, @"AppData\Local\Microsoft\Windows\Explorer")), null,
            pattern: "thumbcache_*.db", recursive: false));

        list.Add(Folders("dumps", "Fichiers de vidage mémoire (écrans bleus)", "Minidumps, MEMORY.DMP et rapports de plantage.",
            () => new[] { Path.Combine(Win, "Minidump"), Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive"),
                          Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue") }
                  .Concat(FileSweeper.UserProfiles().Select(p => Path.Combine(p, @"AppData\Local\CrashDumps"))),
            null, defaultSelected: false, warning: "Faire le diagnostic AVANT : ces fichiers servent à analyser les écrans bleus.",
            extraFiles: () => [Path.Combine(Win, "MEMORY.DMP")]));

        list.Add(Folders("logs", "Journaux de Windows", "Fichiers journaux de plus de 7 jours (Windows\\Logs).",
            () => [Path.Combine(Win, "Logs")], OneWeek));

        list.Add(new CleanupCategory
        {
            Id = "recycle",
            Name = "Corbeille",
            Description = "Fichiers supprimés par l'utilisateur, sur tous les disques.",
            Risk = RiskLevel.Moyen,
            DefaultSelected = false,
            Warning = "Vérifier avec le client : ces fichiers ne pourront plus être récupérés.",
            Analyze = RecycleBin.Measure,
            Clean = _ => RecycleBin.Empty(),
        });

        var old = Path.Combine(Path.GetPathRoot(Win) ?? @"C:\", "Windows.old");
        if (Directory.Exists(old))
            list.Add(new CleanupCategory
            {
                Id = "windowsold",
                Name = "Ancienne installation de Windows (Windows.old)",
                Description = "Copie de la version précédente de Windows, gardée après une mise à niveau.",
                Risk = RiskLevel.Eleve,
                DefaultSelected = false,
                Warning = "Irréversible : il ne sera plus possible de revenir à la version précédente de Windows. " +
                          "Vérifier aussi qu'aucun fichier personnel n'y est resté.",
                Analyze = () => FileSweeper.Measure(FileSweeper.Enumerate(old)),
                Clean = _ => WindowsOld.Remove(old),
            });

        return list;
    }

    /// <summary>Analyse toutes les catégories (lecture seule).</summary>
    public async Task AnalyzeAsync(IEnumerable<CleanupCategory> categories, IProgress<string>? progress, CancellationToken ct)
    {
        foreach (var c in categories)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(c.Name);
            c.Analysis = await Task.Run(() =>
            {
                try { return c.Analyze(); }
                catch (Exception ex) { AppLog.Warn($"Analyse « {c.Name} »", ex); return new SweepResult(0, 0, 0); }
            }, ct);
        }
    }

    /// <summary>Nettoie une catégorie et renvoie ce qui a été libéré.</summary>
    public async Task<SweepResult> CleanAsync(CleanupCategory category, CancellationToken ct)
    {
        var result = await Task.Run(() =>
        {
            try { return category.Clean(ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLog.Warn($"Nettoyage « {category.Name} »", ex); return new SweepResult(0, 0, 0); }
        }, ct);
        AppLog.Info($"Nettoyage « {category.Name} » : {result.Bytes} octets, {result.Files} fichiers, {result.Skipped} ignorés.");
        return result;
    }

    // ---- Constructeurs de catégories basées sur des dossiers ----

    private static CleanupCategory Folders(string id, string name, string description, Func<IEnumerable<string>> roots,
        TimeSpan? olderThan, string pattern = "*", bool recursive = true, bool defaultSelected = true, string? warning = null,
        Func<IEnumerable<string>>? extraFiles = null)
    {
        IEnumerable<FileInfo> Files() =>
            roots().Distinct(StringComparer.OrdinalIgnoreCase)
                   .SelectMany(r => FileSweeper.Enumerate(r, pattern, olderThan, recursive))
                   .Concat((extraFiles?.Invoke() ?? Enumerable.Empty<string>()).Where(File.Exists).Select(f => new FileInfo(f)));

        return new CleanupCategory
        {
            Id = id,
            Name = name,
            Description = description,
            DefaultSelected = defaultSelected,
            Warning = warning,
            Analyze = () => FileSweeper.Measure(Files()),
            Clean = ct =>
            {
                var r = FileSweeper.Delete(Files(), ct);
                if (recursive) foreach (var root in roots()) FileSweeper.RemoveEmptyFolders(root);
                return r;
            },
        };
    }

    private static SweepResult SweepAndPrune(string root, TimeSpan? olderThan, CancellationToken ct)
    {
        var r = FileSweeper.Delete(FileSweeper.Enumerate(root, "*", olderThan), ct);
        FileSweeper.RemoveEmptyFolders(root);
        return r;
    }

    /// <summary>Arrête des services le temps d'une action, puis les redémarre s'ils tournaient.</summary>
    private static SweepResult WithServicesStopped(string[] names, Func<SweepResult> action)
    {
        var restart = new List<ServiceController>();
        try
        {
            foreach (var n in names)
            {
                var sc = new ServiceController(n);
                try
                {
                    if (sc.Status == ServiceControllerStatus.Running)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                        restart.Add(sc);
                    }
                }
                catch (Exception ex) { AppLog.Warn($"Arrêt du service {n}", ex); }
            }
            return action();
        }
        finally
        {
            foreach (var sc in restart)
            {
                try { sc.Start(); } catch (Exception ex) { AppLog.Warn($"Redémarrage du service {sc.ServiceName}", ex); }
                sc.Dispose();
            }
        }
    }
}

/// <summary>Caches des navigateurs (familles Chromium et Firefox).</summary>
public sealed record BrowserCache(string Name, IReadOnlyList<string> CacheFolders);

public static class BrowserCaches
{
    // Dossier "User Data" relatif à LOCALAPPDATA (ou chemin complet Opera)
    private static readonly (string Name, string Relative)[] Chromium =
    [
        ("Google Chrome", @"Google\Chrome\User Data"),
        ("Microsoft Edge", @"Microsoft\Edge\User Data"),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"Vivaldi\User Data"),
        ("Opera", @"Opera Software\Opera Stable"),
        ("Opera GX", @"Opera Software\Opera GX Stable"),
    ];

    private static readonly string[] ChromiumCacheSubfolders =
        ["Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage", @"Service Worker\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];

    public static List<BrowserCache> Detect()
    {
        var result = new List<BrowserCache>();
        var profiles = FileSweeper.UserProfiles().ToList();

        foreach (var (name, rel) in Chromium)
        {
            var folders = new List<string>();
            foreach (var p in profiles)
            {
                var root = Path.Combine(p, @"AppData\Local", rel);
                if (!Directory.Exists(root)) continue;
                folders.Add(Path.Combine(root, "ShaderCache"));
                folders.Add(Path.Combine(root, "GrShaderCache"));
                // Profils Chromium : "Default", "Profile 1"… (Opera range ses caches à la racine)
                var profileDirs = Directory.GetDirectories(root)
                    .Where(d => Path.GetFileName(d) is "Default" || Path.GetFileName(d).StartsWith("Profile ", StringComparison.Ordinal))
                    .Append(root);
                foreach (var pd in profileDirs)
                    folders.AddRange(ChromiumCacheSubfolders.Select(s => Path.Combine(pd, s)));
            }
            if (folders.Count > 0) result.Add(new BrowserCache(name, folders.Where(Directory.Exists).ToList()));
        }

        var ff = new List<string>();
        foreach (var p in profiles)
        {
            var root = Path.Combine(p, @"AppData\Local\Mozilla\Firefox\Profiles");
            if (!Directory.Exists(root)) continue;
            foreach (var prof in Directory.GetDirectories(root))
            {
                ff.Add(Path.Combine(prof, "cache2"));
                ff.Add(Path.Combine(prof, "startupCache"));
                ff.Add(Path.Combine(prof, "thumbnails"));
            }
        }
        if (ff.Count > 0) result.Add(new BrowserCache("Firefox", ff.Where(Directory.Exists).ToList()));

        return result.Where(b => b.CacheFolders.Count > 0).ToList();
    }
}

/// <summary>Corbeille de Windows (API du shell).</summary>
internal static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    public static SweepResult Measure()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0
            ? new SweepResult(info.i64Size, (int)Math.Min(info.i64NumItems, int.MaxValue), 0)
            : new SweepResult(0, 0, 0);
    }

    public static SweepResult Empty()
    {
        var before = Measure();
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        // S_OK, ou corbeille déjà vide (E_UNEXPECTED sur certaines versions)
        return hr == 0 ? before : new SweepResult(0, 0, before.Files);
    }
}

/// <summary>
/// Suppression de Windows.old par l'outil officiel de Windows (Nettoyage de disque, profil
/// « Installations précédentes de Windows ») : gère les droits et les fichiers système correctement.
/// </summary>
internal static class WindowsOld
{
    private const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations";
    private const string Flag = "StateFlags0099";

    public static SweepResult Remove(string path)
    {
        var before = FileSweeper.Measure(FileSweeper.Enumerate(path));
        using (var k = Registry.LocalMachine.OpenSubKey(Key, writable: true))
        {
            if (k is null) return new SweepResult(0, 0, before.Files);
            k.SetValue(Flag, 2, RegistryValueKind.DWord);
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cleanmgr.exe"), "/sagerun:99")
            {
                UseShellExecute = false,
            });
            p?.WaitForExit((int)TimeSpan.FromMinutes(30).TotalMilliseconds);
        }
        finally
        {
            // On retire notre profil de nettoyage : le registre revient à son état d'origine
            using var k = Registry.LocalMachine.OpenSubKey(Key, writable: true);
            k?.DeleteValue(Flag, throwOnMissingValue: false);
        }
        var after = Directory.Exists(path) ? FileSweeper.Measure(FileSweeper.Enumerate(path)) : new SweepResult(0, 0, 0);
        return new SweepResult(Math.Max(0, before.Bytes - after.Bytes), Math.Max(0, before.Files - after.Files), after.Files);
    }
}
