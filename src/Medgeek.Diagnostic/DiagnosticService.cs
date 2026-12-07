using System.Globalization;
using System.Text.RegularExpressions;
using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Formatting;
using Medgeek.Core.Hardware;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;
using Medgeek.Hardware.Inventory;
using Microsoft.Win32;

namespace Medgeek.Diagnostic;

/// <summary>Avancement du diagnostic (pour la barre de progression).</summary>
public sealed record DiagnosticProgress(int Percent, string Step);

/// <summary>
/// Diagnostic complet en lecture seule : aucune modification du PC.
/// Chaque rubrique est isolée : si un contrôle échoue, la rubrique est marquée « non vérifiée »
/// et le diagnostic continue.
/// </summary>
public sealed partial class DiagnosticService
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public async Task<DiagnosticReport> RunAsync(
        HardwareSheet sheet,
        IReadOnlyList<SensorReading> sensors,
        IProgress<DiagnosticProgress>? progress,
        CancellationToken ct)
    {
        var report = new DiagnosticReport
        {
            MachineTitle = HardwareNames.MachineTitle(sheet.System, sheet.Board),
            ComputerName = sheet.System?.ComputerName ?? Environment.MachineName,
            WindowsVersion = sheet.System is { } s ? $"{s.OsName} {s.OsVersion} (build {s.OsBuild})" : "",
            HardwareSummary = SpecSheetFormatter.Format(sheet, forResale: true),
        };

        var steps = new (string Id, string Title, string Glyph, Action<DiagnosticSection> Check)[]
        {
            ("system", "Windows", "", sec => CheckSystem(sec, sheet)),
            ("disks", "Disques", "", sec => CheckDisks(sec, sheet, sensors)),
            ("bsod", "Écrans bleus", "", CheckBlueScreens),
            ("events", "Journaux d'événements", "", CheckEvents),
            ("drivers", "Pilotes et périphériques", "", CheckDrivers),
            ("startup", "Démarrage", "", CheckStartup),
            ("security", "Sécurité", "", CheckSecurity),
            ("hardware", "Matériel", "", sec => CheckHardware(sec, sheet, sensors)),
        };

        for (int i = 0; i < steps.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (id, title, glyph, check) = steps[i];
            progress?.Report(new DiagnosticProgress(i * 100 / steps.Length, title));
            var section = new DiagnosticSection(id, title, glyph);
            await Task.Run(() => SafeRun(section, check), ct);
            report.Sections.Add(section);
        }

        report.FinishedAt = DateTime.Now;
        progress?.Report(new DiagnosticProgress(100, "Terminé"));
        AppLog.Info($"Diagnostic terminé : score {report.Score}, {report.Problems.Count} problème(s).");
        return report;
    }

    private static void SafeRun(DiagnosticSection section, Action<DiagnosticSection> check)
    {
        try
        {
            check(section);
        }
        catch (Exception ex)
        {
            section.Completed = false;
            section.Add(Severity.Info, "error", "Contrôle non effectué", ex.Message);
            AppLog.Warn($"Diagnostic « {section.Title} » en erreur", ex);
        }
    }

    // =====================================================================================
    // Windows : version, activation, redémarrage en attente, comptes
    // =====================================================================================

    private static void CheckSystem(DiagnosticSection sec, HardwareSheet sheet)
    {
        if (sheet.System is { } sys)
        {
            int.TryParse(sys.OsBuild.Split('.')[0], out var build);
            if (build is > 0 and < 22000)
            {
                sec.Add(Severity.Warning, "win10", "Windows 10 n'est plus mis à jour par Microsoft",
                    $"{sys.OsName} {sys.OsVersion} (build {sys.OsBuild}). Fin du support : 14 octobre 2025.",
                    "Passer à Windows 11 si le matériel le permet, sinon souscrire aux mises à jour de sécurité étendues (ESU).");
            }
            else
            {
                sec.Ok("version", $"{sys.OsName} {sys.OsVersion}", $"Build {sys.OsBuild}");
            }

            if (sys.InstallDate is { } inst)
                sec.Add(Severity.Info, "installdate", $"Installé le {inst:dd/MM/yyyy}", $"Il y a {(DateTime.Now - inst).Days} jours.");

            if (sys.LastBoot is { } boot)
            {
                var up = DateTime.Now - boot;
                if (up.TotalDays > 14)
                    sec.Add(Severity.Info, "uptime", $"Pas redémarré depuis {up.Days} jours",
                        "Le démarrage rapide de Windows ne remet pas tout à zéro.",
                        "Faire un vrai redémarrage (Redémarrer, pas Arrêter) de temps en temps.");
            }
        }

        // Activation (ApplicationID de Windows)
        var lic = Wmi.Query(Wmi.Cimv2,
            "SELECT Name, LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL");
        if (lic.Count > 0)
        {
            var status = lic.Max(l => l.Int("LicenseStatus"));
            if (status == 1) sec.Ok("activation", "Windows est activé");
            else sec.Add(Severity.Warning, "activation", "Windows n'est pas activé",
                $"État de licence : {status}.", "Activer Windows avec une clé valide (Paramètres → Activation).");
        }

        // Redémarrage en attente (mises à jour, composants)
        bool pending =
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") is not null
            || Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") is not null;
        if (pending)
            sec.Add(Severity.Warning, "reboot", "Redémarrage en attente",
                "Des mises à jour attendent un redémarrage pour se terminer.", "Redémarrer le PC.");

        // Compte Administrateur intégré activé (SID se terminant par -500)
        var users = Wmi.Query(Wmi.Cimv2, "SELECT Name, SID, Disabled FROM Win32_UserAccount WHERE LocalAccount=TRUE");
        var builtinAdmin = users.FirstOrDefault(u => u.Str("SID").EndsWith("-500", StringComparison.Ordinal));
        if (builtinAdmin is not null && builtinAdmin.Get("Disabled") is false)
            sec.Add(Severity.Warning, "builtinadmin", "Compte « Administrateur » intégré activé",
                "Ce compte caché a tous les droits et est une cible connue.", "Le désactiver si personne ne l'utilise.");
        var active = users.Count(u => u.Get("Disabled") is false);
        sec.Add(Severity.Info, "accounts", $"{active} compte(s) local(aux) actif(s)", $"Session en cours : {Environment.UserName}");
    }

    // =====================================================================================
    // Disques : état, SMART, usure, température, espace libre, Windows sur disque dur
    // =====================================================================================

    private static void CheckDisks(DiagnosticSection sec, HardwareSheet sheet, IReadOnlyList<SensorReading> sensors)
    {
        foreach (var d in sheet.Disks)
        {
            var label = $"{d.Model} ({Units.FormatDiskCapacity(d.SizeBytes)})";
            if (d.Health == "Défaillant")
                sec.Add(Severity.Critical, $"health.{d.SerialNumber}", $"Disque défaillant : {d.Model}",
                    "Windows signale ce disque comme défaillant.", "Sauvegarder immédiatement les données et remplacer le disque.");
            else if (d.Health == "Avertissement")
                sec.Add(Severity.Warning, $"health.{d.SerialNumber}", $"Disque à surveiller : {d.Model}",
                    "Windows signale un avertissement de santé.", "Sauvegarder les données et prévoir le remplacement.");

            // Windows installé sur un disque mécanique
            if (d.MediaType == "HDD" && d.Volumes.Any(v => v.Letter.Equals("C:", StringComparison.OrdinalIgnoreCase)))
                sec.Add(Severity.Warning, "hddsystem", "Windows est installé sur un disque dur mécanique",
                    label, "Passer à un SSD : le PC démarrera et répondra plusieurs fois plus vite.");

            foreach (var v in d.Volumes)
            {
                if (v.SizeBytes <= 0) continue;
                double pct = 100.0 * v.FreeBytes / v.SizeBytes;
                var detail = $"{Units.FormatBytes(v.FreeBytes)} libres sur {Units.FormatBytes(v.SizeBytes)} ({pct:0} %).";
                if (pct < 5 || v.FreeBytes < 5L << 30)
                    sec.Add(Severity.Critical, $"space.{v.Letter}", $"Disque {v.Letter} presque plein", detail,
                        "Libérer de l'espace (module Nettoyage) ou ajouter un disque.");
                else if (pct < 10 || v.FreeBytes < 15L << 30)
                    sec.Add(Severity.Warning, $"space.{v.Letter}", $"Peu d'espace libre sur {v.Letter}", detail,
                        "Libérer de l'espace (module Nettoyage).");
                else
                    sec.Ok($"space.{v.Letter}", $"Espace libre sur {v.Letter} : {pct:0} %", detail);
            }
        }

        // SMART « panne prévue » (disques SATA)
        foreach (var p in Wmi.Query(Wmi.RootWmi, "SELECT InstanceName, PredictFailure, Reason FROM MSStorageDriver_FailurePredictStatus"))
        {
            if (p.Get("PredictFailure") is true)
                sec.Add(Severity.Critical, "smartpredict", "Un disque annonce une panne prochaine (SMART)",
                    $"{p.Str("InstanceName")} — raison {p.Str("Reason")}.", "Sauvegarder immédiatement les données et remplacer le disque.");
        }

        // Usure, heures et température via les capteurs SMART/NVMe
        foreach (var disk in sensors.Where(r => r.Category == HardwareCategory.Storage).GroupBy(r => r.HardwareName))
        {
            double? life = disk.FirstOrDefault(r => r.Kind == SensorKind.Level && r.Name.Contains("Life", StringComparison.OrdinalIgnoreCase))?.Value;
            double? hours = disk.FirstOrDefault(r => r.Name.Contains("Power On Hours", StringComparison.OrdinalIgnoreCase))?.Value;
            double? temp = disk.Where(r => r.Kind == SensorKind.Temperature && !SensorText.IsLimit(r.Name)).Max(r => r.Value);
            double? spare = disk.FirstOrDefault(r => r.Name.Equals("Available Spare", StringComparison.OrdinalIgnoreCase))?.Value;

            var parts = new List<string>();
            if (life is double l) parts.Add($"durée de vie restante {l:0} %");
            if (hours is double h) parts.Add($"{h:N0} h d'utilisation".Replace(' ', ' '));
            if (temp is double t) parts.Add($"{t:0} °C");
            var detail = parts.Count > 0 ? string.Join(", ", parts) + "." : "";

            if (life is < 10 || spare is < 10)
                sec.Add(Severity.Critical, $"wear.{disk.Key}", $"SSD en fin de vie : {disk.Key}", detail,
                    "Sauvegarder les données et remplacer le SSD rapidement.");
            else if (life is < 30)
                sec.Add(Severity.Warning, $"wear.{disk.Key}", $"SSD usé : {disk.Key}", detail, "Prévoir le remplacement du SSD.");
            else if (detail.Length > 0)
                sec.Ok($"wear.{disk.Key}", $"{disk.Key} : en bon état", detail);

            if (temp is > 65)
                sec.Add(Severity.Warning, $"temp.{disk.Key}", $"{disk.Key} chauffe", $"{temp:0} °C au repos.",
                    "Améliorer la ventilation ou ajouter un dissipateur au SSD.");
        }
    }

    // =====================================================================================
    // Écrans bleus : minidumps + journal système (90 jours)
    // =====================================================================================

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex HexCode();

    private static void CheckBlueScreens(DiagnosticSection sec)
    {
        var found = new List<BlueScreen>();

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
        if (Directory.Exists(dir))
        {
            foreach (var file in new DirectoryInfo(dir).GetFiles("*.dmp").Where(f => f.LastWriteTime > DateTime.Now.AddDays(-90)))
            {
                try
                {
                    var buffer = new byte[0x80];
                    using var fs = file.OpenRead();
                    var read = fs.Read(buffer, 0, buffer.Length);
                    if (BugCheck.ParseHeader(buffer.AsSpan(0, read)) is { } h)
                        found.Add(new BlueScreen(file.LastWriteTime, h.Code, h.Parameters, file.Name));
                }
                catch (Exception ex) { AppLog.Warn($"Minidump illisible : {file.Name}", ex); }
            }
        }

        // Journal : événement 1001 "BugCheck" (complète les minidumps supprimés par le nettoyage)
        var events = EventLogs.Query("System",
            $"{EventLogs.Provider("Microsoft-Windows-WER-SystemErrorReporting")} and EventID=1001", 90, 50, withMessage: true);
        foreach (var e in events)
        {
            if (found.Any(b => Math.Abs((b.When - e.When).TotalMinutes) < 10)) continue;
            var m = HexCode().Match(e.Message);
            if (m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, null, out var code))
                found.Add(new BlueScreen(e.When, code, new ulong[4], "Journal système"));
        }

        if (found.Count == 0)
        {
            sec.Ok("none", "Aucun écran bleu depuis 90 jours");
            return;
        }

        foreach (var group in found.GroupBy(b => b.Code).OrderByDescending(g => g.Count()))
        {
            var first = group.First();
            var dates = string.Join(", ", group.OrderByDescending(b => b.When).Take(5).Select(b => b.When.ToString("dd/MM/yyyy HH:mm", Fr)));
            var recent = group.Count(b => b.When > DateTime.Now.AddDays(-30));
            var severity = BugCheck.IsHardwareRelated(group.Key) || recent >= 3 ? Severity.Critical : Severity.Warning;
            sec.Add(severity, $"code.{first.CodeHex}",
                $"Écran bleu {first.Name} ({group.Count()} fois)",
                $"Code {first.CodeHex}. Dates : {dates}.",
                first.Hint);
        }
    }

    // =====================================================================================
    // Journaux : arrêts brutaux, erreurs matérielles (WHEA), erreurs disque (30 jours)
    // =====================================================================================

    private static void CheckEvents(DiagnosticSection sec)
    {
        const int days = 30;

        var kp41 = EventLogs.Query("System", $"{EventLogs.Provider("Microsoft-Windows-Kernel-Power")} and EventID=41", days);
        if (kp41.Count >= 5)
            sec.Add(Severity.Critical, "kp41", $"{kp41.Count} arrêts brutaux en {days} jours",
                $"Dernier : {kp41[0].When:dd/MM/yyyy HH:mm}. Le PC s'est éteint sans arrêt normal (coupure, plantage, surchauffe ou alimentation).",
                "Vérifier l'alimentation, les températures et lancer un stress test.");
        else if (kp41.Count > 0)
            sec.Add(Severity.Warning, "kp41", $"{kp41.Count} arrêt(s) brutal(aux) en {days} jours",
                $"Dernier : {kp41[0].When:dd/MM/yyyy HH:mm}. Peut venir d'une coupure de courant ou d'un appui long sur le bouton.",
                "Si le client ne l'explique pas : vérifier alimentation et températures.");
        else
            sec.Ok("kp41", "Aucun arrêt brutal");

        var whea = EventLogs.Query("System", EventLogs.Provider("Microsoft-Windows-WHEA-Logger"), days);
        var wheaErrors = whea.Where(e => e.Level is "Erreur" or "Critique").ToList();
        if (wheaErrors.Count > 0)
            sec.Add(Severity.Critical, "whea", $"{wheaErrors.Count} erreur(s) matérielle(s) WHEA",
                $"Dernière : {wheaErrors[0].When:dd/MM/yyyy HH:mm} (événement {wheaErrors[0].Id}).",
                "Erreur signalée par le processeur, la RAM ou le bus PCIe : retirer tout surcadençage, tester la RAM et lancer un stress test.");
        else if (whea.Count > 0)
            sec.Add(Severity.Warning, "whea", $"{whea.Count} avertissement(s) matériel(s) WHEA corrigé(s)",
                $"Dernier : {whea[0].When:dd/MM/yyyy HH:mm} (événement {whea[0].Id}).",
                "Erreurs corrigées automatiquement (souvent PCIe) : surveiller, mettre à jour le BIOS.");
        else
            sec.Ok("whea", "Aucune erreur matérielle signalée");

        var diskErrors = EventLogs.Query("System",
            $"(({EventLogs.Provider("disk")} and {EventLogs.Ids(7, 11, 51, 153)}) or ({EventLogs.Provider("Ntfs")} and EventID=55) or ({EventLogs.Provider("stornvme")} and {EventLogs.Ids(11, 129)}))",
            days);
        if (diskErrors.Count > 0)
            sec.Add(diskErrors.Count >= 10 ? Severity.Critical : Severity.Warning, "disk",
                $"{diskErrors.Count} erreur(s) de disque dans le journal",
                $"Dernière : {diskErrors[0].When:dd/MM/yyyy HH:mm} ({diskErrors[0].Provider} {diskErrors[0].Id}).",
                "Vérifier le câble et le disque (SMART), sauvegarder les données.");
        else
            sec.Ok("disk", "Aucune erreur de disque");

        // Vue d'ensemble : erreurs et critiques des 7 derniers jours
        var recent = EventLogs.Query("System", EventLogs.Levels(1, 2), 7, 500)
            .Concat(EventLogs.Query("Application", EventLogs.Levels(1, 2), 7, 500))
            .ToList();
        if (recent.Count > 0)
        {
            var top = recent.GroupBy(e => e.Provider).OrderByDescending(g => g.Count()).Take(5)
                .Select(g => $"{g.Key} ({g.Count()})");
            sec.Add(Severity.Info, "recent", $"{recent.Count} erreur(s) dans les journaux sur 7 jours",
                "Sources principales : " + string.Join(", ", top) + ".");
        }
    }

    // =====================================================================================
    // Pilotes : périphériques en erreur ou sans pilote
    // =====================================================================================

    private static string DeviceProblem(int code) => code switch
    {
        1 or 18 or 28 => "pilote absent",
        3 => "pilote endommagé ou mémoire insuffisante",
        10 => "le périphérique ne peut pas démarrer",
        12 => "ressources insuffisantes",
        14 => "redémarrage nécessaire",
        19 => "configuration du registre endommagée",
        21 or 24 => "périphérique absent ou mal installé",
        31 => "pilote incompatible",
        39 => "pilote endommagé ou manquant",
        43 => "le périphérique a signalé un problème",
        48 => "pilote bloqué (incompatible avec Windows)",
        52 => "signature du pilote invalide",
        _ => $"erreur {code}",
    };

    private static void CheckDrivers(DiagnosticSection sec)
    {
        var devices = Wmi.Query(Wmi.Cimv2, "SELECT Name, ConfigManagerErrorCode, PNPClass, DeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
        int problems = 0;
        foreach (var d in devices)
        {
            var code = d.Int("ConfigManagerErrorCode");
            var name = d.Str("Name");
            if (string.IsNullOrWhiteSpace(name)) name = d.Str("DeviceID");
            if (code == 45) continue; // périphérique débranché : normal
            if (code == 22)
            {
                sec.Add(Severity.Info, $"disabled.{name}", $"Périphérique désactivé : {name}", "Désactivé volontairement dans le Gestionnaire de périphériques.");
                continue;
            }
            problems++;
            sec.Add(Severity.Warning, $"device.{name}", $"{name} : {DeviceProblem(code)}",
                $"Classe {d.Str("PNPClass")}, code {code}.",
                code is 1 or 18 or 28 or 39
                    ? "Installer le pilote (Windows Update, site du fabricant ou du PC)."
                    : "Mettre à jour ou réinstaller le pilote ; vérifier le branchement.");
        }
        if (problems == 0) sec.Ok("devices", "Tous les périphériques fonctionnent");

        // Pilote graphique ancien
        foreach (var g in Wmi.Query(Wmi.Cimv2, "SELECT DeviceName, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver WHERE DeviceClass='DISPLAY'"))
        {
            if (g.Date("DriverDate") is { } date && date < DateTime.Now.AddYears(-1)
                && !g.Str("DriverProviderName").Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                sec.Add(Severity.Info, $"gpu.{g.Str("DeviceName")}", $"Pilote graphique ancien : {g.Str("DeviceName")}",
                    $"Version {g.Str("DriverVersion")} du {date:dd/MM/yyyy}.", "Installer le dernier pilote du fabricant (AMD, NVIDIA, Intel).");
        }
    }

    // =====================================================================================
    // Démarrage : programmes, services tiers, tâches planifiées suspectes
    // =====================================================================================

    private static void CheckStartup(DiagnosticSection sec)
    {
        var entries = StartupInventory.List();
        var enabled = entries.Where(e => e.Enabled).ToList();
        var names = string.Join(", ", enabled.Select(e => e.Name).Take(25));
        if (enabled.Count > 15)
            sec.Add(Severity.Warning, "count", $"{enabled.Count} programmes se lancent au démarrage",
                names, "Désactiver les programmes inutiles au démarrage (module Nettoyage).");
        else
            sec.Ok("count", $"{enabled.Count} programme(s) au démarrage", names);

        var services = Wmi.Query(Wmi.Cimv2, "SELECT Name, DisplayName, PathName FROM Win32_Service WHERE StartMode='Auto'")
            .Where(s => !s.Str("PathName").Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase))
            .ToList();
        sec.Add(Severity.Info, "services", $"{services.Count} service(s) tiers démarrent automatiquement",
            string.Join(", ", services.Select(s => s.Str("DisplayName")).Take(25)));

        foreach (var task in ScheduledTasks.FindSuspicious())
            sec.Add(Severity.Warning, $"task.{task.Path}", $"Tâche planifiée suspecte : {task.Path}",
                $"Lance : {task.Command}", "Vérifier cette tâche (module Anti-adware) et la supprimer si elle est inconnue.");
    }

    // =====================================================================================
    // Sécurité : antivirus, pare-feu, mises à jour, UAC
    // =====================================================================================

    private static void CheckSecurity(DiagnosticSection sec)
    {
        // Antivirus déclarés au Centre de sécurité
        var avs = Wmi.Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct")
            .Select(a => (Name: a.Str("displayName"), State: (int)a.Long("productState")))
            .ToList();
        var activeAv = avs.Where(a => ((a.State >> 12) & 0xF) == 1).ToList();
        var outdated = activeAv.Where(a => ((a.State >> 4) & 0xF) != 0).ToList();

        var defender = Wmi.Query(@"root\Microsoft\Windows\Defender",
            "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus").FirstOrDefault();

        if (activeAv.Count == 0)
            sec.Add(Severity.Critical, "av", "Aucun antivirus actif",
                avs.Count > 0 ? "Installés mais inactifs : " + string.Join(", ", avs.Select(a => a.Name)) : "Aucun antivirus déclaré.",
                "Réactiver Microsoft Defender ou l'antivirus installé.");
        else
            sec.Ok("av", "Antivirus actif : " + string.Join(", ", activeAv.Select(a => a.Name)));

        if (outdated.Count > 0)
            sec.Add(Severity.Warning, "avupdate", "Antivirus pas à jour",
                string.Join(", ", outdated.Select(a => a.Name)), "Mettre à jour les définitions de l'antivirus.");

        if (defender is not null && activeAv.Any(a => a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase)))
        {
            if (defender.Get("RealTimeProtectionEnabled") is false)
                sec.Add(Severity.Critical, "realtime", "Protection en temps réel de Defender désactivée", "",
                    "La réactiver dans Sécurité Windows.");
            var age = defender.Long("AntivirusSignatureAge");
            if (age > 7)
                sec.Add(Severity.Warning, "sigage", $"Définitions de Defender vieilles de {age} jours", "", "Lancer Windows Update.");
        }

        // Pare-feu (paramètres locaux ; une stratégie de groupe peut les remplacer)
        var profiles = new[] { ("DomainProfile", "domaine"), ("StandardProfile", "privé"), ("PublicProfile", "public") };
        var off = new List<string>();
        foreach (var (key, label) in profiles)
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{key}");
            if (k?.GetValue("EnableFirewall") is int v && v == 0) off.Add(label);
        }
        if (off.Contains("public") || off.Contains("privé"))
            sec.Add(Severity.Critical, "firewall", "Pare-feu Windows désactivé (" + string.Join(", ", off) + ")", "",
                "Réactiver le pare-feu (sauf si un autre pare-feu le remplace).");
        else
            sec.Ok("firewall", "Pare-feu Windows actif");

        // Mises à jour : date de la dernière installée
        var hotfixes = Wmi.Query(Wmi.Cimv2, "SELECT HotFixID, InstalledOn FROM Win32_QuickFixEngineering")
            .Select(h => DiagnosticRules.ParseHotfixDate(h.Str("InstalledOn")))
            .Where(d => d is not null)
            .Select(d => d!.Value)
            .ToList();
        if (hotfixes.Count > 0)
        {
            var last = hotfixes.Max();
            var days = (DateTime.Now - last).Days;
            if (days > 90)
                sec.Add(Severity.Critical, "updates", $"Aucune mise à jour depuis {days} jours", $"Dernière : {last:dd/MM/yyyy}.",
                    "Lancer Windows Update et vérifier qu'il n'est pas bloqué.");
            else if (days > 45)
                sec.Add(Severity.Warning, "updates", $"Dernière mise à jour il y a {days} jours", $"Le {last:dd/MM/yyyy}.", "Lancer Windows Update.");
            else
                sec.Ok("updates", $"Mises à jour récentes (le {last:dd/MM/yyyy})");
        }

        var wu = Wmi.Query(Wmi.Cimv2, "SELECT StartMode FROM Win32_Service WHERE Name='wuauserv'").FirstOrDefault();
        if (wu?.Str("StartMode") == "Disabled")
            sec.Add(Severity.Critical, "wuservice", "Le service Windows Update est désactivé", "",
                "Le réactiver : le PC ne reçoit plus de correctifs de sécurité.");

        using var pol = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
        if (pol?.GetValue("EnableLUA") is int lua && lua == 0)
            sec.Add(Severity.Warning, "uac", "Contrôle de compte d'utilisateur (UAC) désactivé", "",
                "Le réactiver : sans lui, n'importe quel programme a tous les droits.");
    }

    // =====================================================================================
    // Matériel : mémoire (XMP, quantité, simple canal), températures au repos, batterie
    // =====================================================================================

    private static void CheckHardware(DiagnosticSection sec, HardwareSheet sheet, IReadOnlyList<SensorReading> sensors)
    {
        var mem = sheet.Memory;
        if (mem.Count > 0)
        {
            var total = sheet.TotalMemoryBytes;
            if (total < 8L << 30)
                sec.Add(Severity.Warning, "ramsize", $"Mémoire vive faible : {Units.FormatBytes(total)}",
                    "Windows 11 a besoin de 8 Go pour être à l'aise.", "Ajouter de la mémoire (16 Go conseillés).");
            else
                sec.Ok("ramsize", $"Mémoire vive : {Units.FormatBytes(total)}");

            var first = mem[0];
            var configured = mem.Where(m => m.ConfiguredSpeedMts > 0).Select(m => m.ConfiguredSpeedMts).DefaultIfEmpty(first.SpeedMts).Min();
            var rated = mem.Select(m => MemorySpeed.RatedFromPartNumber(m.PartNumber)).Where(r => r is not null).Select(r => r!.Value).DefaultIfEmpty(0).Min();
            if (MemorySpeed.IsUnderRated(configured, rated))
                sec.Add(Severity.Warning, "xmp", $"La mémoire tourne à {configured} MT/s au lieu de {rated} MT/s",
                    $"Barrettes {first.PartNumber} prévues pour {rated} MT/s : le profil XMP / EXPO n'est pas activé dans le BIOS.",
                    "Activer le profil XMP (Intel), EXPO ou DOCP / A-XMP (AMD) dans le BIOS : gain de performances gratuit.");

            if (mem.Count == 1 && sheet.Batteries.Count == 0)
                sec.Add(Severity.Info, "singlechannel", "Mémoire en simple canal (1 barrette)",
                    "", "Ajouter une 2e barrette identique double la bande passante mémoire.");

            if (mem.Select(m => m.PartNumber).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                sec.Add(Severity.Info, "mixedram", "Barrettes de modèles différents",
                    string.Join(", ", mem.Select(m => m.PartNumber).Distinct()), "Peut limiter la vitesse ou causer des instabilités.");
        }

        // Températures au repos
        var cpu = SensorSummary.CpuTemperature(sensors);
        if (cpu?.Value is double ct)
        {
            if (ct >= 80) sec.Add(Severity.Critical, "cputemp", $"Le processeur chauffe au repos : {ct:0} °C", "",
                "Nettoyer la poussière, vérifier le ventilateur et refaire la pâte thermique.");
            else if (ct >= 70) sec.Add(Severity.Warning, "cputemp", $"Processeur chaud au repos : {ct:0} °C", "",
                "Nettoyer la poussière et vérifier le refroidissement.");
            else sec.Ok("cputemp", $"Température du processeur : {ct:0} °C");
        }
        else
        {
            sec.Add(Severity.Info, "cputemp", "Température du processeur non disponible", "Pilote de capteurs non chargé.");
        }

        var gpu = SensorSummary.GpuTemperature(sensors);
        if (gpu?.Value is double gt)
        {
            if (gt >= 80) sec.Add(Severity.Warning, "gputemp", $"Carte graphique chaude au repos : {gt:0} °C", "",
                "Nettoyer les ventilateurs de la carte graphique.");
            else sec.Ok("gputemp", $"Température de la carte graphique : {gt:0} °C");
        }

        foreach (var bat in sheet.Batteries)
        {
            if (bat.WearPercent is not double w) continue;
            var detail = $"Capacité : {bat.FullChargeCapacityMwh / 1000.0:0.0} Wh sur {bat.DesignCapacityMwh / 1000.0:0.0} Wh d'origine"
                         + (bat.CycleCount is int c ? $", {c} cycles." : ".");
            if (w >= 60) sec.Add(Severity.Critical, "battery", $"Batterie très usée ({w:0} %)", detail, "Remplacer la batterie.");
            else if (w >= 40) sec.Add(Severity.Warning, "battery", $"Batterie usée ({w:0} %)", detail, "Prévoir le remplacement de la batterie.");
            else sec.Ok("battery", $"Batterie en bon état (usure {w:0} %)", detail);
        }
    }
}
