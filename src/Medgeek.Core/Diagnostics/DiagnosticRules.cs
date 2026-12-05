using System.Globalization;

namespace Medgeek.Core.Diagnostics;

/// <summary>Résultat de SFC /scannow.</summary>
public enum SfcResult { Unknown, Clean, Repaired, NotRepaired }

/// <summary>Règles d'interprétation pures (testables sans Windows).</summary>
public static class DiagnosticRules
{
    /// <summary>Interprète la conclusion de SFC (Windows en français ou en anglais).</summary>
    public static SfcResult ClassifySfc(string output)
    {
        var o = (output ?? "").Replace('’', '\'').ToLowerInvariant();
        if (o.Contains("n'a pas pu en réparer") || o.Contains("unable to fix"))
            return SfcResult.NotRepaired;
        if (o.Contains("les a réparés") || o.Contains("successfully repaired"))
            return SfcResult.Repaired;
        if (o.Contains("aucune violation") || o.Contains("did not find any integrity violations"))
            return SfcResult.Clean;
        return SfcResult.Unknown;
    }

    private static readonly string[] SuspiciousMarkers =
    [
        @"\temp\", "mshta", "wscript", "cscript", ".vbs", ".js ", ".hta",
        "-enc ", "-encodedcommand", "downloadstring", "invoke-expression", "iex(", "-w hidden", "-windowstyle hidden",
    ];

    /// <summary>
    /// Commande de tâche planifiée suspecte : script lancé par un hôte de scripts, PowerShell caché
    /// ou encodé, exécutable dans un dossier temporaire. Les mises à jour légitimes dans AppData
    /// (Discord, Teams…) ne sont volontairement pas visées.
    /// </summary>
    public static bool IsSuspiciousCommand(string command)
    {
        var c = (command ?? "").ToLowerInvariant() + " ";
        return SuspiciousMarkers.Any(c.Contains);
    }

    /// <summary>Date d'installation d'un correctif (Win32_QuickFixEngineering.InstalledOn).</summary>
    public static DateTime? ParseHotfixDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string[] formats = ["M/d/yyyy", "MM/dd/yyyy", "yyyyMMdd", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(s.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        // Certains PC renvoient une valeur hexadécimale (FILETIME)
        if (long.TryParse(s.Trim(), NumberStyles.HexNumber, null, out var ft) && ft > 0)
        {
            try { return DateTime.FromFileTime(ft); } catch { return null; }
        }
        return null;
    }

    /// <summary>
    /// État dans StartupApproved (Gestionnaire des tâches) : premier octet pair = activé, impair = désactivé.
    /// Absence de valeur = activé.
    /// </summary>
    public static bool IsStartupEnabled(byte[]? approvedValue) =>
        approvedValue is not { Length: > 0 } || (approvedValue[0] & 1) == 0;
}
