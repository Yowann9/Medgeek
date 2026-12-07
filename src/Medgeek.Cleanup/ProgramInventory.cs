using System.Diagnostics;
using System.Globalization;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Microsoft.Win32;

namespace Medgeek.Cleanup;

/// <summary>Un programme installé (tel qu'affiché dans « Applications installées »).</summary>
public sealed record InstalledProgram(
    string Name,
    string Publisher,
    string Version,
    DateTime? InstallDate,
    long SizeBytes,
    string UninstallString,
    string QuietUninstallString,
    string InstallLocation,
    string RegistryKey,
    bool IsMsi);

/// <summary>Lecture des programmes installés et désinstallation par leur commande officielle.</summary>
public static class ProgramInventory
{
    private static readonly (RegistryKey Hive, string Path, string Label)[] Roots =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKEY_LOCAL_MACHINE"),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "HKEY_LOCAL_MACHINE"),
        (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", "HKEY_CURRENT_USER"),
    ];

    public static List<InstalledProgram> List()
    {
        var result = new Dictionary<string, InstalledProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, path, label) in Roots)
        {
            using var root = hive.OpenSubKey(path);
            if (root is null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k is null) continue;
                    var name = (k.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrEmpty(name)) continue;
                    // Composants système, mises à jour et sous-éléments : masqués comme dans Windows
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") is string { Length: > 0 }) continue;
                    if (k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;

                    var uninstall = k.GetValue("UninstallString") as string ?? "";
                    if (uninstall.Length == 0) continue;

                    var program = new InstalledProgram(
                        name,
                        (k.GetValue("Publisher") as string ?? "").Trim(),
                        (k.GetValue("DisplayVersion") as string ?? "").Trim(),
                        ParseDate(k.GetValue("InstallDate") as string),
                        k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0,
                        uninstall,
                        k.GetValue("QuietUninstallString") as string ?? "",
                        k.GetValue("InstallLocation") as string ?? "",
                        $@"{label}\{path}\{sub}",
                        k.GetValue("WindowsInstaller") is int wi && wi == 1 || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase));

                    // Même programme déclaré en 32 et 64 bits : on garde une seule ligne
                    result.TryAdd($"{name}|{program.Version}", program);
                }
                catch (Exception ex) { AppLog.Warn($"Lecture du programme {sub}", ex); }
            }
        }
        return result.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>
    /// Lance la désinstallation officielle du programme (avec son interface : le technicien suit
    /// les étapes). Pour un MSI, msiexec /x. Attend la fin du processus lancé.
    /// </summary>
    public static async Task<int> UninstallAsync(InstalledProgram p, CancellationToken ct)
    {
        string exe, args;
        var code = MaintenanceRules.MsiProductCode(p.UninstallString) ?? (p.IsMsi ? MaintenanceRules.MsiProductCode(p.RegistryKey) : null);
        if (p.IsMsi && code is not null)
        {
            exe = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            args = $"/x {code}";
        }
        else
        {
            (exe, args) = MaintenanceRules.SplitCommand(Environment.ExpandEnvironmentVariables(p.UninstallString));
        }

        AppLog.Info($"Désinstallation de « {p.Name} » : {exe} {args}");
        using var proc = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true })
                         ?? throw new InvalidOperationException("Le désinstalleur n'a pas démarré.");
        await proc.WaitForExitAsync(ct);
        AppLog.Info($"Désinstallation de « {p.Name} » terminée (code {proc.ExitCode}).");
        return proc.ExitCode;
    }
}
