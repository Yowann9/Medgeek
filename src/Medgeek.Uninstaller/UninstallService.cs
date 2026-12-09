using System.Diagnostics;
using Medgeek.Adware;
using Medgeek.Cleanup;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Medgeek.Core.Uninstall;

namespace Medgeek.Uninstaller;

/// <summary>Résultat de la désinstallation d'un élément.</summary>
public sealed record UninstallOutcome(UninstallTarget Target, bool Removed, bool Silent, string Message);

/// <summary>
/// Désinstallation d'un programme : en silencieux quand la technologie du désinstalleur est connue
/// (MSI, Inno Setup, NSIS, commande déclarée), sinon avec son interface habituelle. Les applications
/// du Store sont retirées avec Remove-AppxPackage. Les restes sont recherchés ensuite (voir LeftoverScanner).
/// </summary>
public static class UninstallService
{
    /// <summary>Délai maximal d'un désinstalleur silencieux (au-delà, il attend sans doute une réponse).</summary>
    public static readonly TimeSpan SilentTimeout = TimeSpan.FromMinutes(15);

    public static async Task<UninstallOutcome> UninstallAsync(UninstallTarget t, bool preferSilent, CancellationToken ct)
    {
        if (t.IsStore) return await RemoveStoreAppAsync(t, ct);

        var silent = preferSilent ? UninstallRules.SilentCommand(t.Kind, Environment.ExpandEnvironmentVariables(t.UninstallString),
                                                                 Environment.ExpandEnvironmentVariables(t.QuietUninstallString), t.MsiCode) : null;
        int code;
        if (silent is { } cmd && cmd.Exe.Length > 0)
        {
            var exe = cmd.Exe.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? Path.Combine(Environment.SystemDirectory, "msiexec.exe") : cmd.Exe;
            AppLog.Info($"Désinstallation silencieuse de « {t.Name} » : {exe} {cmd.Args}");
            using var proc = Process.Start(new ProcessStartInfo(exe, cmd.Args) { UseShellExecute = false, CreateNoWindow = true })
                             ?? throw new InvalidOperationException("Le désinstalleur n'a pas démarré.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(SilentTimeout);
            try { await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { /* déjà fini */ }
                return new UninstallOutcome(t, false, true, "Le désinstalleur ne répond plus (15 min) : relancez sans le mode silencieux.");
            }
            code = proc.ExitCode;
        }
        else
        {
            if (t.Program is null) return new UninstallOutcome(t, false, false, "Commande de désinstallation introuvable.");
            code = await ProgramInventory.UninstallAsync(t.Program, ct);
        }

        // Certains désinstalleurs (NSIS, Inno) se recopient dans %TEMP% et rendent la main tout de suite :
        // on attend que la clé de désinstallation disparaisse, ou que leur copie se termine.
        var present = await WaitForRemovalAsync(t, ct);
        var message = UninstallRules.Outcome(code, present, false);
        AppLog.Info($"Désinstallation de « {t.Name} » : {message}.");
        return new UninstallOutcome(t, !present, silent is not null, message);
    }

    private static async Task<bool> WaitForRemovalAsync(UninstallTarget t, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
        while (true)
        {
            if (!KeyExists(t.RegistryKey)) return false;
            if (DateTime.UtcNow > deadline || !UninstallerCopyRunning()) return KeyExists(t.RegistryKey);
            await Task.Delay(1500, ct);
        }
    }

    /// <summary>Copie temporaire d'un désinstalleur encore en cours (Au_.exe de NSIS, _iu*.tmp d'Inno…).</summary>
    private static bool UninstallerCopyRunning()
    {
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var n = p.ProcessName;
                if (n.StartsWith("Au_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Un_A", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("_iu", StringComparison.OrdinalIgnoreCase) || n.StartsWith("unins0", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception) { /* processus protégé */ }
            finally { p.Dispose(); }
        }
        return false;
    }

    public static bool KeyExists(string registryKey)
    {
        if (registryKey.Length == 0) return false;
        var (hive, sub) = RegistryPaths.Split(registryKey);
        using var k = hive?.OpenSubKey(sub);
        return k is not null;
    }

    private static async Task<UninstallOutcome> RemoveStoreAppAsync(UninstallTarget t, CancellationToken ct)
    {
        AppLog.Info($"Retrait de l'application du Store « {t.Name} » ({t.PackageFullName})");
        var r = await ProcessRunner.PowerShellAsync($"Remove-AppxPackage -Package '{t.PackageFullName.Replace("'", "''")}'", ct, TimeSpan.FromMinutes(5));
        if (r.ExitCode != 0)
            return new UninstallOutcome(t, false, true, "Échec : " + ProcessRunner.CleanError(r.Error));
        var check = await ProcessRunner.PowerShellAsync($"if (Get-AppxPackage | Where-Object PackageFullName -eq '{t.PackageFullName.Replace("'", "''")}') {{ 'present' }}", ct);
        var present = check.Output.Contains("present", StringComparison.OrdinalIgnoreCase);
        return new UninstallOutcome(t, !present, true, present ? "Toujours présente" : "Désinstallée (réinstallable depuis le Microsoft Store)");
    }
}
