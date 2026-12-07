using System.Globalization;
using System.Text;
using Medgeek.Core.Formatting;

namespace Medgeek.Core.Hardware;

/// <summary>
/// Produit une fiche texte propre, à coller dans un devis ou une annonce de revente.
/// </summary>
public static class SpecSheetFormatter
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    /// <param name="sheet">Fiche à formater.</param>
    /// <param name="forResale">Si vrai, masque les infos sensibles (numéros de série, nom du PC).</param>
    public static string Format(HardwareSheet sheet, bool forResale = false)
    {
        var sb = new StringBuilder();

        if (sheet.System is { } sys)
        {
            var model = HardwareNames.MachineTitle(sys, sheet.Board);
            if (!string.IsNullOrWhiteSpace(model)) Line(sb, "Ordinateur", model);
            if (!forResale && !string.IsNullOrWhiteSpace(sys.ComputerName)) Line(sb, "Nom du PC", sys.ComputerName);
            Line(sb, "Système", $"{sys.OsName} {sys.OsVersion} (build {sys.OsBuild})".Trim());
        }

        foreach (var cpu in sheet.Cpus)
        {
            var clocks = cpu.MaxClockMhz > 0 ? string.Create(Fr, $", {cpu.MaxClockMhz / 1000.0:0.0#} GHz") : "";
            Line(sb, "Processeur", $"{cpu.Name} ({cpu.Cores} cœurs / {cpu.Threads} threads{clocks})");
        }

        if (sheet.Board is { } b)
        {
            Line(sb, "Carte mère", Join(HardwareNames.ShortVendor(b.Manufacturer), HardwareNames.CleanBoardProduct(b.Product)));
            var biosDate = b.BiosDate is { } d ? $" du {d:dd/MM/yyyy}" : "";
            Line(sb, "BIOS", $"{Join(HardwareNames.ShortVendor(b.BiosVendor), b.BiosVersion)}{biosDate}");
        }

        if (sheet.Memory.Count > 0)
        {
            var first = sheet.Memory[0];
            var speed = first.ConfiguredSpeedMts > 0 ? first.ConfiguredSpeedMts : first.SpeedMts;
            var sameKind = sheet.Memory.All(m => m.CapacityBytes == first.CapacityBytes);
            var layout = sameKind
                ? $"{sheet.Memory.Count} × {Units.FormatBytes(first.CapacityBytes)}"
                : string.Join(" + ", sheet.Memory.Select(m => Units.FormatBytes(m.CapacityBytes)));
            var type = string.IsNullOrWhiteSpace(first.MemoryType) ? "" : $" {first.MemoryType}";
            var mts = speed > 0 ? $" {speed} MT/s" : "";
            Line(sb, "Mémoire vive", $"{Units.FormatBytes(sheet.TotalMemoryBytes)}{type}{mts} ({layout})");
        }

        foreach (var gpu in sheet.Gpus)
        {
            var vram = gpu.VramBytes is > 0 ? $" ({Units.FormatBytes(gpu.VramBytes.Value)})" : "";
            Line(sb, "Carte graphique", $"{gpu.Name}{vram}");
        }

        foreach (var disk in sheet.Disks)
        {
            var kind = string.Join(" ", new[] { disk.MediaType, disk.BusType }.Where(s => !string.IsNullOrWhiteSpace(s) && s != "Inconnu"));
            var label = string.IsNullOrWhiteSpace(kind) ? "" : $" — {kind}";
            // Capacité « fabricant » (1 To) sauf si le modèle l'indique déjà (« Samsung SSD 980 PRO 1TB »)
            var capacity = Units.FormatDiskCapacity(disk.SizeBytes);
            var modelHasSize = System.Text.RegularExpressions.Regex.IsMatch(disk.Model, @"\d+\s?(TB|GB|To|Go)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Line(sb, "Stockage", modelHasSize ? $"{disk.Model}{label}" : $"{disk.Model} {capacity}{label}");
        }

        foreach (var mon in sheet.Monitors)
            Line(sb, "Écran", Join(mon.Manufacturer, mon.Name));

        foreach (var net in sheet.Network)
            Line(sb, "Réseau", net.Name);

        foreach (var a in sheet.Audio)
            Line(sb, "Audio", a.Name);

        foreach (var bat in sheet.Batteries)
        {
            var wear = bat.WearPercent is double w ? string.Create(Fr, $" — usure {w:0} %") : "";
            Line(sb, "Batterie", $"{bat.Name}{wear}");
        }

        if (!string.IsNullOrWhiteSpace(sheet.PowerSupply))
            Line(sb, "Alimentation", sheet.PowerSupply);

        return sb.ToString().TrimEnd();
    }

    private static void Line(StringBuilder sb, string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        sb.Append(label).Append(" : ").AppendLine(value.Trim());
    }

    /// <summary>Concatène en évitant les doublons ("ASUS" + "ASUS PRIME B550" → "ASUS PRIME B550").</summary>
    public static string Join(string? a, string? b)
    {
        a = a?.Trim() ?? "";
        b = b?.Trim() ?? "";
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        if (b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) return b;
        return $"{a} {b}";
    }
}
