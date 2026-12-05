using System.Text.RegularExpressions;

namespace Medgeek.Core.Hardware;

/// <summary>Nettoyage des noms de fabricants et de modèles pour un affichage lisible.</summary>
public static partial class HardwareNames
{
    // Raisons sociales longues → nom commercial
    private static readonly (string Contains, string Short)[] Vendors =
    [
        ("Micro-Star", "MSI"),
        ("ASUSTeK", "ASUS"),
        ("Gigabyte", "Gigabyte"),
        ("ASRock", "ASRock"),
        ("American Megatrends", "AMI"),
        ("Hewlett-Packard", "HP"),
        ("Dell Inc", "Dell"),
        ("LENOVO", "Lenovo"),
        ("Acer", "Acer"),
        ("Intel Corporation", "Intel"),
        ("Phoenix Technologies", "Phoenix"),
        ("Insyde", "Insyde"),
    ];

    /// <summary>"Micro-Star International Co., Ltd." → "MSI". Inchangé si inconnu.</summary>
    public static string ShortVendor(string? vendor)
    {
        var v = vendor?.Trim() ?? "";
        foreach (var (contains, shortName) in Vendors)
            if (v.Contains(contains, StringComparison.OrdinalIgnoreCase)) return shortName;
        return v;
    }

    // Modèles "génériques" renvoyés par les PC montés (la carte mère est plus parlante)
    [GeneratedRegex(@"^(MS-\w+|System Product Name|To Be Filled.*|Default string|Not Applicable|System Version|Standard PC.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericModel();

    /// <summary>
    /// Titre de la machine : modèle du fabricant pour un PC de marque,
    /// carte mère pour un PC monté ("MSI MPG B550 GAMING PLUS").
    /// </summary>
    public static string MachineTitle(SystemInfo? system, BoardInfo? board)
    {
        var model = system?.Model?.Trim() ?? "";
        var vendor = ShortVendor(system?.Manufacturer);
        bool generic = model.Length == 0 || GenericModel().IsMatch(model)
                       || vendor.Contains("To Be Filled", StringComparison.OrdinalIgnoreCase);

        if (generic && board is not null && !string.IsNullOrWhiteSpace(board.Product))
            return SpecSheetFormatter.Join(ShortVendor(board.Manufacturer), CleanBoardProduct(board.Product));

        return SpecSheetFormatter.Join(vendor, model);
    }

    /// <summary>"MPG B550 GAMING PLUS (MS-7C56)" → "MPG B550 GAMING PLUS".</summary>
    public static string CleanBoardProduct(string product) =>
        BoardSuffix().Replace(product.Trim(), "").Trim();

    [GeneratedRegex(@"\s*\(MS-\w+\)$")]
    private static partial Regex BoardSuffix();

    // Préfixes de références de barrettes mémoire → fabricant
    private static readonly (string Prefix, string Vendor)[] MemoryPrefixes =
    [
        ("CMK", "Corsair"), ("CMT", "Corsair"), ("CMW", "Corsair"), ("CMH", "Corsair"), ("CMN", "Corsair"),
        ("CMG", "Corsair"), ("CMD", "Corsair"), ("CMSX", "Corsair"), ("CMSO", "Corsair"), ("CMR", "Corsair"),
        ("F4-", "G.Skill"), ("F5-", "G.Skill"), ("F3-", "G.Skill"),
        ("KF", "Kingston"), ("KHX", "Kingston"), ("KVR", "Kingston"), ("KCP", "Kingston"), ("KSM", "Kingston"),
        ("BLS", "Crucial"), ("BL", "Crucial"), ("CT", "Crucial"),
        ("HMA", "SK hynix"), ("HMT", "SK hynix"), ("HMCG", "SK hynix"),
        ("M378", "Samsung"), ("M471", "Samsung"), ("M391", "Samsung"), ("M393", "Samsung"), ("M425", "Samsung"),
        ("TF", "TeamGroup"), ("TLZ", "TeamGroup"), ("TED", "TeamGroup"),
        ("PSD", "Patriot"), ("PVS", "Patriot"), ("PV", "Patriot"),
        ("AX4U", "ADATA"), ("AD4", "ADATA"), ("AD5", "ADATA"),
        ("MTA", "Micron"),
    ];

    /// <summary>
    /// Fabricant d'une barrette : celui rapporté par le BIOS, sinon déduit de la référence
    /// (beaucoup de BIOS renvoient "Unknown" ou un code JEDEC brut).
    /// </summary>
    public static string MemoryVendor(string? reported, string? partNumber)
    {
        var r = reported?.Trim() ?? "";
        bool useless = r.Length == 0 || r.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                       || r.All(c => char.IsDigit(c) || (c >= 'A' && c <= 'F'));
        if (!useless) return r;

        var p = partNumber?.Trim().ToUpperInvariant() ?? "";
        foreach (var (prefix, vendor) in MemoryPrefixes.OrderByDescending(x => x.Prefix.Length))
            if (p.StartsWith(prefix, StringComparison.Ordinal)) return vendor;
        return r.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? "" : r;
    }

    /// <summary>Libellé d'emplacement mémoire, en évitant les doublons ("DIMM 1" partout sur certaines cartes AMD).</summary>
    public static string MemorySlot(string? deviceLocator, string? bankLabel)
    {
        var d = deviceLocator?.Trim() ?? "";
        var b = bankLabel?.Trim() ?? "";
        if (d.Length == 0) return b;
        if (b.Length == 0 || d.Contains(b, StringComparison.OrdinalIgnoreCase)) return d;
        return $"{d} ({b})";
    }
}
