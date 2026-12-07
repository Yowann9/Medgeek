using System.Text.RegularExpressions;

namespace Medgeek.Core.Maintenance;

/// <summary>Niveau de risque d'une action, affiché à côté de chaque option.</summary>
public enum RiskLevel
{
    /// <summary>Sans danger.</summary>
    Faible,
    /// <summary>À vérifier avec le client (ex. vider la corbeille).</summary>
    Moyen,
    /// <summary>Irréversible ou impactant (ex. supprimer Windows.old).</summary>
    Eleve,
}

/// <summary>Règles pures pour le nettoyage et la désinstallation (testables sans Windows).</summary>
public static partial class MaintenanceRules
{
    /// <summary>
    /// Sépare l'exécutable et les arguments d'une ligne de commande Windows, y compris quand
    /// le chemin contient des espaces sans guillemets (cas fréquent dans UninstallString).
    /// </summary>
    public static (string Exe, string Args) SplitCommand(string? command)
    {
        var c = (command ?? "").Trim();
        if (c.Length == 0) return ("", "");

        if (c[0] == '"')
        {
            var end = c.IndexOf('"', 1);
            if (end < 0) return (c.Trim('"'), "");
            return (c[1..end], c[(end + 1)..].Trim());
        }

        // Chemin non entouré de guillemets : on coupe après la première extension exécutable
        var m = ExeExtension().Match(c);
        if (m.Success)
        {
            var cut = m.Index + m.Length;
            return (c[..cut], c[cut..].Trim());
        }

        var space = c.IndexOf(' ');
        return space < 0 ? (c, "") : (c[..space], c[(space + 1)..].Trim());
    }

    [GeneratedRegex(@"\.(exe|cmd|bat|com)(?=\s|$|,)", RegexOptions.IgnoreCase)]
    private static partial Regex ExeExtension();

    /// <summary>Code produit MSI ({GUID}) présent dans une commande ou un nom de clé.</summary>
    public static string? MsiProductCode(string? text)
    {
        var m = Guid().Match(text ?? "");
        return m.Success ? m.Value : null;
    }

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex Guid();

    /// <summary>
    /// Valeur StartupApproved (format du Gestionnaire des tâches) : 12 octets,
    /// premier octet 02 = activé, 03 = désactivé, puis la date de désactivation (FILETIME).
    /// </summary>
    public static byte[] StartupApprovedValue(bool enabled, DateTime nowUtc)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
            BitConverter.GetBytes(nowUtc.ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }

    /// <summary>Fichier ou dossier à ne jamais toucher, quelle que soit la catégorie.</summary>
    public static bool IsProtectedPath(string path)
    {
        var p = path.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
        string[] forbidden =
        [
            @"c:", @"c:\windows", @"c:\windows\system32", @"c:\windows\syswow64", @"c:\program files",
            @"c:\program files (x86)", @"c:\users", @"c:\programdata",
        ];
        return forbidden.Contains(p) || p.EndsWith(@"\documents") || p.EndsWith(@"\desktop") || p.EndsWith(@"\bureau");
    }
}
