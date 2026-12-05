namespace Medgeek.Core.Hardware;

// Modèles de données de la fiche matérielle. Purement descriptifs :
// ils sont remplis par Medgeek.Hardware (WMI, capteurs) et affichés / exportés ailleurs.

public sealed record SystemInfo(
    string ComputerName,
    string Manufacturer,
    string Model,
    string OsName,
    string OsVersion,
    string OsBuild,
    DateTime? InstallDate,
    DateTime? LastBoot,
    bool Is64Bit);

public sealed record CpuInfo(
    string Name,
    string Manufacturer,
    int Cores,
    int Threads,
    int BaseClockMhz,
    int MaxClockMhz,
    string Socket,
    long L2CacheKb,
    long L3CacheKb);

public sealed record BoardInfo(
    string Manufacturer,
    string Product,
    string Version,
    string BiosVendor,
    string BiosVersion,
    DateTime? BiosDate);

public sealed record MemoryModule(
    string Slot,
    string Manufacturer,
    string PartNumber,
    long CapacityBytes,
    int SpeedMts,
    int ConfiguredSpeedMts,
    string MemoryType,
    string? Timings);

public sealed record GpuInfo(
    string Name,
    long? VramBytes,
    string DriverVersion,
    DateTime? DriverDate,
    string Resolution);

public sealed record DiskInfo(
    string Model,
    string SerialNumber,
    long SizeBytes,
    string MediaType,   // "SSD", "HDD", "Inconnu"
    string BusType,     // "NVMe", "SATA", "USB"…
    string Health,      // État de santé rapporté par Windows
    IReadOnlyList<VolumeInfo> Volumes);

public sealed record VolumeInfo(string Letter, string Label, string FileSystem, long SizeBytes, long FreeBytes);

public sealed record MonitorInfo(string Manufacturer, string Name, string Serial, int? YearOfManufacture);

public sealed record NetworkAdapterInfo(string Name, string MacAddress, long? SpeedBps, bool Connected);

public sealed record AudioDeviceInfo(string Name, string Manufacturer);

public sealed record BatteryInfo(
    string Name,
    long? DesignCapacityMwh,
    long? FullChargeCapacityMwh,
    int? CycleCount)
{
    /// <summary>Usure en % (0 = neuve). Null si les capacités ne sont pas connues.</summary>
    public double? WearPercent =>
        DesignCapacityMwh is > 0 && FullChargeCapacityMwh is >= 0
            ? Math.Clamp(100.0 * (1.0 - (double)FullChargeCapacityMwh.Value / DesignCapacityMwh.Value), 0, 100)
            : null;
}

/// <summary>Fiche matérielle complète d'un PC.</summary>
public sealed class HardwareSheet
{
    public DateTime CollectedAt { get; init; } = DateTime.Now;
    public SystemInfo? System { get; init; }
    public IReadOnlyList<CpuInfo> Cpus { get; init; } = [];
    public BoardInfo? Board { get; init; }
    public IReadOnlyList<MemoryModule> Memory { get; init; } = [];
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];
    public IReadOnlyList<DiskInfo> Disks { get; init; } = [];
    public IReadOnlyList<MonitorInfo> Monitors { get; init; } = [];
    public IReadOnlyList<NetworkAdapterInfo> Network { get; init; } = [];
    public IReadOnlyList<AudioDeviceInfo> Audio { get; init; } = [];
    public IReadOnlyList<BatteryInfo> Batteries { get; init; } = [];
    /// <summary>Alimentation, uniquement si pilotable (Corsair, NZXT…).</summary>
    public string? PowerSupply { get; init; }
    /// <summary>Erreurs non bloquantes rencontrées pendant la collecte.</summary>
    public IReadOnlyList<string> CollectionErrors { get; init; } = [];

    public long TotalMemoryBytes => Memory.Sum(m => m.CapacityBytes);
}
