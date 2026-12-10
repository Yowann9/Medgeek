using System.IO;
using System.Management;
using Medgeek.Core.Logging;

namespace Medgeek.App.Services;

/// <summary>
/// Vérifie au démarrage que les briques de Windows utilisées par Medgeek sont présentes.
/// Si une mise à jour de Windows en retire ou en change une, seule la fonction concernée est désactivée.
/// </summary>
public static class CompatibilityCheck
{
    public sealed record Item(string Name, bool Ok, string Used);

    public static IReadOnlyList<Item> Run()
    {
        var sys = Environment.SystemDirectory;
        return
        [
            new("WMI (root\\cimv2)", Wmi("root\\cimv2", "SELECT Caption FROM Win32_OperatingSystem"), "fiche matérielle, diagnostic"),
            new("WMI stockage", Wmi("root\\Microsoft\\Windows\\Storage", "SELECT FriendlyName FROM MSFT_PhysicalDisk"), "santé des disques"),
            new("Agent Windows Update", Type.GetTypeFromProgID("Microsoft.Update.Session") is not null, "pilotes"),
            new("Planificateur de tâches", Type.GetTypeFromProgID("Schedule.Service") is not null, "debloat, anti-adware"),
            new("PowerShell", File.Exists(Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe")), "applis du Store, compteurs des disques"),
            new("powercfg", File.Exists(Path.Combine(sys, "powercfg.exe")), "alimentation"),
            new("netsh", File.Exists(Path.Combine(sys, "netsh.exe")), "réparations réseau"),
            new("pnputil", File.Exists(Path.Combine(sys, "pnputil.exe")), "sauvegarde des pilotes"),
            new("Defender (MpCmdRun)", File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe")), "analyse Defender"),
        ];
    }

    public static void LogAll()
    {
        try
        {
            var items = Run();
            AppLog.Info($"Compatibilité Windows {Environment.OSVersion.Version} : "
                        + string.Join(" ; ", items.Select(i => $"{i.Name} {(i.Ok ? "OK" : "ABSENT")}")));
            foreach (var i in items.Where(i => !i.Ok))
                AppLog.Warn($"Brique Windows absente : {i.Name} — fonctions concernées : {i.Used}.");
        }
        catch (Exception ex) { AppLog.Warn("Vérification de compatibilité", ex); }
    }

    private static bool Wmi(string scope, string query)
    {
        try
        {
            using var s = new ManagementObjectSearcher(scope, query);
            using var r = s.Get();
            foreach (var o in r) { o.Dispose(); return true; }
            return true;
        }
        catch { return false; }
    }
}
