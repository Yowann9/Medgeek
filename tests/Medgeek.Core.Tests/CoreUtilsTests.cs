using Medgeek.Core.Formatting;
using Medgeek.Core.Hardware;
using Medgeek.Core.Sensors;
using Medgeek.Core.Settings;
using Xunit;

namespace Medgeek.Core.Tests;

public class RollingHistoryTests
{
    [Fact]
    public void Conserve_l_ordre_et_ecrase_les_plus_anciennes()
    {
        var h = new RollingHistory(3);
        h.Add(1); h.Add(2);
        Assert.Equal(new double[] { 1, 2 }, h.ToArray());
        h.Add(3); h.Add(4); h.Add(5);
        Assert.Equal(new double[] { 3, 4, 5 }, h.ToArray());
        Assert.Equal(3, h.Count);
    }

    [Fact]
    public void Capacite_nulle_refusee()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RollingHistory(0));
    }
}

public class UnitsTests
{
    [Theory]
    [InlineData(512, "512 o")]
    [InlineData(1536, "1,5 Ko")]
    [InlineData(1073741824, "1 Go")]
    public void Formate_les_tailles(double bytes, string expected)
    {
        Assert.Equal(expected, Units.FormatBytes(bytes).Replace(' ', ' ').Replace(' ', ' '));
    }

    [Fact]
    public void Formate_les_capteurs()
    {
        Assert.Equal("65,5 °C", Units.FormatSensor(SensorKind.Temperature, 65.5));
        Assert.Equal("4,20 GHz", Units.FormatSensor(SensorKind.Clock, 4200));
        Assert.Equal("800 MHz", Units.FormatSensor(SensorKind.Clock, 800));
        Assert.Equal("—", Units.FormatSensor(SensorKind.Fan, null));
    }

    [Fact]
    public void Formate_les_durees()
    {
        Assert.Equal("2 j 3 h 5 min", Units.FormatDuration(new TimeSpan(2, 3, 5, 0)));
        Assert.Equal("42 s", Units.FormatDuration(TimeSpan.FromSeconds(42)));
    }
}

public class DiskCapacityTests
{
    [Theory]
    [InlineData(1_000_204_886_016, "1 To")]
    [InlineData(2_000_398_934_016, "2 To")]
    [InlineData(500_107_862_016, "500 Go")]
    [InlineData(256_060_514_304, "256 Go")]
    [InlineData(1_500_000_000_000, "1,5 To")]
    [InlineData(4_000_787_030_016, "4 To")]
    [InlineData(0, "—")]
    public void Capacite_fabricant(double bytes, string expected) =>
        Assert.Equal(expected, Units.FormatDiskCapacity(bytes));
}

public class BatteryTests
{
    [Fact]
    public void Calcule_l_usure()
    {
        var b = new BatteryInfo("Batterie", 50_000, 40_000, 300);
        Assert.Equal(20, b.WearPercent!.Value, 3);
    }

    [Fact]
    public void Usure_inconnue_si_capacite_absente()
    {
        Assert.Null(new BatteryInfo("Batterie", null, 40_000, null).WearPercent);
        Assert.Null(new BatteryInfo("Batterie", 0, 40_000, null).WearPercent);
    }

    [Fact]
    public void Usure_bornee_a_zero_si_capacite_superieure()
    {
        Assert.Equal(0, new BatteryInfo("Batterie", 50_000, 52_000, null).WearPercent);
    }
}

public class SpecSheetTests
{
    private static HardwareSheet Sample() => new()
    {
        System = new SystemInfo("PC-CLIENT", "ASUS", "ASUS TUF Gaming", "Windows 11 Pro", "24H2", "26100.2605", null, null, true),
        Cpus = [new CpuInfo("AMD Ryzen 5 5600X", "AMD", 6, 12, 3700, 4650, "AM4", 3072, 32768)],
        Board = new BoardInfo("ASUSTeK", "TUF GAMING B550-PLUS", "Rev X.0x", "American Megatrends", "3607", new DateTime(2024, 3, 1)),
        Memory =
        [
            new MemoryModule("DIMM_A2", "Kingston", "KF432C16BB/8", 8L << 30, 3200, 3200, "DDR4", null),
            new MemoryModule("DIMM_B2", "Kingston", "KF432C16BB/8", 8L << 30, 3200, 3200, "DDR4", null),
        ],
        Gpus = [new GpuInfo("NVIDIA GeForce RTX 3060", 12L << 30, "32.0.15.6094", null, "1920 × 1080")],
        Disks = [new DiskInfo("Samsung SSD 980 1TB", "S123", 1_000_204_886_016, "SSD", "NVMe", "Sain", [])],
    };

    [Fact]
    public void Contient_les_lignes_principales()
    {
        var text = SpecSheetFormatter.Format(Sample()).Replace(' ', ' ').Replace(' ', ' ');
        Assert.Contains("Processeur : AMD Ryzen 5 5600X (6 cœurs / 12 threads, 4,65 GHz)", text);
        Assert.Contains("Mémoire vive : 16 Go DDR4 3200 MT/s (2 × 8 Go)", text);
        Assert.Contains("Carte graphique : NVIDIA GeForce RTX 3060 (12 Go)", text);
        Assert.Contains("Stockage : Samsung SSD 980 1TB — SSD NVMe", text);
        Assert.DoesNotContain("931", text);
        Assert.Contains("BIOS : AMI 3607 du 01/03/2024", text);
        Assert.Contains("Carte mère : ASUS TUF GAMING B550-PLUS", text);
        Assert.Contains("Nom du PC : PC-CLIENT", text);
    }

    [Fact]
    public void Mode_revente_masque_le_nom_du_pc()
    {
        var text = SpecSheetFormatter.Format(Sample(), forResale: true);
        Assert.DoesNotContain("PC-CLIENT", text);
    }

    [Theory]
    [InlineData("ASUS", "ASUS TUF", "ASUS TUF")]
    [InlineData("Dell Inc.", "OptiPlex 7090", "Dell Inc. OptiPlex 7090")]
    [InlineData("", "Modèle", "Modèle")]
    [InlineData(" HP ", "", "HP")]
    public void Join_evite_les_doublons(string a, string b, string expected)
    {
        Assert.Equal(expected, SpecSheetFormatter.Join(a, b));
    }
}

public class SettingsTests
{
    [Fact]
    public void Cree_le_fichier_par_defaut_puis_le_relit()
    {
        var dir = Directory.CreateTempSubdirectory("medgeek");
        var path = Path.Combine(dir.FullName, "settings.json");
        var created = SettingsStore.Load(path);
        Assert.True(File.Exists(path));

        created.Company.Name = "Test";
        created.SensorRefreshMs = 2000;
        SettingsStore.Save(path, created);

        var reloaded = SettingsStore.Load(path);
        Assert.Equal("Test", reloaded.Company.Name);
        Assert.Equal(2000, reloaded.SensorRefreshMs);
        Assert.NotEmpty(reloaded.Thresholds);
    }

    [Fact]
    public void Fichier_corrompu_donne_les_valeurs_par_defaut_et_une_sauvegarde()
    {
        var dir = Directory.CreateTempSubdirectory("medgeek");
        var path = Path.Combine(dir.FullName, "settings.json");
        File.WriteAllText(path, "{ ceci n'est pas du json");
        var s = SettingsStore.Load(path);
        Assert.Equal("CLIC 58", s.Company.Name);
        Assert.True(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Valeurs_aberrantes_normalisees()
    {
        var s = new AppSettings { SensorRefreshMs = 5, SensorHistoryPoints = 1_000_000 };
        s.Sanitize();
        Assert.Equal(250, s.SensorRefreshMs);
        Assert.Equal(3600, s.SensorHistoryPoints);
    }
}
