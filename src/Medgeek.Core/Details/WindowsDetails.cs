namespace Medgeek.Core.Details;

/// <summary>Licence Windows (SoftwareLicensingProduct).</summary>
public sealed record LicenseInfo(
    string Name,
    string Description,
    int Status,
    string PartialKey,
    string? KmsServer,
    string? FirmwareKeyEnding)
{
    public string StatusText => Licensing.StatusText(Status);
    public string Channel => Licensing.Channel(Description);
}

public static class Licensing
{
    /// <summary>LicenseStatus de SoftwareLicensingProduct.</summary>
    public static string StatusText(int status) => status switch
    {
        0 => "Non activé",
        1 => "Activé",
        2 => "Période de grâce initiale",
        3 => "Période de grâce (changement de matériel)",
        4 => "Période de grâce (non authentique)",
        5 => "Notification (non activé)",
        6 => "Période de grâce prolongée",
        _ => $"État inconnu ({status})",
    };

    /// <summary>Canal de licence lisible depuis la description (« Windows(R) Operating System, OEM_DM channel »…).</summary>
    public static string Channel(string description)
    {
        var d = description.ToUpperInvariant();
        if (d.Contains("OEM_DM") || d.Contains("OEM:DM")) return "OEM (clé du fabricant dans le BIOS)";
        if (d.Contains("OEM")) return "OEM";
        if (d.Contains("RETAIL")) return "Boîte / clé vendue au détail (transférable)";
        if (d.Contains("KMSCLIENT") || d.Contains("VOLUME_KMS")) return "Volume (KMS) — entreprise";
        if (d.Contains("MAK")) return "Volume (MAK) — entreprise";
        return "Inconnu";
    }

    /// <summary>
    /// Une activation KMS sur un PC de particulier vient presque toujours d'un activateur pirate
    /// (KMSPico, KMS_VL_ALL…) : à signaler au client.
    /// </summary>
    public static bool IsSuspiciousKms(LicenseInfo l) =>
        l.Channel.StartsWith("Volume (KMS)", StringComparison.Ordinal) &&
        (string.IsNullOrWhiteSpace(l.KmsServer) || l.KmsServer.Contains("127.0.0.") || l.KmsServer.Equals("localhost", StringComparison.OrdinalIgnoreCase)
         || !l.KmsServer.Contains('.'));
}

/// <summary>Sécurité et compatibilité Windows 11 (façon UserDiag).</summary>
public sealed record SecurityInfo(
    string FirmwareMode,      // UEFI / BIOS (hérité)
    bool? SecureBoot,
    string? TpmVersion,
    bool? TpmReady,
    bool? Virtualization,     // activée dans le BIOS
    bool? HyperVisorPresent,
    bool? BitLocker);

/// <summary>Détails du processeur lus par CPUID et le registre.</summary>
public sealed record CpuDetails(
    string Vendor,
    int Family,
    int Model,
    int Stepping,
    string Microcode,
    IReadOnlyList<string> Instructions,
    long L1Kb,
    bool HardwareVirtualization);

public static class CpuId
{
    /// <summary>Famille / modèle « affichés » (avec les champs étendus), comme CPU-Z.</summary>
    public static (int Family, int Model, int Stepping) Decode(uint eax)
    {
        int stepping = (int)(eax & 0xF);
        int model = (int)((eax >> 4) & 0xF);
        int family = (int)((eax >> 8) & 0xF);
        int extModel = (int)((eax >> 16) & 0xF);
        int extFamily = (int)((eax >> 20) & 0xFF);
        if (family == 0xF) family += extFamily;
        if (family is 0x6 or >= 0xF) model += extModel << 4;
        return (family, model, stepping);
    }
}

/// <summary>Carte réseau détaillée.</summary>
public sealed record NetworkDetails(
    string Name,
    string Description,
    string Type,
    bool Up,
    long SpeedMbps,
    string Mac,
    IReadOnlyList<string> IPv4,
    IReadOnlyList<string> IPv6,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> Dns,
    bool Dhcp);

/// <summary>Une étape du test de connexion.</summary>
public sealed record ConnectionStep(string Name, Severity Severity, string Result);

public static class ConnectionVerdict
{
    /// <summary>Débit en Mb/s à partir d'octets reçus et d'une durée.</summary>
    public static double Mbps(long bytes, TimeSpan elapsed) =>
        elapsed.TotalSeconds <= 0 ? 0 : bytes * 8.0 / 1_000_000 / elapsed.TotalSeconds;

    public static Severity ForLatency(double ms) => ms switch
    {
        < 60 => Severity.Ok,
        < 150 => Severity.Warning,
        _ => Severity.Critical,
    };

    public static Severity ForDownload(double mbps) => mbps switch
    {
        >= 20 => Severity.Ok,
        >= 5 => Severity.Warning,
        _ => Severity.Critical,
    };
}
