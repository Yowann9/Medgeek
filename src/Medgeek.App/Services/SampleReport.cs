using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Settings;
using Medgeek.Reporting;

namespace Medgeek.App.Services;

/// <summary>Rapport fictif, pour vérifier la mise en page du PDF sans PC client.</summary>
public static class SampleReport
{
    public static void Write(string path)
    {
        var r = new DiagnosticReport
        {
            ClientName = "Mme Exemple",
            MachineTitle = "MSI MPG B550 GAMING PLUS",
            ComputerName = "PC-EXEMPLE",
            WindowsVersion = "Windows 11 Professionnel 24H2 (build 26100.2605)",
            HardwareSummary = "Ordinateur : MSI MPG B550 GAMING PLUS\nProcesseur : AMD Ryzen 9 5900X (12 cœurs / 24 threads)\n" +
                              "Mémoire vive : 32 Go DDR4 2133 MT/s (2 × 16 Go)\nCarte graphique : AMD Radeon RX 9070 XT (15,9 Go)\n" +
                              "Stockage : Samsung SSD 980 PRO 1TB 931,5 Go — SSD NVMe",
        };
        var sys = new DiagnosticSection("system", "Windows", "");
        sys.Ok("version", "Windows 11 Professionnel 24H2", "Build 26100.2605");
        sys.Ok("activation", "Windows est activé");
        sys.Add(Severity.Warning, "reboot", "Redémarrage en attente", "Des mises à jour attendent un redémarrage.", "Redémarrer le PC.");
        var disks = new DiagnosticSection("disks", "Disques", "");
        disks.Ok("wear", "Samsung 980 PRO : en bon état", "durée de vie restante 85 %, 11 875 h d'utilisation, 45 °C.");
        disks.Add(Severity.Critical, "space", "Disque C: presque plein", "4,2 Go libres sur 476 Go (1 %).", "Libérer de l'espace (module Nettoyage).");
        var bsod = new DiagnosticSection("bsod", "Écrans bleus", "");
        bsod.Add(Severity.Critical, "code", "Écran bleu WHEA_UNCORRECTABLE_ERROR (3 fois)", "Code 0x00000124. Dates : 01/12/2026 21:14, 28/11/2026 19:02.",
            "Erreur matérielle : processeur, RAM, alimentation ou surcadençage.");
        var hw = new DiagnosticSection("hardware", "Matériel", "");
        hw.Add(Severity.Warning, "xmp", "La mémoire tourne à 2133 MT/s au lieu de 3200 MT/s",
            "Barrettes CMT64GX4M4C3200C16 prévues pour 3200 MT/s : le profil XMP / EXPO n'est pas activé dans le BIOS.",
            "Activer le profil XMP (Intel), EXPO ou DOCP / A-XMP (AMD) dans le BIOS : gain de performances gratuit.");
        hw.Ok("cputemp", "Température du processeur : 50 °C");
        r.Sections.AddRange([sys, disks, bsod, hw]);
        r.FinishedAt = DateTime.Now;

        var company = new CompanyInfo { Name = "CLIC 58", Phone = "06 00 00 00 00", Email = "contact@exemple.fr" };
        DiagnosticPdf.Generate(r, company, null, path);
    }
}
