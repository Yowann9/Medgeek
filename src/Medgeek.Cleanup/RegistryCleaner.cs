using System.Diagnostics;
using System.Text.Json;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Microsoft.Win32;

namespace Medgeek.Cleanup;

/// <summary>Entrée de registre orpheline (évidente) proposée à la suppression.</summary>
/// <param name="Category">Famille : désinstallation fantôme, démarrage cassé, chemin d'application cassé.</param>
/// <param name="Description">Ce que c'est, en clair.</param>
/// <param name="KeyPath">Clé complète (HKEY_LOCAL_MACHINE\…).</param>
/// <param name="ValueName">Valeur à supprimer, ou null pour supprimer la clé entière.</param>
/// <param name="Reason">Pourquoi elle est orpheline.</param>
public sealed record RegistryIssue(string Category, string Description, string KeyPath, string? ValueName, string Reason);

/// <summary>
/// Nettoyage PRUDENT du registre : uniquement des entrées orphelines évidentes, dont la cible
/// n'existe plus sur le disque. Chaque correction est précédée d'un export .reg restaurable.
/// Pas de « nettoyage agressif ».
/// </summary>
public sealed class RegistryCleaner
{
    private readonly string _backupRoot;

    /// <param name="backupRoot">Dossier des sauvegardes sur le PC (C:\ProgramData\Medgeek\Backups\Registre).</param>
    public RegistryCleaner(string backupRoot) => _backupRoot = backupRoot;

    public List<RegistryIssue> Scan()
    {
        var issues = new List<RegistryIssue>();
        ScanUninstall(issues);
        ScanRun(issues);
        ScanAppPaths(issues);
        return issues;
    }

    private static void ScanUninstall(List<RegistryIssue> issues)
    {
        foreach (var p in ProgramInventory.List())
        {
            if (p.IsMsi) continue; // Windows Installer garde sa propre copie : on n'y touche pas
            var (exe, _) = MaintenanceRules.SplitCommand(Environment.ExpandEnvironmentVariables(p.UninstallString));
            if (!Path.IsPathRooted(exe) || File.Exists(exe)) continue;
            var location = Environment.ExpandEnvironmentVariables(p.InstallLocation.Trim('"'));
            if (location.Length > 0 && Directory.Exists(location)) continue;
            issues.Add(new RegistryIssue("Désinstallation fantôme", $"« {p.Name} » dans la liste des programmes",
                p.RegistryKey, null, $"Le désinstalleur {exe} n'existe plus."));
        }
    }

    private static void ScanRun(List<RegistryIssue> issues)
    {
        (RegistryKey, string, string)[] runs =
        [
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKEY_LOCAL_MACHINE"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKEY_LOCAL_MACHINE"),
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKEY_CURRENT_USER"),
        ];
        foreach (var (hive, path, label) in runs)
        {
            using var k = hive.OpenSubKey(path);
            if (k is null) continue;
            foreach (var name in k.GetValueNames().Where(n => n.Length > 0))
            {
                var (exe, _) = MaintenanceRules.SplitCommand(Environment.ExpandEnvironmentVariables(k.GetValue(name)?.ToString() ?? ""));
                if (!Path.IsPathRooted(exe) || File.Exists(exe)) continue;
                issues.Add(new RegistryIssue("Démarrage cassé", $"« {name} » lancé au démarrage",
                    $@"{label}\{path}", name, $"Le programme {exe} n'existe plus."));
            }
        }
    }

    private static void ScanAppPaths(List<RegistryIssue> issues)
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        using var root = Registry.LocalMachine.OpenSubKey(path);
        if (root is null) return;
        foreach (var sub in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            var target = Environment.ExpandEnvironmentVariables((k?.GetValue("") as string ?? "").Trim('"'));
            if (target.Length == 0 || !Path.IsPathRooted(target) || File.Exists(target)) continue;
            issues.Add(new RegistryIssue("Chemin d'application cassé", $"Raccourci système « {sub} »",
                $@"HKEY_LOCAL_MACHINE\{path}\{sub}", null, $"{target} n'existe plus."));
        }
    }

    /// <summary>
    /// Sauvegarde puis supprime les entrées. Renvoie le dossier de sauvegarde (restaurable).
    /// Une entrée dont la sauvegarde échoue n'est PAS supprimée.
    /// </summary>
    public string Fix(IEnumerable<RegistryIssue> issues)
    {
        var folder = Path.Combine(_backupRoot, DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
        Directory.CreateDirectory(folder);
        var done = new List<RegistryIssue>();
        int i = 0;
        foreach (var issue in issues)
        {
            var file = Path.Combine(folder, $"{++i:000}.reg");
            if (!Export(issue.KeyPath, file))
            {
                AppLog.Warn($"Registre : sauvegarde impossible, entrée conservée : {issue.KeyPath}");
                continue;
            }
            try
            {
                Delete(issue);
                done.Add(issue);
                AppLog.Info($"Registre : supprimé {issue.KeyPath} {issue.ValueName} (sauvegarde {file})");
            }
            catch (Exception ex) { AppLog.Warn($"Registre : suppression impossible {issue.KeyPath}", ex); }
        }
        File.WriteAllText(Path.Combine(folder, "manifeste.json"), JsonSerializer.Serialize(done, new JsonSerializerOptions { WriteIndented = true }));
        return folder;
    }

    /// <summary>Réimporte toutes les sauvegardes d'un dossier.</summary>
    public static int Restore(string folder)
    {
        int ok = 0;
        foreach (var file in Directory.GetFiles(folder, "*.reg").OrderBy(f => f))
            if (Run("reg.exe", $"import \"{file}\"") == 0) ok++;
        AppLog.Info($"Registre : {ok} sauvegarde(s) restaurée(s) depuis {folder}");
        return ok;
    }

    /// <summary>Dernier dossier de sauvegarde, ou null.</summary>
    public string? LatestBackup() =>
        Directory.Exists(_backupRoot) ? Directory.GetDirectories(_backupRoot).OrderByDescending(d => d).FirstOrDefault() : null;

    private static bool Export(string keyPath, string file) =>
        Run("reg.exe", $"export \"{keyPath}\" \"{file}\" /y") == 0 && File.Exists(file);

    private static void Delete(RegistryIssue issue)
    {
        var (hive, sub) = Split(issue.KeyPath);
        if (issue.ValueName is null)
        {
            hive.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        }
        else
        {
            using var k = hive.OpenSubKey(sub, writable: true);
            k?.DeleteValue(issue.ValueName, throwOnMissingValue: false);
        }
    }

    private static (RegistryKey Hive, string Sub) Split(string keyPath)
    {
        var idx = keyPath.IndexOf('\\');
        var hiveName = keyPath[..idx];
        var hive = hiveName switch
        {
            "HKEY_LOCAL_MACHINE" or "HKLM" => Registry.LocalMachine,
            "HKEY_CURRENT_USER" or "HKCU" => Registry.CurrentUser,
            _ => throw new ArgumentException($"Ruche non prise en charge : {hiveName}"),
        };
        return (hive, keyPath[(idx + 1)..]);
    }

    private static int Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.WaitForExit(30_000);
        return p.HasExited ? p.ExitCode : -1;
    }
}
