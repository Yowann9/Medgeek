using Medgeek.Core;
using Medgeek.Core.Sensors;
using Xunit;

namespace Medgeek.Core.Tests;

public class ThresholdTests
{
    private static SensorReading Read(HardwareCategory cat, SensorKind kind, double? value, string name = "Capteur") =>
        new("id", "Matériel", cat, name, kind, value, null, null);

    private readonly ThresholdEvaluator _eval = new(ThresholdEvaluator.DefaultRules());

    [Theory]
    [InlineData(45, Severity.Ok)]
    [InlineData(80, Severity.Warning)]
    [InlineData(89.9, Severity.Warning)]
    [InlineData(90, Severity.Critical)]
    [InlineData(102, Severity.Critical)]
    public void Cpu_temperature_suit_les_seuils_par_defaut(double value, Severity expected)
    {
        Assert.Equal(expected, _eval.Evaluate(Read(HardwareCategory.Cpu, SensorKind.Temperature, value)));
    }

    [Fact]
    public void Sans_valeur_le_voyant_est_inconnu()
    {
        Assert.Equal(Severity.Unknown, _eval.Evaluate(Read(HardwareCategory.Cpu, SensorKind.Temperature, null)));
        Assert.Equal(Severity.Unknown, _eval.Evaluate(Read(HardwareCategory.Cpu, SensorKind.Temperature, double.NaN)));
    }

    [Fact]
    public void Sans_regle_applicable_le_voyant_est_vert()
    {
        Assert.Equal(Severity.Ok, _eval.Evaluate(Read(HardwareCategory.Cpu, SensorKind.Load, 100)));
    }

    [Fact]
    public void La_regle_la_plus_specifique_l_emporte()
    {
        // 92 °C sur le hotspot GPU : règle générique GPU = rouge, règle "Hot Spot" = vert
        var hotspot = Read(HardwareCategory.Gpu, SensorKind.Temperature, 92, "GPU Hot Spot");
        Assert.Equal(Severity.Ok, _eval.Evaluate(hotspot));

        var core = Read(HardwareCategory.Gpu, SensorKind.Temperature, 92, "GPU Core");
        Assert.Equal(Severity.Critical, _eval.Evaluate(core));
    }

    [Fact]
    public void Regle_inversee_valeur_basse_mauvaise()
    {
        var spare = (double v) => Read(HardwareCategory.Storage, SensorKind.Level, v, "Available Spare");
        Assert.Equal(Severity.Ok, _eval.Evaluate(spare(100)));
        Assert.Equal(Severity.Warning, _eval.Evaluate(spare(15)));
        Assert.Equal(Severity.Critical, _eval.Evaluate(spare(5)));
    }

    [Fact]
    public void La_categorie_Any_s_applique_a_tout()
    {
        var eval = new ThresholdEvaluator([new ThresholdRule { Kind = SensorKind.Temperature, Warning = 50, Critical = 60 }]);
        Assert.Equal(Severity.Warning, eval.Evaluate(Read(HardwareCategory.Network, SensorKind.Temperature, 55)));
    }
}
