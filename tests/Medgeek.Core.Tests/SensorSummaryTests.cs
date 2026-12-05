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

public class SensorTextTests
{
    [Theory]
    [InlineData(SensorKind.Temperature, 0.0, null)]
    [InlineData(SensorKind.Clock, 0.0, null)]
    [InlineData(SensorKind.Power, 0.0, null)]
    [InlineData(SensorKind.Temperature, 45.5, 45.5)]
    [InlineData(SensorKind.Fan, 0.0, 0.0)]
    [InlineData(SensorKind.Load, 0.0, 0.0)]
    public void Normalise_les_zeros_non_mesures(SensorKind kind, double input, double? expected)
    {
        Assert.Equal(expected, SensorText.Normalize(kind, input));
    }

    [Fact]
    public void Tri_naturel()
    {
        var names = new List<string> { "Core #10", "Core #2", "Core #1", "CPU Core #11", "Core #1 (Effective)" };
        names.Sort(SensorText.NaturalCompare);
        Assert.Equal(new List<string> { "Core #1", "Core #1 (Effective)", "Core #2", "Core #10", "CPU Core #11" }, names);
    }

    [Fact]
    public void Les_limites_smart_ne_declenchent_pas_d_alerte()
    {
        var eval = new ThresholdEvaluator(ThresholdEvaluator.DefaultRules());
        var limit = new SensorReading("x", "SSD", HardwareCategory.Storage, "Critical Temperature", SensorKind.Temperature, 87, null, null);
        var spare = new SensorReading("y", "SSD", HardwareCategory.Storage, "Available Spare Threshold", SensorKind.Level, 10, null, null);
        var life = new SensorReading("z", "SSD", HardwareCategory.Storage, "Life", SensorKind.Level, 85, null, null);
        Assert.Equal(Severity.Info, eval.Evaluate(limit));
        Assert.Equal(Severity.Info, eval.Evaluate(spare));
        Assert.Equal(Severity.Ok, eval.Evaluate(life));
    }
}
