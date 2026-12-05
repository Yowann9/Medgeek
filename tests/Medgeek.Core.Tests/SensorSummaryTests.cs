using Medgeek.Core.Sensors;
using Xunit;

namespace Medgeek.Core.Tests;

public class SensorSummaryTests
{
    private static SensorReading R(HardwareCategory c, SensorKind k, string name, double? v) =>
        new(name, "HW", c, name, k, v, null, null);

    [Fact]
    public void Prefere_le_capteur_package_intel()
    {
        var all = new[]
        {
            R(HardwareCategory.Cpu, SensorKind.Temperature, "CPU Core #1", 70),
            R(HardwareCategory.Cpu, SensorKind.Temperature, "CPU Package", 65),
        };
        Assert.Equal("CPU Package", SensorSummary.CpuTemperature(all)!.Name);
    }

    [Fact]
    public void Reconnait_le_capteur_amd()
    {
        var all = new[] { R(HardwareCategory.Cpu, SensorKind.Temperature, "Core (Tctl/Tdie)", 55) };
        Assert.Equal(55, SensorSummary.CpuTemperature(all)!.Value);
    }

    [Fact]
    public void A_defaut_prend_le_maximum()
    {
        var all = new[]
        {
            R(HardwareCategory.Cpu, SensorKind.Temperature, "Inconnu A", 40),
            R(HardwareCategory.Cpu, SensorKind.Temperature, "Inconnu B", 52),
            R(HardwareCategory.Gpu, SensorKind.Temperature, "Autre", 99),
        };
        Assert.Equal(52, SensorSummary.CpuTemperature(all)!.Value);
    }

    [Fact]
    public void Ignore_les_capteurs_sans_valeur_et_renvoie_null_si_rien()
    {
        var all = new[] { R(HardwareCategory.Gpu, SensorKind.Temperature, "GPU Core", null) };
        Assert.Null(SensorSummary.GpuTemperature(all));
    }
}
