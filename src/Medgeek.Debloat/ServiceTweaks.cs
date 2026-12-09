using Medgeek.Core.Processes;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;
using Microsoft.Win32;

namespace Medgeek.Debloat;

/// <summary>Type de démarrage des services Windows (lu dans le registre, modifié via sc.exe).</summary>
internal static class ServiceTweaks
{
    private static string Sc => Path.Combine(Environment.SystemDirectory, "sc.exe");

    /// <summary>(Start, Delayed) du service, ou null s'il n'existe pas sur ce PC.</summary>
    public static (int Start, bool Delayed)? Read(string service)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}");
        if (key?.GetValue("Start") is not int start) return null;
        var delayed = key.GetValue("DelayedAutostart") is int d && d == 1;
        return (start, delayed);
    }

    /// <summary>Vrai = déjà dans l'état visé ; null = service absent.</summary>
    public static bool? IsApplied(ServiceStartAction a) =>
        Read(a.Service) is { } s ? s.Start == (int)a.Start : null;

    public static ServiceUndo Apply(ServiceStartAction a, string tweakId)
    {
        if (DebloatRules.IsProtectedService(a.Service))
            throw new InvalidOperationException($"Le service {a.Service} est protégé : Medgeek ne le modifie pas.");
        var current = Read(a.Service) ?? throw new InvalidOperationException($"Service {a.Service} introuvable.");

        SetStart(a.Service, (int)a.Start, delayed: false);
        if (a.Start == ServiceStart.Desactive)
            ProcessRunner.Run(Sc, $"stop \"{a.Service}\"", TimeSpan.FromSeconds(30)); // arrêt immédiat, sans importance s'il échoue

        return new ServiceUndo { TweakId = tweakId, Service = a.Service, OriginalStart = current.Start, OriginalDelayed = current.Delayed };
    }

    public static void Restore(ServiceUndo u)
    {
        SetStart(u.Service, u.OriginalStart, u.OriginalDelayed);
        if (u.OriginalStart == 2)
            ProcessRunner.Run(Sc, $"start \"{u.Service}\"", TimeSpan.FromSeconds(30)); // relance, sans importance s'il échoue
    }

    /// <summary>
    /// Passe par le gestionnaire de services (sc config) ; si Windows refuse, écriture directe
    /// dans le registre (prise en compte au prochain démarrage).
    /// </summary>
    private static void SetStart(string service, int start, bool delayed)
    {
        var mode = start switch
        {
            2 => delayed ? "delayed-auto" : "auto",
            3 => "demand",
            4 => "disabled",
            _ => null, // 0/1 : pilotes de démarrage, jamais modifiés par sc
        };
        if (mode is not null)
        {
            var r = ProcessRunner.Run(Sc, $"config \"{service}\" start= {mode}", TimeSpan.FromSeconds(30));
            if (r.ExitCode == 0) return;
            AppLog.Warn($"sc config {service} start= {mode} → code {r.ExitCode} : {r.Output.Trim()} — écriture directe dans le registre.");
        }

        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}", writable: true)
                        ?? throw new InvalidOperationException($"Service {service} introuvable.");
        key.SetValue("Start", start, RegistryValueKind.DWord);
        if (start == 2) key.SetValue("DelayedAutostart", delayed ? 1 : 0, RegistryValueKind.DWord);
    }
}
