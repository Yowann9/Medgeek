using System.Diagnostics;
using System.Text;

namespace Medgeek.Core.Processes;

/// <summary>Lancement discret de commandes Windows (PowerShell, sc.exe, taskkill).</summary>
public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string Output, string Error);

    private static string PowerShellPath =>
        Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    /// <summary>
    /// Exécute un script PowerShell 5.1 (celui de Windows, qui contient le module Appx).
    /// Le script est passé encodé : aucun problème de guillemets ni d'accents.
    /// </summary>
    public static Task<Result> PowerShellAsync(string script, CancellationToken ct, TimeSpan? timeout = null)
    {
        var full = "$ProgressPreference='SilentlyContinue'; $ErrorActionPreference='Stop'; " +
                   "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return RunAsync(PowerShellPath, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            ct, timeout ?? TimeSpan.FromMinutes(5));
    }

    public static async Task<Result> RunAsync(string exe, string args, CancellationToken ct, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{Path.GetFileName(exe)} n'a pas démarré");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        using var reg = timeoutCts.Token.Register(() => { try { p.Kill(true); } catch { /* déjà terminé */ } });

        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (timeoutCts.IsCancellationRequested)
            throw new TimeoutException($"{Path.GetFileName(exe)} : délai dépassé ({timeout.TotalSeconds:0} s)");
        return new Result(p.ExitCode, await output, await error);
    }

    /// <summary>Version synchrone pour les commandes courtes (sc.exe).</summary>
    public static Result Run(string exe, string args, TimeSpan timeout) =>
        RunAsync(exe, args, CancellationToken.None, timeout).GetAwaiter().GetResult();

    /// <summary>Message d'erreur PowerShell lisible (première ligne utile).</summary>
    public static string CleanError(string error)
    {
        var line = error.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("At line", StringComparison.Ordinal)
                                                                              && !l.StartsWith("Au caractère", StringComparison.Ordinal));
        return line ?? "erreur inconnue";
    }
}
