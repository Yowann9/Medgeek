using Medgeek.Core.Hardware;
using Xunit;

namespace Medgeek.Core.Tests;

public class HardwareNamesTests
{
    [Theory]
    [InlineData("Micro-Star International Co., Ltd.", "MSI")]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("American Megatrends International, LLC.", "AMI")]
    [InlineData("Fabricant inconnu", "Fabricant inconnu")]
    public void Raccourcit_les_fabricants(string input, string expected) =>
        Assert.Equal(expected, HardwareNames.ShortVendor(input));

    [Fact]
    public void Pc_monte_titre_par_la_carte_mere()
    {
        var sys = new SystemInfo("PC", "Micro-Star International Co., Ltd.", "MS-7C56", "Windows 11", "26H2", "1", null, null, true);
        var board = new BoardInfo("Micro-Star International Co., Ltd.", "MPG B550 GAMING PLUS (MS-7C56)", "4.0", "AMI", "1.M2", null);
        Assert.Equal("MSI MPG B550 GAMING PLUS", HardwareNames.MachineTitle(sys, board));
    }

    [Fact]
    public void Pc_de_marque_garde_son_modele()
    {
        var sys = new SystemInfo("PC", "Dell Inc.", "OptiPlex 7090", "Windows 11", "24H2", "1", null, null, true);
        var board = new BoardInfo("Dell Inc.", "0K6MVM", "A00", "Dell Inc.", "1.2", null);
        Assert.Equal("Dell OptiPlex 7090", HardwareNames.MachineTitle(sys, board));
    }

    [Theory]
    [InlineData("Unknown", "CMT64GX4M4C3200C16", "Corsair")]
    [InlineData("Unknown", "F4-3600C16-8GTZNC", "G.Skill")]
    [InlineData("", "KF432C16BB/8", "Kingston")]
    [InlineData("Unknown", "BLS8G4D32AESBK", "Crucial")]
    [InlineData("Kingston", "XYZ", "Kingston")]
    [InlineData("Unknown", "XYZ", "")]
    public void Fabricant_memoire(string reported, string part, string expected) =>
        Assert.Equal(expected, HardwareNames.MemoryVendor(reported, part));

    [Theory]
    [InlineData("DIMM 1", "P0 CHANNEL A", "DIMM 1 (P0 CHANNEL A)")]
    [InlineData("DIMM_A2", "BANK 0", "DIMM_A2 (BANK 0)")]
    [InlineData("ChannelA-DIMM0", "", "ChannelA-DIMM0")]
    public void Emplacement_memoire(string locator, string bank, string expected) =>
        Assert.Equal(expected, HardwareNames.MemorySlot(locator, bank));
}
