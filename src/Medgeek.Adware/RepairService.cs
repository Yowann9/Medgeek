using Medgeek.Core.Adware;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Microsoft.Win32;

namespace Medgeek.Adware;

/// <summary>
/// Réparations système façon AdwCleaner. Avant chaque réparation, ce qui va changer est sauvegardé
/// (export du registre, copie du hosts, export du pare-feu, renommage des dossiers) : tout se rétablit.
/// </summary>
public sealed class RepairService
{
    private const string InetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const string Connections = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections";
    private const string Winsock = @"SYSTEM\CurrentControlSet\Services\WinSock2\Parameters";
    private const string Tcpip = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
    private const string FwPolicy = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    private static readonly string Sys = Environment.SystemDirectory;
    private static readonly TimeSpan T = TimeSpan.FromMinutes(2);

    public RepairService(string directory) => Directory = directory;

    /// <summary>Dossier des séances de réparation (dans la quarantaine Medgeek du PC).</summary>
    public string Directory { get; }

    private static string HostsPath => Path.Combine(Sys, @"drivers\etc\hosts");
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    // =====================================================================================
    // Analyse (lecture seule)
    // =====================================================================================

    public IReadOnlyList<RepairInfo> Scan()
    {
        var list = new List<RepairInfo>();
        foreach (var r in RepairCatalog.All())
        {
            string finding = "";
            try { finding = Find(r.Kind); }
            catch (Exception ex) { AppLog.Warn($"Réparations : analyse {r.Kind}", ex); }
            var advised = finding.Length > 0 && (r.Kind != RepairKind.BrowserPolicies || HasHijackPolicies());
            if (r.Kind == RepairKind.BrowserPolicies && finding.Length > 0 && !advised)
                finding += " (réglages d'optimisation, sans détournement : rien à faire)";
            list.Add(r with { Finding = finding, Advised = advised });
        }
        return list;
    }

    private static string Find(RepairKind kind)
    {
        switch (kind)
        {
            case RepairKind.Proxy:
            {
                var parts = new List<string>();
                using (var k = Registry.CurrentUser.OpenSubKey(InetSettings))
                {
                    if (k?.GetValue("ProxyEnable") is int e && e == 1) parts.Add($"proxy actif : {k.GetValue("ProxyServer")}");
                    if (k?.GetValue("AutoConfigURL") is string url && url.Length > 0) parts.Add($"script de configuration : {url}");
                }
                using (var k = Registry.LocalMachine.OpenSubKey(Connections))
                    if (RepairCatalog.WinHttpProxy(k?.GetValue("WinHttpSettings") as byte[]) is { Length: > 0 } wp) parts.Add($"proxy système (WinHTTP) : {wp}");
                return string.Join(" · ", parts);
            }
            case RepairKind.BrowserPolicies:
            {
                var kept = RepairCatalog.MedgeekPolicyValues();
                var hits = new List<string>();
                foreach (var (hive, name) in Hives())
                    foreach (var key in RepairCatalog.BrowserPolicyKeys)
                    {
                        int n = CountPolicyValues(hive, key, kept);
                        if (n > 0) hits.Add($"{BrowserOf(key)} ({name}) : {n} réglage(s)");
                    }
                if (File.Exists(FirefoxPoliciesFile() ?? "")) hits.Add("Firefox : policies.json");
                return hits.Count == 0 ? "" : "Stratégies présentes — " + string.Join(", ", hits);
            }
            case RepairKind.Hosts:
            {
                if (!File.Exists(HostsPath)) return "fichier hosts absent";
                var custom = AdwareRules.CustomHostsEntries(File.ReadAllText(HostsPath));
                return custom.Count == 0 ? "" : $"{custom.Count} entrée(s) ajoutée(s) : {string.Join(", ", custom.Take(4))}{(custom.Count > 4 ? "…" : "")}";
            }
            case RepairKind.Winsock:
            {
                var third = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cat in new[] { @"\Protocol_Catalog9\Catalog_Entries", @"\Protocol_Catalog9\Catalog_Entries64" })
                {
                    using var k = Registry.LocalMachine.OpenSubKey(Winsock + cat);
                    if (k is null) continue;
                    foreach (var sub in k.GetSubKeyNames())
                    {
                        using var e = k.OpenSubKey(sub);
                        var path = RepairCatalog.WinsockProviderPath(e?.GetValue("PackedCatalogItem") as byte[]);
                        if (path is not null && !RepairCatalog.IsWindowsWinsockProvider(path)) third.Add(path);
                    }
                }
                return third.Count == 0 ? "" : "Module réseau tiers inséré : " + string.Join(", ", third.Take(3));
            }
            case RepairKind.Firewall:
            {
                var off = new List<string>();
                foreach (var (p, label) in new[] { ("DomainProfile", "domaine"), ("StandardProfile", "privé"), ("PublicProfile", "public") })
                {
                    using var k = Registry.LocalMachine.OpenSubKey($@"{FwPolicy}\{p}");
                    if (k?.GetValue("EnableFirewall") is int v && v == 0) off.Add(label);
                }
                return off.Count == 0 ? "" : "Pare-feu désactivé (réseau " + string.Join(", ", off) + ")";
            }
            default:
                return "";
        }
    }

    private static bool HasHijackPolicies()
    {
        foreach (var (hive, _) in Hives())
            foreach (var key in RepairCatalog.BrowserPolicyKeys)
            {
                using var k = hive.OpenSubKey(key);
                if (k is null) continue;
                if (k.GetValueNames().Concat(k.GetSubKeyNames()).Any(RepairCatalog.IsHijackPolicy)) return true;
            }
        return File.Exists(FirefoxPoliciesFile() ?? "");
    }

    private static IEnumerable<(RegistryKey Hive, string Name)> Hives() =>
        [(Registry.LocalMachine, "HKLM"), (Registry.CurrentUser, "HKCU")];

    private static string BrowserOf(string key) => key.Split('\\').Last() switch
    {
        "Chrome" => "Chrome",
        "Edge" => "Edge",
        "Brave" => "Brave",
        "Firefox" => "Firefox",
        "Chromium" => "Chromium",
        var x => x,
    };

    private static int CountPolicyValues(RegistryKey hive, string key, IReadOnlyDictionary<string, HashSet<string>> kept)
    {
        using var k = hive.OpenSubKey(key);
        if (k is null) return 0;
        int n = k.GetValueNames().Count(v => RepairCatalog.ShouldRemovePolicy(key, v, kept));
        foreach (var sub in k.GetSubKeyNames()) n += CountAll(k, sub);
        return n;
    }

    private static int CountAll(RegistryKey parent, string name)
    {
        using var k = parent.OpenSubKey(name);
        if (k is null) return 0;
        return k.ValueCount + k.GetSubKeyNames().Sum(s => CountAll(k, s));
    }

    private static string? FirefoxPoliciesFile()
    {
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (string.IsNullOrEmpty(pf)) continue;
            var f = Path.Combine(pf, @"Mozilla Firefox\distribution\policies.json");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    // =====================================================================================
    // Application
    // =====================================================================================

    public async Task<(RepairSession Session, List<string> Errors)> ApplyAsync(IReadOnlyList<RepairKind> kinds, IProgress<string>? progress, CancellationToken ct)
    {
        var session = new RepairSession { Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") };
        session.Folder = Path.Combine(Directory, session.Id);
        System.IO.Directory.CreateDirectory(session.Folder);
        var errors = new List<string>();
        foreach (var kind in kinds)
        {
            ct.ThrowIfCancellationRequested();
            var title = RepairCatalog.All().First(r => r.Kind == kind).Title;
            progress?.Report(title);
            try
            {
                await Task.Run(() => Apply(kind, session), ct);
                session.Repairs.Add(kind);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{title} : {ex.Message}");
                AppLog.Warn($"Réparation {kind}", ex);
            }
            Save(session);
        }
        AppLog.Info($"Réparations {session.Id} : {string.Join(", ", session.Repairs)} ; {errors.Count} erreur(s).");
        return (session, errors);
    }

    private void Apply(RepairKind kind, RepairSession s)
    {
        switch (kind)
        {
            case RepairKind.Dns:
                Run("ipconfig.exe", "/flushdns");
                break;

            case RepairKind.Proxy:
                ExportKey(s, $@"HKEY_CURRENT_USER\{InetSettings}");
                ExportKey(s, $@"HKEY_LOCAL_MACHINE\{Connections}");
                Save(s);
                using (var k = Registry.CurrentUser.OpenSubKey(InetSettings, writable: true))
                {
                    if (k is not null)
                    {
                        k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                        k.DeleteValue("ProxyServer", false);
                        k.DeleteValue("AutoConfigURL", false);
                    }
                }
                Run("netsh.exe", "winhttp reset proxy");
                break;

            case RepairKind.BrowserPolicies:
            {
                var kept = RepairCatalog.MedgeekPolicyValues();
                foreach (var (hive, name) in Hives())
                    foreach (var key in RepairCatalog.BrowserPolicyKeys)
                    {
                        if (CountPolicyValues(hive, key, kept) == 0) continue;
                        ExportKey(s, $@"{(name == "HKLM" ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER")}\{key}");
                        Save(s);
                        ClearPolicies(hive, key, kept);
                    }
                if (FirefoxPoliciesFile() is { } ff)
                {
                    var copy = Path.Combine(s.Folder, "firefox-policies.json");
                    File.Copy(ff, copy, true);
                    s.Backups.Add(new FileBackup { Original = ff, Copy = copy });
                    Save(s);
                    File.Delete(ff);
                }
                break;
            }

            case RepairKind.Hosts:
            {
                var copy = Path.Combine(s.Folder, "hosts");
                if (File.Exists(HostsPath))
                {
                    File.Copy(HostsPath, copy, true);
                    s.Backups.Add(new FileBackup { Original = HostsPath, Copy = copy });
                    Save(s);
                    File.SetAttributes(HostsPath, FileAttributes.Normal);
                }
                File.WriteAllText(HostsPath, RepairCatalog.DefaultHosts);
                Run("ipconfig.exe", "/flushdns");
                break;
            }

            case RepairKind.Winsock:
                ExportKey(s, $@"HKEY_LOCAL_MACHINE\{Winsock}");
                Save(s);
                Run("netsh.exe", "winsock reset");
                break;

            case RepairKind.TcpIp:
                ExportKey(s, $@"HKEY_LOCAL_MACHINE\{Tcpip}");
                Save(s);
                Run("netsh.exe", $"int ip reset \"{Path.Combine(s.Folder, "tcpip-reset.log")}\"", allowFailure: true);
                break;

            case RepairKind.Firewall:
            {
                var wfw = Path.Combine(s.Folder, "pare-feu.wfw");
                Run("netsh.exe", $"advfirewall export \"{wfw}\"");
                if (!File.Exists(wfw)) throw new InvalidOperationException("export du pare-feu impossible : rien n'a été modifié.");
                s.Backups.Add(new FirewallBackup { ExportFile = wfw });
                Save(s);
                Run("netsh.exe", "advfirewall reset");
                break;
            }

            case RepairKind.WindowsUpdate:
            {
                StopUpdateServices();
                try
                {
                    foreach (var folder in new[] { Path.Combine(WinDir, "SoftwareDistribution"), Path.Combine(Sys, "catroot2") })
                    {
                        if (!System.IO.Directory.Exists(folder)) continue;
                        var renamed = folder + ".medgeek-" + s.Id;
                        System.IO.Directory.Move(folder, renamed);
                        s.Backups.Add(new FolderRenameBackup { Original = folder, Renamed = renamed });
                        Save(s);
                    }
                }
                finally { StartUpdateServices(); }
                break;
            }
        }
    }

    private static void ClearPolicies(RegistryKey hive, string key, IReadOnlyDictionary<string, HashSet<string>> kept)
    {
        using (var k = hive.OpenSubKey(key, writable: true))
        {
            if (k is null) return;
            foreach (var v in k.GetValueNames().Where(v => RepairCatalog.ShouldRemovePolicy(key, v, kept)))
                k.DeleteValue(v, false);
            foreach (var sub in k.GetSubKeyNames())
                k.DeleteSubKeyTree(sub, false);
            if (k.ValueCount > 0) return;
        }
        hive.DeleteSubKeyTree(key, false);
    }

    private static void ExportKey(RepairSession s, string fullKey)
    {
        var (hive, sub) = RegistryPaths.Split(fullKey);
        using (var probe = hive?.OpenSubKey(sub))
        {
            if (probe is null)
            {
                s.Backups.Add(new RegistryBackup { Key = fullKey, Absent = true });
                return;
            }
        }
        var file = Path.Combine(s.Folder, $"{s.Backups.Count + 1:000}-registre.reg");
        var r = ProcessRunner.Run(Path.Combine(Sys, "reg.exe"), $"export \"{fullKey}\" \"{file}\" /y", TimeSpan.FromSeconds(60));
        if (r.ExitCode != 0 || !File.Exists(file))
            throw new InvalidOperationException($"sauvegarde de {fullKey} impossible : rien n'a été modifié.");
        s.Backups.Add(new RegistryBackup { Key = fullKey, ExportFile = file });
    }

    private static readonly string[] UpdateServices = ["wuauserv", "bits", "cryptsvc", "usosvc"];

    private static void StopUpdateServices()
    {
        foreach (var svc in UpdateServices) Run("net.exe", $"stop {svc} /y", allowFailure: true);
    }

    private static void StartUpdateServices()
    {
        foreach (var svc in UpdateServices.Reverse()) Run("net.exe", $"start {svc}", allowFailure: true);
    }

    private static ProcessRunner.Result Run(string exe, string args, bool allowFailure = false)
    {
        var r = ProcessRunner.Run(Path.Combine(Sys, exe), args, T);
        if (r.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException($"{exe} {args.Split(' ')[0]} : {ProcessRunner.CleanError(r.Output + "\n" + r.Error)}");
        return r;
    }

    // =====================================================================================
    // Séances et restauration
    // =====================================================================================

    private static void Save(RepairSession s)
    {
        var file = Path.Combine(s.Folder, "seance.json");
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, RepairSession.Serialize(s));
        File.Move(tmp, file, true);
    }

    public IReadOnlyList<RepairSession> Sessions()
    {
        var list = new List<RepairSession>();
        if (!System.IO.Directory.Exists(Directory)) return list;
        foreach (var dir in System.IO.Directory.EnumerateDirectories(Directory))
        {
            var file = Path.Combine(dir, "seance.json");
            if (!File.Exists(file)) continue;
            try
            {
                var s = RepairSession.Deserialize(File.ReadAllText(file));
                if (s is null) continue;
                s.Folder = dir;
                list.Add(s);
            }
            catch (Exception ex) { AppLog.Warn($"Séance de réparation illisible : {file}", ex); }
        }
        return list.OrderByDescending(s => s.Date).ToList();
    }

    public async Task<(int Restored, List<string> Errors)> RestoreAsync(RepairSession s, IProgress<string>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        int restored = 0;
        bool update = s.Backups.OfType<FolderRenameBackup>().Any(b => !b.Restored);
        if (update) await Task.Run(StopUpdateServices, ct);
        try
        {
            for (int i = s.Backups.Count - 1; i >= 0; i--)
            {
                ct.ThrowIfCancellationRequested();
                var b = s.Backups[i];
                if (b.Restored) continue;
                progress?.Report(b.Describe());
                try
                {
                    await Task.Run(() => Restore(b, s.Id), ct);
                    b.Restored = true;
                    restored++;
                    Save(s);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add($"{b.Describe()} : {ex.Message}");
                    AppLog.Warn($"Restauration de réparation — {b.Describe()}", ex);
                }
            }
        }
        finally
        {
            if (update) await Task.Run(StartUpdateServices, CancellationToken.None);
        }
        return (restored, errors);
    }

    private static void Restore(RepairBackup b, string id)
    {
        switch (b)
        {
            case RegistryBackup { Absent: true }:
                break; // la clé n'existait pas : rien à remettre
            case RegistryBackup r:
            {
                var res = ProcessRunner.Run(Path.Combine(Sys, "reg.exe"), $"import \"{r.ExportFile}\"", TimeSpan.FromSeconds(60));
                if (res.ExitCode != 0) throw new InvalidOperationException($"reg import : {(res.Error + res.Output).Trim()}");
                break;
            }
            case FileBackup f:
                if (File.Exists(f.Original)) File.SetAttributes(f.Original, FileAttributes.Normal);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(f.Original)!);
                File.Copy(f.Copy, f.Original, overwrite: true);
                break;
            case FirewallBackup fw:
                Run("netsh.exe", $"advfirewall import \"{fw.ExportFile}\"");
                break;
            case FolderRenameBackup d:
                if (!System.IO.Directory.Exists(d.Renamed)) throw new DirectoryNotFoundException("dossier sauvegardé introuvable.");
                if (System.IO.Directory.Exists(d.Original))
                    System.IO.Directory.Move(d.Original, d.Original + ".medgeek-remplace-" + id);
                System.IO.Directory.Move(d.Renamed, d.Original);
                break;
        }
    }
}
