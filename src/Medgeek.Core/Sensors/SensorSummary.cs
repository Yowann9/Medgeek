namespace Medgeek.Core.Sensors;

/// <summary>
/// Choisit, parmi tous les capteurs, les valeurs « vedettes » affichées en résumé
/// (température CPU, GPU, charge CPU, puissance CPU).
/// </summary>
public static class SensorSummary
{
    // Noms des capteurs principaux selon les plateformes (par ordre de préférence)
    private static readonly string[] CpuTempNames = ["CPU Package", "Core (Tctl/Tdie)", "Tctl/Tdie", "Tdie", "Tctl", "Core Max", "Core Average"];
    private static readonly string[] GpuTempNames = ["GPU Core", "GPU Temperature", "GPU Edge"];

    public static SensorReading? CpuTemperature(IEnumerable<SensorReading> all) =>
        PickByName(all, HardwareCategory.Cpu, SensorKind.Temperature, CpuTempNames)
        ?? MaxOf(all, HardwareCategory.Cpu, SensorKind.Temperature);

    public static SensorReading? GpuTemperature(IEnumerable<SensorReading> all) =>
        PickByName(all, HardwareCategory.Gpu, SensorKind.Temperature, GpuTempNames)
        ?? MaxOf(all, HardwareCategory.Gpu, SensorKind.Temperature);

    public static SensorReading? CpuLoad(IEnumerable<SensorReading> all) =>
        PickByName(all, HardwareCategory.Cpu, SensorKind.Load, ["CPU Total"]);

    public static SensorReading? CpuPower(IEnumerable<SensorReading> all) =>
        PickByName(all, HardwareCategory.Cpu, SensorKind.Power, ["CPU Package", "Package"]);

    private static SensorReading? PickByName(IEnumerable<SensorReading> all, HardwareCategory cat, SensorKind kind, string[] names)
    {
        var candidates = all.Where(r => r.Category == cat && r.Kind == kind && r.Value is not null).ToList();
        foreach (var n in names)
        {
            var hit = candidates.FirstOrDefault(r => r.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static SensorReading? MaxOf(IEnumerable<SensorReading> all, HardwareCategory cat, SensorKind kind) =>
        all.Where(r => r.Category == cat && r.Kind == kind && r.Value is not null)
           .MaxBy(r => r.Value);
}
