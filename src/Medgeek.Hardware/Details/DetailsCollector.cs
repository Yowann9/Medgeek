using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Json;
using Medgeek.Core.Details;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Medgeek.Hardware.Inventory;
using Microsoft.Win32;

namespace Medgeek.Hardware.Details;

/// <summary>Disque avec son tableau SMART et ses compteurs de fiabilité.</summary>
public sealed record DiskSmart(string Model, string Instance, IReadOnlyList<SmartAttribute> Attributes, ReliabilityInfo? Reliability);

/// <summary>
/// Informations détaillées façon Speccy / UserDiag : SMART complet, CPUID, réseau, licence, sécurité.
/// Lecture seule.
/// </summary>
public static class DetailsCollector
{
    // ------------------------------------------------------------------ SMART

    public static async Task<List<DiskSmart>> ReadDisksAsync(CancellationToken ct)
    {
        var rel = await ReadReliabilityAsync(ct);
        var result = new List<DiskSmart>();

        var drives = Wmi.Query(Wmi.Cimv2, "SELECT Model, PNPDeviceID FROM Win32_DiskDrive")
            .Select(d => (Model: d.Str("Model"), Pnp: d.Str("PNPDeviceID"))).ToList();
        var thresholds = Wmi.Query(Wmi.RootWmi, "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictThresholds")
            .ToDictionary(t => t.Str("InstanceName"), t => t.Get("VendorSpecific") as byte[], StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in Wmi.Query(Wmi.RootWmi, "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData"))
        {
            var inst = d.Str("InstanceName");
            var model = drives.FirstOrDefault(x => x.Pnp.Length > 0 && inst.StartsWith(x.Pnp, StringComparison.OrdinalIgnoreCase)).Model;
            model = string.IsNullOrEmpty(model) ? CleanInstance(inst) : model;
            var attrs = SmartParser.Parse(d.Get("VendorSpecific") as byte[], thresholds.GetValueOrDefault(inst));
            var r = rel.FirstOrDefault(x => Same(x.Disk, model));
            if (r is not null) seen.Add(r.Disk);
            seen.Add(model);
            result.Add(new DiskSmart(model, inst, attrs, r));
        }

        // Disques sans SMART ATA (NVMe, USB) : compteurs Windows seulement.
        foreach (var r in rel.Where(x => !seen.Contains(x.Disk)))
            result.Add(new DiskSmart(r.Disk, "", [], r));
        // Disques sans aucune donnée.
        foreach (var d in drives.Where(x => !result.Any(r => Same(r.Model, x.Model))))
            result.Add(new DiskSmart(d.Model, d.Pnp, [], null));
        return result;
    }

    private static bool Same(string a, string b)
    {
        static string N(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        var na = N(a); var nb = N(b);
        return na.Length > 0 && nb.Length > 0 && (na.Contains(nb) || nb.Contains(na));
    }

    private static string CleanInstance(string inst)
    {
        var part = inst.Split('\\').ElementAtOrDefault(1) ?? inst;
        var prod = part.IndexOf("Prod_", StringComparison.OrdinalIgnoreCase);
        if (prod >= 0) part = part[(prod + 5)..];
        else if (part.StartsWith("Disk", StringComparison.OrdinalIgnoreCase)) part = part[4..];
        var amp = part.IndexOf('&');
        if (amp > 0) part = part[..amp];
        return part.Replace('_', ' ').Trim();
    }

    private sealed class RelJson
    {
        public string? Name { get; set; }
        public int? Temperature { get; set; }
        public int? TemperatureMax { get; set; }
        public int? Wear { get; set; }
        public long? PowerOnHours { get; set; }
        public long? ReadErrorsUncorrected { get; set; }
        public long? WriteErrorsUncorrected { get; set; }
        public long? StartStopCycleCount { get; set; }
    }

    /// <summary>Compteurs de fiabilité de Windows (Get-StorageReliabilityCounter), NVMe compris.</summary>
    public static async Task<List<ReliabilityInfo>> ReadReliabilityAsync(CancellationToken ct)
    {
        const string script =
            "$r = @(Get-PhysicalDisk | ForEach-Object { $c = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; " +
            "[pscustomobject]@{ Name = $_.FriendlyName; Temperature = $c.Temperature; TemperatureMax = $c.TemperatureMax; Wear = $c.Wear; " +
            "PowerOnHours = $c.PowerOnHours; ReadErrorsUncorrected = $c.ReadErrorsUncorrected; WriteErrorsUncorrected = $c.WriteErrorsUncorrected; " +
            "StartStopCycleCount = $c.StartStopCycleCount } }); ConvertTo-Json -InputObject $r -Compress";
        try
        {
            var res = await ProcessRunner.PowerShellAsync(script, ct, TimeSpan.FromSeconds(60));
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Output)) return [];
            var items = JsonSerializer.Deserialize<List<RelJson>>(res.Output.Trim(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            return items.Where(i => !string.IsNullOrWhiteSpace(i.Name)).Select(i => new ReliabilityInfo(
                i.Name!.Trim(), Positive(i.Temperature), Positive(i.TemperatureMax), i.Wear,
                i.PowerOnHours, i.ReadErrorsUncorrected, i.WriteErrorsUncorrected, i.StartStopCycleCount)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("Compteurs de fiabilité des disques", ex);
            return [];
        }
    }

    private static int? Positive(int? v) => v is > 0 ? v : null;

    // ------------------------------------------------------------------ Processeur

    public static CpuDetails ReadCpu()
    {
        string vendor = "";
        int family = 0, model = 0, stepping = 0;
        bool vt = false;
        if (X86Base.IsSupported)
        {
            var (_, b, c, d) = X86Base.CpuId(0, 0);
            var bytes = new byte[12];
            BitConverter.GetBytes(b).CopyTo(bytes, 0);
            BitConverter.GetBytes(d).CopyTo(bytes, 4);
            BitConverter.GetBytes(c).CopyTo(bytes, 8);
            vendor = Encoding.ASCII.GetString(bytes).Trim('\0', ' ');
            var (a1, _, c1, _) = X86Base.CpuId(1, 0);
            (family, model, stepping) = CpuId.Decode((uint)a1);
            vt = ((c1 >> 5) & 1) == 1; // VMX (Intel)
            var (maxExt, _, _, _) = X86Base.CpuId(unchecked((int)0x80000000), 0);
            if ((uint)maxExt >= 0x80000001)
            {
                var (_, _, ce, _) = X86Base.CpuId(unchecked((int)0x80000001), 0);
                vt |= ((ce >> 2) & 1) == 1; // SVM (AMD)
            }
        }

        var ins = new List<string>();
        void Add(bool ok, string name) { if (ok) ins.Add(name); }
        Add(Environment.Is64BitOperatingSystem, "x86-64");
        Add(Sse.IsSupported, "SSE"); Add(Sse2.IsSupported, "SSE2"); Add(Sse3.IsSupported, "SSE3"); Add(Ssse3.IsSupported, "SSSE3");
        Add(Sse41.IsSupported, "SSE4.1"); Add(Sse42.IsSupported, "SSE4.2"); Add(Popcnt.IsSupported, "POPCNT");
        Add(Aes.IsSupported, "AES-NI"); Add(Pclmulqdq.IsSupported, "CLMUL");
        Add(Avx.IsSupported, "AVX"); Add(Avx2.IsSupported, "AVX2"); Add(Fma.IsSupported, "FMA3");
        Add(Bmi1.IsSupported, "BMI1"); Add(Bmi2.IsSupported, "BMI2"); Add(Lzcnt.IsSupported, "LZCNT");
        Add(Avx512F.IsSupported, "AVX-512");
        Add(vt, vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? "AMD-V" : "VT-x");

        string microcode = "—";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (k?.GetValue("Update Revision") is byte[] rev && rev.Length >= 8)
            {
                var hi = BitConverter.ToUInt32(rev, 4);
                var lo = BitConverter.ToUInt32(rev, 0);
                microcode = "0x" + (hi != 0 ? hi : lo).ToString("X");
            }
        }
        catch (Exception ex) { AppLog.Warn("Révision du microcode", ex); }

        long l1 = Wmi.Query(Wmi.Cimv2, "SELECT Level, InstalledSize FROM Win32_CacheMemory")
            .Where(c => c.Int("Level") == 3).Sum(c => c.Long("InstalledSize"));
        return new CpuDetails(vendor, family, model, stepping, microcode, ins, l1, vt);
    }

    // ------------------------------------------------------------------ Réseau

    public static List<NetworkDetails> ReadNetwork()
    {
        var list = new List<NetworkDetails>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var p = n.GetIPProperties();
                var v4 = p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => $"{a.Address}/{a.PrefixLength}").ToList();
                var v6 = p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
                    .Select(a => a.Address.ToString()).ToList();
                bool dhcp = false;
                try { dhcp = p.GetIPv4Properties()?.IsDhcpEnabled ?? false; } catch { /* pas d'IPv4 */ }
                var mac = string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                list.Add(new NetworkDetails(
                    n.Name, n.Description, TypeText(n.NetworkInterfaceType), n.OperationalStatus == OperationalStatus.Up,
                    n.Speed > 0 ? n.Speed / 1_000_000 : 0, mac, v4, v6,
                    p.GatewayAddresses.Select(g => g.Address.ToString()).Where(g => g != "0.0.0.0").ToList(),
                    p.DnsAddresses.Select(d => d.ToString()).ToList(), dhcp));
            }
            catch (Exception ex) { AppLog.Warn($"Carte réseau {n.Name}", ex); }
        }
        return list.OrderByDescending(n => n.Up).ThenByDescending(n => n.Gateways.Count).ToList();
    }

    /// <summary>Carte virtuelle (VPN, machines virtuelles, Tailscale…) : pas une vraie carte réseau du PC.</summary>
    public static bool IsVirtualAdapter(string description)
    {
        var d = description.ToLowerInvariant();
        return new[] { "virtual", "virtuel", "vpn", "tailscale", "wireguard", "hyper-v", "host-only", "vmware", "tap-", "loopback", "zerotier", "hamachi", "wi-fi direct", "bluetooth" }
            .Any(d.Contains);
    }

    private static string TypeText(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet (câble)",
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ppp => "Modem / VPN",
        _ => "Virtuelle / VPN",
    };

    // ------------------------------------------------------------------ Windows

    public static LicenseInfo? ReadLicense()
    {
        var p = Wmi.Query(Wmi.Cimv2,
            "SELECT Name, Description, LicenseStatus, PartialProductKey, KeyManagementServiceMachine, DiscoveredKeyManagementServiceMachineName " +
            "FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL AND ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f'")
            .OrderByDescending(x => x.Int("LicenseStatus") == 1).FirstOrDefault();
        if (p is null) return null;
        var kms = p.Str("KeyManagementServiceMachine");
        if (kms.Length == 0) kms = p.Str("DiscoveredKeyManagementServiceMachineName");
        var oem = Wmi.Query(Wmi.Cimv2, "SELECT OA3xOriginalProductKey FROM SoftwareLicensingService").FirstOrDefault()?.Str("OA3xOriginalProductKey") ?? "";
        return new LicenseInfo(p.Str("Name"), p.Str("Description"), p.Int("LicenseStatus"), p.Str("PartialProductKey"),
            kms.Length > 0 ? kms : null, oem.Length >= 5 ? oem[^5..] : null);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFirmwareType(out int firmwareType);

    public static SecurityInfo ReadSecurity()
    {
        string firmware = "Inconnu";
        try { if (GetFirmwareType(out var t)) firmware = t switch { 1 => "BIOS (hérité / Legacy)", 2 => "UEFI", _ => "Inconnu" }; }
        catch (Exception ex) { AppLog.Warn("Type de micrologiciel", ex); }

        bool? secure = null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (k?.GetValue("UEFISecureBootEnabled") is int v) secure = v == 1;
        }
        catch (Exception ex) { AppLog.Warn("Secure Boot", ex); }

        string? tpm = null; bool? tpmReady = null;
        var t0 = Wmi.Query(@"root\cimv2\Security\MicrosoftTpm", "SELECT SpecVersion, IsEnabled_InitialValue, IsActivated_InitialValue FROM Win32_Tpm").FirstOrDefault();
        if (t0 is not null)
        {
            tpm = t0.Str("SpecVersion").Split(',').FirstOrDefault()?.Trim();
            tpmReady = t0.Get("IsEnabled_InitialValue") is true && t0.Get("IsActivated_InitialValue") is true;
        }

        var cpu = Wmi.Query(Wmi.Cimv2, "SELECT VirtualizationFirmwareEnabled FROM Win32_Processor").FirstOrDefault();
        var cs = Wmi.Query(Wmi.Cimv2, "SELECT HypervisorPresent FROM Win32_ComputerSystem").FirstOrDefault();
        bool? hv = cs?.Get("HypervisorPresent") as bool?;
        bool? virt = cpu?.Get("VirtualizationFirmwareEnabled") as bool?;
        if (hv == true) virt = true; // un hyperviseur actif masque cette valeur (toujours « faux »)

        bool? bitlocker = null;
        var vol = Wmi.Query(@"root\cimv2\Security\MicrosoftVolumeEncryption", "SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume")
            .FirstOrDefault(v => v.Str("DriveLetter").Equals("C:", StringComparison.OrdinalIgnoreCase));
        if (vol is not null) bitlocker = vol.Int("ProtectionStatus") == 1;

        return new SecurityInfo(firmware, secure, tpm, tpmReady, virt, hv, bitlocker);
    }
}
