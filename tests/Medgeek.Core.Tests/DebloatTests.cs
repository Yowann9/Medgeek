using Medgeek.Core.Debloat;
using Medgeek.Core.Maintenance;
using Xunit;

namespace Medgeek.Core.Tests;

public class DebloatTests
{
    [Theory]
    [InlineData("king.com.CandyCrushSaga", "king.com.*", true)]
    [InlineData("KING.COM.CandyCrushSodaSaga", "king.com.*", true)]
    [InlineData("Microsoft.BingNews", "Microsoft.BingNews", true)]
    [InlineData("Microsoft.BingNewsPlus", "Microsoft.BingNews", false)]
    [InlineData("4DF9E0F8.Netflix", "*.Netflix", true)]
    [InlineData("Microsoft.WindowsCalculator", "*.Netflix", false)]
    [InlineData("Microsoft.BingNews", "", false)]
    [InlineData("a.b(c)", "a.b(c)", true)]
    public void Motif_de_paquet(string name, string pattern, bool expected) =>
        Assert.Equal(expected, DebloatRules.MatchesPattern(name, pattern));

    [Fact]
    public void Valeur_DWord_comparee()
    {
        Assert.True(DebloatRules.ValueMatches(RegKind.DWord, "0", 0));
        Assert.False(DebloatRules.ValueMatches(RegKind.DWord, "0", 1));
        Assert.False(DebloatRules.ValueMatches(RegKind.DWord, "0", "0")); // type différent
        Assert.False(DebloatRules.ValueMatches(RegKind.DWord, "0", null));
        Assert.True(DebloatRules.ValueMatches(RegKind.DWord, "4294967295", -1));
        Assert.True(DebloatRules.ValueMatches(RegKind.DWord, "0x10", 16));
    }

    [Fact]
    public void Valeur_texte_comparee()
    {
        Assert.True(DebloatRules.ValueMatches(RegKind.String, "", ""));
        Assert.False(DebloatRules.ValueMatches(RegKind.String, "", null));
        Assert.False(DebloatRules.ValueMatches(RegKind.String, "a", "A"));
    }

    [Theory]
    [InlineData("12", true, 12)]
    [InlineData("0xFF", true, 255)]
    [InlineData("-1", true, -1)]
    [InlineData("abc", false, 0)]
    [InlineData("99999999999", false, 0)]
    public void Lecture_DWord(string text, bool ok, int expected)
    {
        Assert.Equal(ok, DebloatRules.TryParseDWord(text, out var v));
        Assert.Equal(expected, v);
    }

    [Fact]
    public void Etat_combine()
    {
        Assert.Equal(TweakState.Applique, DebloatRules.Combine([true, true, null]));
        Assert.Equal(TweakState.NonApplique, DebloatRules.Combine([false, null, false]));
        Assert.Equal(TweakState.Partiel, DebloatRules.Combine([true, false]));
        Assert.Equal(TweakState.NonConcerne, DebloatRules.Combine([null, null]));
        Assert.Equal(TweakState.NonConcerne, DebloatRules.Combine([]));
    }

    [Fact]
    public void Codage_des_valeurs_d_origine_aller_retour()
    {
        Assert.Equal(42, (int)DebloatRules.DecodeValue("DWord", DebloatRules.EncodeValue(42)));
        Assert.Equal(-5, (int)DebloatRules.DecodeValue("DWord", DebloatRules.EncodeValue(-5)));
        Assert.Equal(1L << 40, (long)DebloatRules.DecodeValue("QWord", DebloatRules.EncodeValue(1L << 40)));
        Assert.Equal("%SystemRoot%\\x", (string)DebloatRules.DecodeValue("ExpandString", DebloatRules.EncodeValue("%SystemRoot%\\x")));
        var bin = (byte[])DebloatRules.DecodeValue("Binary", DebloatRules.EncodeValue(new byte[] { 0x02, 0xAB, 0x00 }));
        Assert.Equal("02AB00", Convert.ToHexString(bin));
        var multi = (string[])DebloatRules.DecodeValue("MultiString", DebloatRules.EncodeValue(new[] { "a", "b c" }));
        Assert.Equal(2, multi.Length);
        Assert.Equal("b c", multi[1]);
        Assert.Equal(0, ((string[])DebloatRules.DecodeValue("MultiString", "")).Length);
    }

    [Fact]
    public void Windows_11()
    {
        Assert.False(DebloatRules.IsWindows11(19045));
        Assert.True(DebloatRules.IsWindows11(22000));
        Assert.True(DebloatRules.IsWindows11(26100));
        var t = DebloatCatalog.Default().First(x => x.Windows11Only);
        Assert.False(DebloatRules.AppliesTo(t, 19045));
        Assert.True(DebloatRules.AppliesTo(t, 26100));
    }

    [Fact]
    public void Catalogue_coherent()
    {
        var catalog = DebloatCatalog.Default();
        Assert.True(catalog.Count >= 30);
        Assert.Equal(catalog.Count, catalog.Select(t => t.Id).Distinct().Count());
        foreach (var t in catalog)
        {
            Assert.NotEmpty(t.Actions);
            Assert.False(string.IsNullOrWhiteSpace(t.Title));
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            // Un réglage à risque n'est jamais coché d'office et explique pourquoi
            if (t.Risk != RiskLevel.Faible)
            {
                Assert.False(t.Recommended);
                Assert.NotNull(t.Warning);
            }
            foreach (var a in t.Actions)
            {
                switch (a)
                {
                    case RegistryValueAction r:
                        Assert.True(DebloatRules.IsValidKeyPath(r.Key));
                        if (r.Kind == RegKind.DWord) Assert.True(DebloatRules.TryParseDWord(r.Data, out _));
                        break;
                    case ServiceStartAction s:
                        Assert.False(DebloatRules.IsProtectedService(s.Service));
                        break;
                    case ScheduledTaskAction st:
                        Assert.True(st.TaskPath.StartsWith('\\'));
                        break;
                    case AppxRemoveAction ap:
                        Assert.False(string.IsNullOrWhiteSpace(ap.PackagePattern));
                        Assert.True(ap.PackagePattern != "*");
                        break;
                }
                Assert.False(string.IsNullOrWhiteSpace(a.Describe()));
            }
        }
    }

    [Fact]
    public void Applications_essentielles_jamais_ciblees()
    {
        // Le Store, la calculatrice, les photos, le lecteur multimédia… ne doivent correspondre à aucun motif
        string[] essentials =
        [
            "Microsoft.WindowsStore", "Microsoft.WindowsCalculator", "Microsoft.Windows.Photos",
            "Microsoft.ZuneMusic", "Microsoft.DesktopAppInstaller", "Microsoft.WindowsTerminal",
            "Microsoft.ScreenSketch", "Microsoft.WindowsNotepad", "Microsoft.Paint", "Microsoft.SecHealthUI",
            "Microsoft.XboxGameCallableUI", "Microsoft.GamingApp", "MSTeams", "Microsoft.WindowsCamera",
            "Microsoft.VCLibs.140.00", "Microsoft.UI.Xaml.2.8", "Microsoft.YourPhone", "Microsoft.MicrosoftEdge.Stable",
        ];
        var patterns = DebloatCatalog.Default().SelectMany(t => t.Actions).OfType<AppxRemoveAction>().Select(a => a.PackagePattern).ToList();
        foreach (var app in essentials)
            Assert.False(patterns.Any(p => DebloatRules.MatchesPattern(app, p)));
    }

    [Fact]
    public void Services_proteges()
    {
        Assert.True(DebloatRules.IsProtectedService("WinDefend"));
        Assert.True(DebloatRules.IsProtectedService(" wuauserv "));
        Assert.False(DebloatRules.IsProtectedService("DiagTrack"));
    }

    [Fact]
    public void Chemins_de_cle()
    {
        Assert.True(DebloatRules.IsValidKeyPath(@"Software\Microsoft\X"));
        Assert.False(DebloatRules.IsValidKeyPath(@"HKEY_CURRENT_USER\Software"));
        Assert.False(DebloatRules.IsValidKeyPath(@"\Software"));
        Assert.False(DebloatRules.IsValidKeyPath(@"Software\\X"));
        Assert.False(DebloatRules.IsValidKeyPath(""));
    }

    [Fact]
    public void Seance_serialisee_aller_retour()
    {
        var session = new UndoSession
        {
            Id = DebloatRules.SessionId(new DateTime(2026, 12, 7, 20, 30, 15)),
            Date = new DateTime(2026, 12, 7, 20, 30, 15),
            Machine = "PC", User = "Yo",
            Tweaks = ["Télémétrie"],
            Entries =
            [
                new RegistryUndo { TweakId = "a", Hive = RegHive.LocalMachine, Key = @"SOFTWARE\X", Name = "V", Existed = true, OriginalKind = "DWord", OriginalData = "1" },
                new RegistryUndo { TweakId = "b", Hive = RegHive.CurrentUser, Key = @"Software\Y\Z", Name = "", CreatedKey = @"Software\Y" },
                new ServiceUndo { TweakId = "c", Service = "DiagTrack", OriginalStart = 2, OriginalDelayed = true, Restored = true },
                new TaskUndo { TweakId = "d", TaskPath = @"\Microsoft\T", OriginalEnabled = true },
                new AppxUndo { TweakId = "e", PackageName = "Microsoft.BingNews", PackageFullName = "Microsoft.BingNews_1.0_x64__8wekyb3d8bbwe",
                               InstallLocation = @"C:\Program Files\WindowsApps\x", StoreId = "9WZDNCRFHVFW", DisplayName = "Actualités" },
            ],
        };
        Assert.Equal("20261207-203015", session.Id);
        var json = UndoStore.Serialize(session);
        Assert.Contains("\"type\": \"registre\"", json);
        Assert.Contains("Télémétrie", json); // accents lisibles dans le fichier

        var back = UndoStore.Deserialize(json)!;
        Assert.Equal(5, back.Entries.Count);
        var r0 = (RegistryUndo)back.Entries[0];
        Assert.Equal(RegHive.LocalMachine, r0.Hive);
        Assert.Equal("1", r0.OriginalData);
        Assert.Equal(@"Software\Y", ((RegistryUndo)back.Entries[1]).CreatedKey);
        Assert.True(((ServiceUndo)back.Entries[2]).Restored);
        Assert.True(((ServiceUndo)back.Entries[2]).OriginalDelayed);
        Assert.Equal("9WZDNCRFHVFW", ((AppxUndo)back.Entries[4]).StoreId);
        Assert.False(back.FullyRestored);
    }

    [Fact]
    public void Magasin_de_seances_sur_disque()
    {
        var dir = Path.Combine(Path.GetTempPath(), "medgeek-undo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new UndoStore(dir);
            store.Save(new UndoSession { Id = "20260101-100000", Date = new DateTime(2026, 1, 1, 10, 0, 0) });
            store.Save(new UndoSession { Id = "20260102-100000", Date = new DateTime(2026, 1, 2, 10, 0, 0),
                Entries = [new TaskUndo { TweakId = "x", TaskPath = @"\A", OriginalEnabled = true }] });
            Directory.CreateDirectory(Path.Combine(dir, "abime"));
            File.WriteAllText(Path.Combine(dir, "abime", UndoStore.FileName), "{ pas du json");

            var all = store.LoadAll();
            Assert.Equal(2, all.Count);
            Assert.Equal("20260102-100000", all[0].Id); // plus récente d'abord
            Assert.True(all[1].FullyRestored);           // séance vide : rien à annuler
            Assert.False(all[0].FullyRestored);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
