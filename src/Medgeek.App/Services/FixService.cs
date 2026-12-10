using System.Diagnostics;
using System.IO;
using System.Windows;
using Medgeek.App.ViewModels;
using Medgeek.Core;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Microsoft.Win32;

namespace Medgeek.App.Services;

/// <summary>Correction proposée pour un point du diagnostic.</summary>
/// <param name="Label">Texte du bouton.</param>
/// <param name="Confirm">Question posée avant d'agir (null : pas de question, l'action ne modifie rien ou ouvre un outil).</param>
/// <param name="Run">Action ; renvoie le message de résultat.</param>
public sealed record FixAction(string Label, string? Confirm, Func<MainViewModel, Task<string>> Run);

/// <summary>
/// Associe chaque problème du diagnostic à une correction : soit Medgeek corrige directement
/// (réversible), soit il ouvre la bonne page de Medgeek ou le bon réglage de Windows.
/// </summary>
public static class FixService
{
    private static readonly string Sys = Environment.SystemDirectory;

    /// <summary>Correction disponible pour cet identifiant de problème (« section.id ») ; null si aucune.</summary>
    public static FixAction? For(string findingId)
    {
        var parts = findingId.Split('.', 2);
        var section = parts[0];
        var id = parts.Length > 1 ? parts[1] : "";
        var key = id.Split('.')[0];

        return (section, key) switch
        {
            ("system", "activation") => Open("Ouvrir l'activation", "ms-settings:activation"),
            ("system", "reboot") or ("system", "uptime") => new FixAction("Redémarrer",
                "Redémarrer le PC dans 30 secondes ?\nEnregistrez le travail en cours avant.",
                _ => Task.FromResult(Run("shutdown.exe", "/r /t 30 /c \"Redémarrage demandé par Medgeek\"", "Redémarrage dans 30 s (« shutdown /a » pour annuler)."))),
            ("system", "win10") => Open("Ouvrir Windows Update", "ms-settings:windowsupdate"),

            ("disks", "space") => Go("Nettoyer", "Nettoyage"),
            ("disks", "health") or ("disks", "wear") or ("disks", "smartpredict") or ("disks", "temp") or ("disks", "hddsystem")
                => Go("Voir la santé du disque", "Composants/Disques"),

            ("events", "disk") => Go("Voir la santé du disque", "Composants/Disques"),
            ("events", "whea") or ("events", "kp41") => Go("Lancer un test de stabilité", "Stress tests"),

            ("drivers", "device") or ("drivers", "gpu") or ("drivers", "count") => Go("Mettre à jour les pilotes", "Pilotes"),

            ("startup", "count") or ("startup", "services") => Go("Gérer le démarrage", "Nettoyage/Démarrage"),
            ("startup", "task") => Go("Analyser (Anti-adware)", "Anti-adware"),

            ("security", "av") or ("security", "realtime") => Open("Ouvrir Sécurité Windows", "windowsdefender:"),
            ("security", "avupdate") or ("security", "sigage") => new FixAction("Mettre à jour Defender", null, _ => Task.Run(() =>
                Run(DefenderCmd(), "-SignatureUpdate", "Signatures de Windows Defender mises à jour."))),
            ("security", "firewall") => new FixAction("Activer le pare-feu",
                "Réactiver le pare-feu Windows sur tous les réseaux ?",
                _ => Task.Run(() => Run("netsh.exe", "advfirewall set allprofiles state on", "Pare-feu Windows réactivé."))),
            ("security", "updates") => Open("Ouvrir Windows Update", "ms-settings:windowsupdate-action"),
            ("security", "wuservice") => new FixAction("Réactiver Windows Update",
                "Remettre le service Windows Update en démarrage normal et le lancer ?",
                _ => Task.Run(() =>
                {
                    Run("sc.exe", "config wuauserv start= demand", "");
                    return Run("sc.exe", "start wuauserv", "Service Windows Update réactivé.", allowFailure: true);
                })),
            ("security", "uac") => new FixAction("Réactiver le contrôle de compte (UAC)",
                "Réactiver le contrôle de compte d'utilisateur ?\nUn redémarrage sera nécessaire.",
                _ => Task.Run(() =>
                {
                    using var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
                    k.SetValue("EnableLUA", 1, RegistryValueKind.DWord);
                    k.SetValue("ConsentPromptBehaviorAdmin", 5, RegistryValueKind.DWord);
                    return "Contrôle de compte réactivé : redémarrez le PC.";
                })),

            ("integrity", _) or (_, "dism") or (_, "sfc") => new FixAction("Réparer Windows (DISM + SFC)", null, async m =>
            {
                m.Navigate("Diagnostic");
                await m.Diagnostic.IntegrityCommand.ExecuteAsync(null);
                return m.Diagnostic.Message;
            }),

            ("hardware", "cputemp") or ("hardware", "gputemp") => Go("Surveiller les températures", "Capteurs"),
            ("hardware", "xmp") or ("hardware", "ramsize") or ("hardware", "singlechannel") or ("hardware", "mixedram") => Go("Voir la mémoire", "Composants/Résumé"),
            ("hardware", "battery") => Go("Voir la batterie", "Composants/Batterie"),
            _ => null,
        };
    }

    public static bool HasFix(Finding f) => f.Severity >= Severity.Warning && For(f.Id) is not null;

    /// <summary>Exécute la correction (avec confirmation si elle modifie le PC) et renvoie le message à afficher.</summary>
    public static async Task<string?> ExecuteAsync(Finding f, MainViewModel main)
    {
        var fix = For(f.Id);
        if (fix is null) return null;
        if (fix.Confirm is not null &&
            MessageBox.Show($"{f.Title}\n\n{fix.Confirm}", "Résoudre", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return null;
        try
        {
            var msg = await fix.Run(main);
            AppLog.Info($"Correction « {fix.Label} » pour {f.Id} : {msg}");
            return msg;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Correction {f.Id}", ex);
            return $"« {fix.Label} » impossible : {ex.Message}";
        }
    }

    private static FixAction Open(string label, string uri) => new(label, null, _ =>
    {
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        return Task.FromResult("");
    });

    private static FixAction Go(string label, string target) => new(label, null, m =>
    {
        m.Navigate(target);
        return Task.FromResult("");
    });

    private static string DefenderCmd()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(pf, @"Windows Defender\MpCmdRun.exe");
    }

    private static string Run(string exe, string args, string ok, bool allowFailure = false)
    {
        var path = Path.IsPathRooted(exe) ? exe : Path.Combine(Sys, exe);
        var r = ProcessRunner.Run(path, args, TimeSpan.FromMinutes(5));
        if (r.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException(ProcessRunner.CleanError(r.Error + "\n" + r.Output));
        return ok;
    }
}
