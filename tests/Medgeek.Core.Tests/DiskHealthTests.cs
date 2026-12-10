using Medgeek.Core.Details;
using Xunit;

namespace Medgeek.Core.Tests;

public class DiskHealthTests
{
    private static SmartAttribute A(int id, int cur, long raw, int thr = 0) => new(id, "", cur, cur, thr, raw);

    [Fact]
    public void Disque_dur_sain()
    {
        var r = DiskHealth.Compute([A(3, 138, 4091), A(5, 200, 0, 140), A(9, 84, 11992), A(197, 200, 0)], null);
        Assert.False(r.IsSsd);
        Assert.Equal(100, r.Percent);
        Assert.Equal("Bon", r.State);
        Assert.Contains("an(s)", r.Lifetime);
    }

    [Fact]
    public void Disque_dur_secteurs_realloues()
    {
        var r = DiskHealth.Compute([A(3, 138, 4091), A(5, 100, 40, 36), A(9, 84, 30000), A(197, 200, 2)], null);
        Assert.Equal("Prudence", r.State);
        Assert.True(r.Percent < 80);
        Assert.Contains("réalloué", r.Explanation);
    }

    [Fact]
    public void Seuil_atteint_mauvais()
    {
        var r = DiskHealth.Compute([A(3, 138, 1), A(5, 30, 2000, 36)], null);
        Assert.Equal("Mauvais", r.State);
        Assert.Equal(Severity.Critical, r.Severity);
    }

    [Fact]
    public void Ssd_nvme_par_usure_windows()
    {
        var r = DiskHealth.Compute([], new ReliabilityInfo("Crucial P1", 30, 70, 12, 8760, 0, 0, 100));
        Assert.True(r.IsSsd);
        Assert.Equal(88, r.Percent);
        Assert.Equal("Bon", r.State);
        Assert.Contains("an", r.Lifetime);
    }

    [Fact]
    public void Ssd_sata_attribut_231()
    {
        var r = DiskHealth.Compute([A(231, 45, 0), A(9, 100, 20000), A(241, 100, 40_000_000_000)], null);
        Assert.True(r.IsSsd);
        Assert.Equal(45, r.Percent);
        Assert.Equal("Prudence", r.State);
        Assert.NotNull(r.WrittenTb);
    }

    [Fact]
    public void Inconnu_sans_donnees() => Assert.Null(DiskHealth.Compute([], null).Percent);
}
