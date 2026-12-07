using Medgeek.Core.Maintenance;
using Medgeek.Core.Software;
using Xunit;

namespace Medgeek.Core.Tests;

public class MaintenanceRulesTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT", "C:\\Program Files\\App\\unins000.exe", "/SILENT")]
    [InlineData("C:\\Program Files\\App\\uninstall.exe --remove", "C:\\Program Files\\App\\uninstall.exe", "--remove")]
    [InlineData("MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}", "MsiExec.exe", "/I{12345678-1234-1234-1234-1234567890AB}")]
    [InlineData("C:\\Tools\\a.exe", "C:\\Tools\\a.exe", "")]
    [InlineData("", "", "")]
    public void Separe_exe_et_arguments(string cmd, string exe, string args)
    {
        var (e, a) = MaintenanceRules.SplitCommand(cmd);
        Assert.Equal(exe, e);
        Assert.Equal(args, a);
    }

    [Fact]
    public void Code_produit_msi()
    {
        Assert.Equal("{12345678-1234-1234-1234-1234567890AB}", MaintenanceRules.MsiProductCode("MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}"));
        Assert.Null(MaintenanceRules.MsiProductCode("uninstall.exe"));
    }

    [Fact]
    public void Valeur_startup_approved()
    {
        var on = MaintenanceRules.StartupApprovedValue(true, DateTime.UtcNow);
        var off = MaintenanceRules.StartupApprovedValue(false, new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(12, on.Length);
        Assert.Equal(2, on[0]);
        Assert.Equal(3, off[0]);
        Assert.True(Medgeek.Core.Diagnostics.DiagnosticRules.IsStartupEnabled(on));
        Assert.False(Medgeek.Core.Diagnostics.DiagnosticRules.IsStartupEnabled(off));
        Assert.Equal(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc(), BitConverter.ToInt64(off, 4));
    }

    [Theory]
    [InlineData("C:\\Windows", true)]
    [InlineData("C:\\Users\\", true)]
    [InlineData("C:\\Users\\Paul\\Desktop", true)]
    [InlineData("C:\\Windows\\Temp", false)]
    [InlineData("C:\\Users\\Paul\\AppData\\Local\\Temp", false)]
    public void Chemins_proteges(string path, bool expected) => Assert.Equal(expected, MaintenanceRules.IsProtectedPath(path));
}

public class SoftwareTests
{
    [Fact]
    public void Catalogue_par_defaut_coherent()
    {
        var c = SoftwareCatalog.Default();
        Assert.True(c.Apps.Count >= 40);
        Assert.Equal(c.Apps.Count, c.Apps.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // Chaque logiciel d'un pack existe dans le catalogue
        foreach (var pack in c.Packs)
            foreach (var id in pack.Ids)
                Assert.Contains(id, c.Apps.Select(a => a.Id));
    }

    [Fact]
    public void Catalogue_cree_puis_relu()
    {
        var dir = Directory.CreateTempSubdirectory("medgeek");
        var path = Path.Combine(dir.FullName, "catalogue.json");
        var c = SoftwareCatalog.Load(path);
        Assert.True(File.Exists(path));
        c.Packs.Add(new SoftwarePack { Name = "Test", Ids = ["7zip.7zip"] });
        SoftwareCatalog.TrySave(path, c);
        Assert.Contains("Test", SoftwareCatalog.Load(path).Packs.Select(p => p.Name));
    }

    [Fact]
    public void Lit_un_export_winget()
    {
        var json = """
        { "Sources": [ { "Packages": [ { "PackageIdentifier": "Google.Chrome" }, { "PackageIdentifier": "7zip.7zip" } ],
                         "SourceDetails": { "Name": "winget" } } ] }
        """;
        var ids = WingetOutput.ParseExportedIds(json);
        Assert.Contains("google.chrome", ids);
        Assert.Equal(2, ids.Count);
    }

    [Theory]
    [InlineData("  ██████████▒▒▒▒  45%", 45)]
    [InlineData("  ███  12.5 MB / 50.0 MB", 25)]
    [InlineData("Téléchargement…", null)]
    public void Progression_winget(string tail, int? expected) => Assert.Equal(expected, WingetOutput.LastPercent(tail));

    [Theory]
    [InlineData(0, "Installé", true)]
    [InlineData(unchecked((int)0x8A150061), "Déjà installé", true)]
    [InlineData(unchecked((int)0x8A150107), "Connexion internet requise", false)]
    [InlineData(1603, "Échec (code 0x00000643)", false)]
    public void Codes_winget(int code, string message, bool success)
    {
        Assert.Equal(message, WingetOutput.Describe(code));
        Assert.Equal(success, WingetOutput.IsSuccess(code));
    }
}
