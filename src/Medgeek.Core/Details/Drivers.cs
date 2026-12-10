namespace Medgeek.Core.Details;

/// <summary>Mise à jour de pilote proposée par Windows Update (catalogue officiel Microsoft des fabricants).</summary>
public sealed record DriverUpdateInfo(
    string UpdateId,
    string Title,
    string Manufacturer,
    string Model,
    string DeviceClass,
    DateTime? Date,
    string HardwareId,
    long SizeBytes);

/// <summary>Pilote installé (Win32_PnPSignedDriver).</summary>
public sealed record InstalledDriver(string Device, string Provider, string Version, DateTime? Date, string DeviceClass)
{
    public double? AgeYears => Date is DateTime d ? (DateTime.Now - d).TotalDays / 365.25 : null;
}

/// <summary>Lien vers le site officiel d'un fabricant.</summary>
public sealed record OfficialSource(string Name, string Why, string Url);

public static class DriverSources
{
    /// <summary>Classes de périphériques qui comptent pour l'utilisateur (le reste est géré par Windows).</summary>
    public static readonly HashSet<string> ImportantClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "DISPLAY", "NET", "MEDIA", "BLUETOOTH", "SYSTEM", "HDC", "SCSIADAPTER", "USB", "CAMERA", "IMAGE", "PRINTER", "BIOMETRIC", "MOUSE", "KEYBOARD", "HIDCLASS",
    };

    public static string ClassText(string cls) => cls.ToUpperInvariant() switch
    {
        "DISPLAY" => "Carte graphique",
        "NET" => "Réseau",
        "MEDIA" => "Son",
        "BLUETOOTH" => "Bluetooth",
        "SYSTEM" => "Carte mère / chipset",
        "HDC" or "SCSIADAPTER" => "Stockage",
        "USB" => "USB",
        "CAMERA" or "IMAGE" => "Caméra / scanner",
        "PRINTER" => "Imprimante",
        "BIOMETRIC" => "Biométrie",
        "MOUSE" or "KEYBOARD" or "HIDCLASS" => "Souris / clavier",
        "FIRMWARE" => "Micrologiciel (BIOS)",
        "" => "Autre",
        var x => x,
    };

    /// <summary>Sites officiels à proposer selon le matériel détecté (jamais de site tiers ni d'« updater »).</summary>
    public static List<OfficialSource> For(IEnumerable<string> gpuNames, string? boardManufacturer, string? pcManufacturer, string? cpuName)
    {
        var list = new List<OfficialSource>();
        void Add(OfficialSource s) { if (list.All(x => x.Url != s.Url)) list.Add(s); }
        foreach (var g in gpuNames.Select(n => n.ToUpperInvariant()))
        {
            if (g.Contains("NVIDIA") || g.Contains("GEFORCE") || g.Contains("QUADRO") || g.Contains("RTX"))
                Add(new("NVIDIA", "Pilote de la carte graphique GeForce (ou application NVIDIA)", "https://www.nvidia.com/fr-fr/drivers/"));
            else if (g.Contains("AMD") || g.Contains("RADEON"))
                Add(new("AMD", "Pilote Radeon (AMD Software : Adrenalin)", "https://www.amd.com/fr/support/download/drivers.html"));
            else if (g.Contains("INTEL"))
                Add(new("Intel", "Pilote graphique Intel (assistant de détection officiel)", "https://www.intel.fr/content/www/fr/fr/support/detect.html"));
        }
        var cpu = (cpuName ?? "").ToUpperInvariant();
        if (cpu.Contains("INTEL"))
            Add(new("Intel", "Chipset, réseau, Wi-Fi et Bluetooth Intel (assistant de détection officiel)", "https://www.intel.fr/content/www/fr/fr/support/detect.html"));
        if (cpu.Contains("AMD"))
            Add(new("AMD", "Pilotes de chipset AMD Ryzen", "https://www.amd.com/fr/support/download/drivers.html"));

        foreach (var vendor in new[] { pcManufacturer, boardManufacturer })
        {
            var v = (vendor ?? "").ToUpperInvariant();
            if (v.Length == 0) continue;
            OfficialSource? s =
                v.Contains("ASUS") ? new("ASUS", "Pilotes et BIOS de la carte mère / du PC", "https://www.asus.com/fr/support/download-center/") :
                v.Contains("MICRO-STAR") || v.Contains("MSI") ? new("MSI", "Pilotes et BIOS de la carte mère / du PC", "https://fr.msi.com/support/download") :
                v.Contains("GIGABYTE") ? new("Gigabyte", "Pilotes et BIOS de la carte mère", "https://www.gigabyte.com/fr/Support") :
                v.Contains("ASROCK") ? new("ASRock", "Pilotes et BIOS de la carte mère", "https://www.asrock.com/support/index.fr.asp") :
                v.Contains("DELL") ? new("Dell", "Pilotes du PC (numéro de série / Service Tag)", "https://www.dell.com/support/home/fr-fr") :
                v.Contains("HP") || v.Contains("HEWLETT") ? new("HP", "Pilotes du PC (numéro de produit)", "https://support.hp.com/fr-fr/drivers") :
                v.Contains("LENOVO") ? new("Lenovo", "Pilotes du PC (numéro de série)", "https://pcsupport.lenovo.com/fr/fr") :
                v.Contains("ACER") ? new("Acer", "Pilotes du PC (numéro de série)", "https://www.acer.com/fr-fr/support/drivers-and-manuals") :
                v.Contains("TOSHIBA") || v.Contains("DYNABOOK") ? new("Dynabook (Toshiba)", "Pilotes du PC", "https://support.dynabook.com/drivers") :
                v.Contains("SAMSUNG") ? new("Samsung", "Pilotes du PC", "https://www.samsung.com/fr/support/") :
                v.Contains("MICROSOFT") ? new("Microsoft Surface", "Pilotes et micrologiciels Surface", "https://support.microsoft.com/fr-fr/surface") :
                null;
            if (s is not null) Add(s);
        }
        return list;
    }

    /// <summary>
    /// Ne garder que les pilotes utiles, comme Driver Booster : périphérique sans pilote, ou pilote proposé plus récent
    /// que celui installé. Les pilotes plus anciens ou destinés à un périphérique absent sont écartés.
    /// </summary>
    /// <param name="installed">Identifiant matériel (en majuscules) → date du pilote installé.</param>
    /// <param name="missing">Identifiants matériels des périphériques sans pilote (code 28) ou en erreur.</param>
    public static (bool Show, string Reason) Relevance(DriverUpdateInfo u, IReadOnlyDictionary<string, DateTime?> installed, IReadOnlySet<string> missing)
    {
        var id = u.HardwareId.Trim().ToUpperInvariant();
        if (id.Length == 0) return (false, "");
        static bool Match(string a, string b) => a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal);
        if (missing.Any(m => Match(m, id))) return (true, "Pilote absent : ce périphérique ne fonctionne pas correctement sans lui");
        var dates = installed.Where(kv => Match(kv.Key, id)).Select(kv => kv.Value).ToList();
        if (dates.Count == 0) return (false, "");
        var current = dates.Max();
        if (u.Date is DateTime d && (current is null || d.Date > current.Value.Date))
            return (true, current is DateTime c ? $"Plus récent que le pilote installé (du {c:dd/MM/yyyy})" : "Plus récent que le pilote installé");
        return (false, "");
    }

    /// <summary>Résultat de l'installeur Windows Update (OperationResultCode).</summary>
    public static string ResultText(int code) => code switch
    {
        2 => "Installé",
        3 => "Installé avec des avertissements",
        4 => "Échec",
        5 => "Annulé",
        1 => "En cours",
        _ => "Non démarré",
    };
}
