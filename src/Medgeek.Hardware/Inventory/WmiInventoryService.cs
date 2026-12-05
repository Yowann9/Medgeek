using Medgeek.Core.Hardware;
using Medgeek.Core.Logging;
using Microsoft.Win32;

namespace Medgeek.Hardware.Inventory;

/// <summary>
/// Collecte la fiche matérielle via WMI / CIM et le registre.
/// Chaque section est isolée : une erreur sur une section n'empêche pas les autres.
/// </summary>
public sealed class WmiInventoryService
{
    /// <param name="powerSupplyName">Nom de l'alimentation si détectée par les capteurs (Corsair, NZXT…).</param>
    public HardwareSheet Collect(string? powerSupplyName = null)
    {
        var errors = new List<string>();
        var sheet = new HardwareSheet
        {
            CollectedAt = DateTime.Now,
            System = Safe(() => ReadSystem(errors), errors, "Système"),
            Cpus = Safe(() => ReadCpus(errors), errors, "Processeur") ?? [],
            Board = Safe(() => ReadBoard(errors), errors, "Carte mère"),
            Memory = Safe(() => ReadMemory(errors), errors, "Mémoire") ?? [],
            Gpus = Safe(() => ReadGpus(errors), errors, "Carte graphique") ?? [],
            Disks = Safe(() => ReadDisks(errors), errors, "Disques") ?? [],
            Monitors = Safe(() => ReadMonitors(errors), errors, "Écrans") ?? [],
            Network = Safe(() => ReadNetwork(errors), errors, "Réseau") ?? [],
            Audio = Safe(() => ReadAudio(errors), errors, "Audio") ?? [],
            Batteries = Safe(() => ReadBatteries(errors), errors, "Batterie") ?? [],
            PowerSupply = powerSupplyName,
            CollectionErrors = errors,
        };
        foreach (var e in errors) AppLog.Warn("Inventaire : " + e);
        return sheet;
    }

    private static T? Safe<T>(Func<T?> read, List<string> errors, string section) where T : class
    {
        try { return read(); }
        catch (Exception ex)
        {
            errors.Add($"{section} : {ex.Message}");
            return null;
        }
    }

    private static SystemInfo? ReadSystem(List<string> errors)
    {
        var cs = Wmi.Query(Wmi.Cimv2, "SELECT Name, Manufacturer, Model FROM Win32_ComputerSystem", errors).FirstOrDefault();
        var os = Wmi.Query(Wmi.Cimv2, "SELECT Caption, InstallDate, LastBootUpTime, OSArchitecture FROM Win32_OperatingSystem", errors).FirstOrDefault();

        // Version marketing (22H2, 24H2…) et build complet (26100.2605) depuis le registre
        using var nt = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var displayVersion = nt?.GetValue("DisplayVersion") as string ?? nt?.GetValue("ReleaseId") as string ?? "";
        var build = nt?.GetValue("CurrentBuild") as string ?? "";
        var ubr = nt?.GetValue("UBR");
        if (ubr is not null) build += "." + ubr;

        var caption = os?.Str("Caption") ?? "Windows";
        // Windows 11 se déclare encore "Windows 10" dans ProductName : on corrige avec le numéro de build
        if (int.TryParse((nt?.GetValue("CurrentBuild") as string) ?? "", out var b) && b >= 22000)
            caption = caption.Replace("Windows 10", "Windows 11");

        return new SystemInfo(
            cs?.Str("Name") ?? Environment.MachineName,
            cs?.Str("Manufacturer") ?? "",
            cs?.Str("Model") ?? "",
            caption.Replace("Microsoft ", ""),
            displayVersion,
            build,
            os?.Date("InstallDate"),
            os?.Date("LastBootUpTime"),
            Environment.Is64BitOperatingSystem);
    }

    private static List<CpuInfo> ReadCpus(List<string> errors) =>
        Wmi.Query(Wmi.Cimv2, "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, L2CacheSize, L3CacheSize FROM Win32_Processor", errors)
            .Select(p => new CpuInfo(
                p.Str("Name"),
                p.Str("Manufacturer"),
                p.Int("NumberOfCores"),
                p.Int("NumberOfLogicalProcessors"),
                p.Int("MaxClockSpeed"),
                p.Int("MaxClockSpeed"),
                p.Str("SocketDesignation"),
                p.Long("L2CacheSize"),
                p.Long("L3CacheSize")))
            .ToList();

    private static BoardInfo? ReadBoard(List<string> errors)
    {
        var bb = Wmi.Query(Wmi.Cimv2, "SELECT Manufacturer, Product, Version FROM Win32_BaseBoard", errors).FirstOrDefault();
        var bios = Wmi.Query(Wmi.Cimv2, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", errors).FirstOrDefault();
        if (bb is null && bios is null) return null;
        return new BoardInfo(
            bb?.Str("Manufacturer") ?? "",
            bb?.Str("Product") ?? "",
            bb?.Str("Version") ?? "",
            bios?.Str("Manufacturer") ?? "",
            bios?.Str("SMBIOSBIOSVersion") ?? "",
            bios?.Date("ReleaseDate"));
    }

    private static List<MemoryModule> ReadMemory(List<string> errors) =>
        Wmi.Query(Wmi.Cimv2, "SELECT DeviceLocator, BankLabel, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory", errors)
            .Select(m => new MemoryModule(
                HardwareNames.MemorySlot(m.Str("DeviceLocator"), m.Str("BankLabel")),
                HardwareNames.MemoryVendor(m.Str("Manufacturer"), m.Str("PartNumber")),
                m.Str("PartNumber"),
                m.Long("Capacity"),
                m.Int("Speed"),
                m.Int("ConfiguredClockSpeed"),
                MemoryTypeName(m.Int("SMBIOSMemoryType")),
                null))
            .ToList();

    /// <summary>Codes SMBIOS (type 17) → nom lisible.</summary>
    internal static string MemoryTypeName(int code) => code switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => "",
    };

    private static List<GpuInfo> ReadGpus(List<string> errors)
    {
        var vramByName = ReadVramFromRegistry();
        return Wmi.Query(Wmi.Cimv2, "SELECT Name, AdapterRAM, DriverVersion, DriverDate, CurrentHorizontalResolution, CurrentVerticalResolution FROM Win32_VideoController", errors)
            .Select(g =>
            {
                var name = g.Str("Name");
                // AdapterRAM est limité à 4 Go (entier 32 bits) : on préfère la valeur 64 bits du registre
                long? vram = vramByName.TryGetValue(name, out var v) ? v : (g.Long("AdapterRAM") is > 0 and var a ? (long?)a : null);
                var w = g.Int("CurrentHorizontalResolution");
                var h = g.Int("CurrentVerticalResolution");
                return new GpuInfo(name, vram, g.Str("DriverVersion"), g.Date("DriverDate"), w > 0 ? $"{w} × {h}" : "");
            })
            .ToList();
    }

    private static Dictionary<string, long> ReadVramFromRegistry()
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (cls is null) return result;
        foreach (var sub in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
        {
            try
            {
                using var k = cls.OpenSubKey(sub);
                var desc = k?.GetValue("DriverDesc") as string;
                var mem = k?.GetValue("HardwareInformation.qwMemorySize");
                if (desc is null || mem is null) continue;
                long size = mem switch
                {
                    long l => l,
                    byte[] bytes when bytes.Length >= 8 => BitConverter.ToInt64(bytes, 0),
                    byte[] bytes when bytes.Length >= 4 => BitConverter.ToUInt32(bytes, 0),
                    _ => 0,
                };
                if (size > 0) result[desc] = size;
            }
            catch { /* clé protégée : on ignore */ }
        }
        return result;
    }

    private static List<DiskInfo> ReadDisks(List<string> errors)
    {
        // Lettres de lecteur par numéro de disque
        var lettersByDisk = Wmi.Query(Wmi.Storage, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition", errors)
            .Select(p => (Disk: p.Int("DiskNumber"), Letter: (char)p.Long("DriveLetter")))
            .Where(x => char.IsLetter(x.Letter))
            .GroupBy(x => x.Disk)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Letter).ToList());

        return Wmi.Query(Wmi.Storage, "SELECT DeviceId, FriendlyName, SerialNumber, Size, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk", errors)
            .Select(d =>
            {
                int.TryParse(d.Str("DeviceId"), out var number);
                var volumes = lettersByDisk.TryGetValue(number, out var letters)
                    ? letters.Select(ReadVolume).Where(v => v is not null).Cast<VolumeInfo>().ToList()
                    : [];
                return new DiskInfo(
                    d.Str("FriendlyName"),
                    d.Str("SerialNumber"),
                    d.Long("Size"),
                    MediaTypeName(d.Int("MediaType")),
                    BusTypeName(d.Int("BusType")),
                    HealthName(d.Int("HealthStatus")),
                    volumes);
            })
            .ToList();
    }

    private static VolumeInfo? ReadVolume(char letter)
    {
        try
        {
            var di = new DriveInfo($"{letter}:\\");
            if (!di.IsReady) return null;
            return new VolumeInfo($"{letter}:", di.VolumeLabel, di.DriveFormat, di.TotalSize, di.AvailableFreeSpace);
        }
        catch { return null; }
    }

    internal static string MediaTypeName(int code) => code switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Inconnu" };

    internal static string BusTypeName(int code) => code switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 6 => "Fibre", 7 => "USB", 8 => "RAID", 9 => "iSCSI",
        10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 15 => "Virtuel", 17 => "NVMe", _ => "",
    };

    internal static string HealthName(int code) => code switch { 0 => "Sain", 1 => "Avertissement", 2 => "Défaillant", _ => "Inconnu" };

    private static List<MonitorInfo> ReadMonitors(List<string> errors) =>
        Wmi.Query(Wmi.RootWmi, "SELECT ManufacturerName, UserFriendlyName, SerialNumberID, YearOfManufacture FROM WmiMonitorID", errors)
            .Select(m => new MonitorInfo(
                m.DecodeChars("ManufacturerName"),
                m.DecodeChars("UserFriendlyName"),
                m.DecodeChars("SerialNumberID"),
                m.Int("YearOfManufacture") is > 1990 and var y ? (int?)y : null))
            .ToList();

    private static List<NetworkAdapterInfo> ReadNetwork(List<string> errors) =>
        Wmi.Query(Wmi.Cimv2, "SELECT Name, MACAddress, Speed, NetConnectionStatus FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE", errors)
            .Where(n => !string.IsNullOrWhiteSpace(n.Str("MACAddress")))
            .Select(n => new NetworkAdapterInfo(
                n.Str("Name"),
                n.Str("MACAddress"),
                n.Long("Speed") is > 0 and < long.MaxValue and var s ? (long?)s : null,
                n.Int("NetConnectionStatus") == 2))
            .ToList();

    private static List<AudioDeviceInfo> ReadAudio(List<string> errors) =>
        Wmi.Query(Wmi.Cimv2, "SELECT Name, Manufacturer FROM Win32_SoundDevice", errors)
            .Select(a => new AudioDeviceInfo(a.Str("Name"), a.Str("Manufacturer")))
            .ToList();

    private static List<BatteryInfo> ReadBatteries(List<string> errors)
    {
        var names = Wmi.Query(Wmi.Cimv2, "SELECT Name FROM Win32_Battery", null);
        if (names.Count == 0) return []; // PC fixe : pas de batterie, pas d'erreur

        // root\wmi : capacités en mWh. Les classes sont indexées par InstanceName, dans le même ordre.
        var design = Wmi.Query(Wmi.RootWmi, "SELECT DesignedCapacity FROM BatteryStaticData", errors);
        var full = Wmi.Query(Wmi.RootWmi, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", errors);
        var cycles = Wmi.Query(Wmi.RootWmi, "SELECT CycleCount FROM BatteryCycleCount", null);

        var list = new List<BatteryInfo>();
        for (int i = 0; i < names.Count; i++)
        {
            long? d = i < design.Count && design[i].Long("DesignedCapacity") > 0 ? design[i].Long("DesignedCapacity") : null;
            long? f = i < full.Count && full[i].Long("FullChargedCapacity") > 0 ? full[i].Long("FullChargedCapacity") : null;
            int? c = i < cycles.Count && cycles[i].Int("CycleCount") > 0 ? cycles[i].Int("CycleCount") : null;
            list.Add(new BatteryInfo(names[i].Str("Name"), d, f, c));
        }
        return list;
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}
