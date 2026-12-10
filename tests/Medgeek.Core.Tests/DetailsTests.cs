using Medgeek.Core.Details;
using Xunit;

namespace Medgeek.Core.Tests;

public class DetailsTests
{
    private static byte[] Entry(byte id, byte cur, byte worst, long raw)
    {
        var e = new byte[12];
        e[0] = id; e[3] = cur; e[4] = worst;
        for (int i = 0; i < 6; i++) e[5 + i] = (byte)(raw >> (8 * i));
        return e;
    }

    [Fact]
    public void Decodage_smart()
    {
        var data = new byte[512];
        Entry(5, 100, 100, 0).CopyTo(data, 2);
        Entry(9, 98, 98, 12345).CopyTo(data, 14);
        Entry(194, 70, 55, 0x0000_2D00_0024).CopyTo(data, 26); // 36 °C
        Entry(197, 100, 100, 3).CopyTo(data, 38);
        var thr = new byte[512];
        thr[2] = 5; thr[3] = 10;
        var attrs = SmartParser.Parse(data, thr);
        Assert.Equal(4, attrs.Count);
        Assert.Equal(10, attrs[0].Threshold);
        Assert.Equal("Secteurs réalloués", attrs[0].Name);
        Assert.Equal(12345L, attrs[1].Raw);
        Assert.Equal("36 °C", SmartParser.RawText(attrs[2]));
        Assert.Equal(Severity.Ok, attrs[0].Status);
        Assert.Equal(Severity.Warning, attrs[3].Status);
        Assert.Equal("C2", attrs[2].IdHex);
        var (sev, _) = SmartNames.Verdict(attrs, null);
        Assert.Equal(Severity.Warning, sev);
    }

    [Fact]
    public void Seuil_atteint_critique()
    {
        var a = new SmartAttribute(5, "x", 9, 9, 10, 0);
        Assert.Equal(Severity.Critical, a.Status);
        var (sev, text) = SmartNames.Verdict([], new ReliabilityInfo("NVMe", 40, 80, 95, 100, 0, 0, 10));
        Assert.Equal(Severity.Critical, sev);
        Assert.StartsWith("Mauvais", text);
        Assert.StartsWith("Inconnu", SmartNames.Verdict([], null).Text);
    }

    [Fact]
    public void Licence()
    {
        Assert.Equal("Activé", Licensing.StatusText(1));
        Assert.StartsWith("OEM (clé", Licensing.Channel("Windows(R) Operating System, OEM_DM channel"));
        Assert.StartsWith("Boîte", Licensing.Channel("Windows(R) Operating System, RETAIL channel"));
        var kms = new LicenseInfo("Windows", "Windows(R) Operating System, VOLUME_KMSCLIENT channel", 1, "XXXXX", "127.0.0.2", null);
        Assert.True(Licensing.IsSuspiciousKms(kms));
        Assert.False(Licensing.IsSuspiciousKms(kms with { KmsServer = "kms.entreprise.local" }));
    }

    [Fact]
    public void Cpuid()
    {
        // i9-9900K : famille 6, modèle 9E, révision C (EAX = 0x000906EC)
        var (f, m, s) = CpuId.Decode(0x000906EC);
        Assert.Equal(6, f); Assert.Equal(0x9E, m); Assert.Equal(0xC, s);
        // Ryzen 5 5600X : EAX = 0x00A20F10 → famille 0x19, modèle 0x21
        var (f2, m2, _) = CpuId.Decode(0x00A20F10);
        Assert.Equal(0x19, f2); Assert.Equal(0x21, m2);
    }

    [Fact]
    public void Debit()
    {
        Assert.Equal(80.0, ConnectionVerdict.Mbps(100_000_000, TimeSpan.FromSeconds(10)), 3);
        Assert.Equal(Severity.Critical, ConnectionVerdict.ForDownload(2));
        Assert.Equal(Severity.Ok, ConnectionVerdict.ForLatency(20));
    }
}

public class PilotesTests
{
    private static Medgeek.Core.Details.DriverUpdateInfo U(string hw, DateTime? d) => new("id", "t", "m", "", "MEDIA", d, hw, 0);

    [Fact]
    public void Pertinence_des_pilotes()
    {
        var installed = new Dictionary<string, DateTime?> { ["HDAUDIO\\FUNC_01&VEN_10EC&DEV_0887"] = new DateTime(2020, 1, 1) };
        var missing = new HashSet<string> { "PCI\\VEN_8086&DEV_A2A3&SUBSYS_86941043" };
        Assert.False(Medgeek.Core.Details.DriverSources.Relevance(U("HDAUDIO\\FUNC_01&VEN_10EC&DEV_0887", new DateTime(2016, 6, 3)), installed, missing).Show);
        Assert.True(Medgeek.Core.Details.DriverSources.Relevance(U("HDAUDIO\\FUNC_01&VEN_10EC&DEV_0887", new DateTime(2023, 6, 3)), installed, missing).Show);
        Assert.True(Medgeek.Core.Details.DriverSources.Relevance(U("PCI\\VEN_8086&DEV_A2A3", new DateTime(2016, 1, 1)), installed, missing).Show);
        Assert.False(Medgeek.Core.Details.DriverSources.Relevance(U("USB\\VID_05AC&PID_12A8", new DateTime(2025, 1, 1)), installed, missing).Show);
    }
}
