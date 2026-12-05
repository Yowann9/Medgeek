using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Xunit;

namespace Medgeek.Core.Tests;

public class HealthScoreTests
{
    private static Finding F(Severity s) => new("x", s, "t", "d");

    [Fact]
    public void Sans_probleme_cent_sur_cent()
    {
        Assert.Equal(100, HealthScore.Compute([F(Severity.Ok), F(Severity.Info)]));
    }

    [Fact]
    public void Les_avertissements_sont_plafonnes()
    {
        var many = Enumerable.Range(0, 20).Select(_ => F(Severity.Warning));
        Assert.Equal(100 - HealthScore.MaxWarningPenalty, HealthScore.Compute(many));
    }

    [Fact]
    public void Un_critique_interdit_le_vert()
    {
        var score = HealthScore.Compute([F(Severity.Critical)]);
        Assert.True(score <= 69);
        Assert.NotEqual(Severity.Ok, HealthScore.Level(score));
    }

    [Fact]
    public void Jamais_negatif()
    {
        Assert.Equal(0, HealthScore.Compute(Enumerable.Range(0, 10).Select(_ => F(Severity.Critical))));
    }

    [Theory]
    [InlineData(95, Severity.Ok)]
    [InlineData(80, Severity.Ok)]
    [InlineData(79, Severity.Warning)]
    [InlineData(50, Severity.Warning)]
    [InlineData(49, Severity.Critical)]
    public void Niveaux(int score, Severity expected) => Assert.Equal(expected, HealthScore.Level(score));
}

public class MemorySpeedTests
{
    [Theory]
    [InlineData("CMT64GX4M4C3200C16", 3200)]
    [InlineData("CMK16GX4M2B3200C16", 3200)]
    [InlineData("CMH32GX5M2B6000C30", 6000)]
    [InlineData("F4-3600C16D-16GTZNC", 3600)]
    [InlineData("F5-6000J3038F16GX2-TZ5RK", 6000)]
    [InlineData("KF432C16BB/8", 3200)]
    [InlineData("KF560C40BBK2-32", 6000)]
    [InlineData("KHX3200C16D4/8GX", 3200)]
    [InlineData("BL8G32C16U4B.M8FE1", 3200)]
    public void Vitesse_nominale_depuis_la_reference(string part, int expected) =>
        Assert.Equal(expected, MemorySpeed.RatedFromPartNumber(part));

    [Theory]
    [InlineData("M378A1K43CB2-CTD")]
    [InlineData("")]
    [InlineData("Unknown")]
    public void Reference_inconnue(string part) => Assert.Null(MemorySpeed.RatedFromPartNumber(part));

    [Fact]
    public void Detecte_l_xmp_desactive()
    {
        Assert.True(MemorySpeed.IsUnderRated(2133, 3200));
        Assert.False(MemorySpeed.IsUnderRated(3200, 3200));
        Assert.False(MemorySpeed.IsUnderRated(3000, 3200)); // moins de 10 % d'écart : toléré
        Assert.False(MemorySpeed.IsUnderRated(0, 3200));
    }
}

public class BugCheckTests
{
    private static byte[] Header64(uint code, ulong p1)
    {
        var b = new byte[0x80];
        System.Text.Encoding.ASCII.GetBytes("PAGEDU64").CopyTo(b, 0);
        BitConverter.GetBytes(code).CopyTo(b, 0x38);
        BitConverter.GetBytes(p1).CopyTo(b, 0x40);
        return b;
    }

    [Fact]
    public void Lit_un_minidump_64_bits()
    {
        var r = BugCheck.ParseHeader(Header64(0x124, 0xDEAD));
        Assert.NotNull(r);
        Assert.Equal(0x124u, r!.Value.Code);
        Assert.Equal(0xDEADUL, r.Value.Parameters[0]);
    }

    [Fact]
    public void Lit_un_minidump_32_bits()
    {
        var b = new byte[0x80];
        System.Text.Encoding.ASCII.GetBytes("PAGEDUMP").CopyTo(b, 0);
        BitConverter.GetBytes(0xD1u).CopyTo(b, 0x20);
        Assert.Equal(0xD1u, BugCheck.ParseHeader(b)!.Value.Code);
    }

    [Fact]
    public void Refuse_un_fichier_qui_n_est_pas_un_dump()
    {
        Assert.Null(BugCheck.ParseHeader(new byte[0x80]));
        Assert.Null(BugCheck.ParseHeader(new byte[4]));
    }

    [Fact]
    public void Nomme_et_classe_les_codes()
    {
        Assert.Equal("WHEA_UNCORRECTABLE_ERROR", BugCheck.Name(0x124));
        Assert.True(BugCheck.IsHardwareRelated(0x124));
        Assert.False(BugCheck.IsHardwareRelated(0x116));
        Assert.Equal("Code inconnu", BugCheck.Name(0x12345));
        var bs = new BlueScreen(DateTime.Now, 0x116, new ulong[4], "test");
        Assert.Equal("0x00000116", bs.CodeHex);
    }
}

public class DiagnosticReportTests
{
    [Fact]
    public void Problemes_tries_par_gravite()
    {
        var r = new DiagnosticReport();
        var s = new DiagnosticSection("disk", "Disques", "");
        s.Add(Severity.Warning, "a", "Espace faible", "");
        s.Add(Severity.Critical, "b", "SSD en fin de vie", "");
        s.Ok("c", "SMART OK");
        r.Sections.Add(s);
        Assert.Equal(2, r.Problems.Count);
        Assert.Equal(Severity.Critical, r.Problems[0].Severity);
        Assert.Equal("disk.b", r.Problems[0].Id);
        Assert.Equal(Severity.Critical, s.Worst);
    }

    [Fact]
    public void Rubrique_non_executee_grisee()
    {
        var s = new DiagnosticSection("x", "X", "") { Completed = false };
        Assert.Equal(Severity.Unknown, s.Worst);
    }
}

public class DiagnosticRulesTests
{
    [Theory]
    [InlineData("La protection des ressources Windows n'a trouvé aucune violation d'intégrité.", SfcResult.Clean)]
    [InlineData("Windows Resource Protection did not find any integrity violations.", SfcResult.Clean)]
    [InlineData("La protection des ressources Windows a trouvé des fichiers corrompus et les a réparés.", SfcResult.Repaired)]
    [InlineData("La protection des ressources Windows a trouvé des fichiers corrompus mais n’a pas pu en réparer certains.", SfcResult.NotRepaired)]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", SfcResult.NotRepaired)]
    [InlineData("Accès refusé", SfcResult.Unknown)]
    public void Interprete_sfc(string output, SfcResult expected) => Assert.Equal(expected, DiagnosticRules.ClassifySfc(output));

    [Theory]
    [InlineData(@"C:\Windows\System32\wscript.exe C:\Users\x\AppData\Roaming\a.vbs", true)]
    [InlineData(@"powershell.exe -w hidden -enc SQBFAFgA", true)]
    [InlineData(@"C:\Users\x\AppData\Local\Temp\abc.exe", true)]
    [InlineData(@"C:\Users\x\AppData\Local\Discord\Update.exe --processStart Discord.exe", false)]
    [InlineData(@"C:\Program Files\Google\Update\GoogleUpdate.exe /ua /installsource scheduler", false)]
    public void Taches_suspectes(string command, bool expected) => Assert.Equal(expected, DiagnosticRules.IsSuspiciousCommand(command));

    [Fact]
    public void Dates_de_correctifs()
    {
        Assert.Equal(new DateTime(2026, 11, 12), DiagnosticRules.ParseHotfixDate("11/12/2026"));
        Assert.Equal(new DateTime(2026, 1, 5), DiagnosticRules.ParseHotfixDate("20260105"));
        Assert.Null(DiagnosticRules.ParseHotfixDate(""));
        Assert.Null(DiagnosticRules.ParseHotfixDate("n'importe quoi"));
    }

    [Fact]
    public void Etat_du_demarrage()
    {
        Assert.True(DiagnosticRules.IsStartupEnabled(null));
        Assert.True(DiagnosticRules.IsStartupEnabled([2, 0, 0]));
        Assert.True(DiagnosticRules.IsStartupEnabled([6, 0]));
        Assert.False(DiagnosticRules.IsStartupEnabled([3, 0]));
        Assert.False(DiagnosticRules.IsStartupEnabled([7, 0]));
    }
}

public class SectionWorstTests
{
    [Fact]
    public void Les_infos_ne_colorent_pas_la_rubrique()
    {
        var s = new DiagnosticSection("w", "Windows", "");
        s.Ok("a", "OK");
        s.Add(Severity.Info, "b", "Installé le …", "");
        Assert.Equal(Severity.Ok, s.Worst);
        s.Add(Severity.Warning, "c", "Redémarrage en attente", "");
        Assert.Equal(Severity.Warning, s.Worst);
    }
}
