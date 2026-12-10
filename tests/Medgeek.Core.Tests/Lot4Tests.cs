using Medgeek.Core.Adware;
using Medgeek.Core.Debloat;
using Xunit;

namespace Medgeek.Core.Tests;

public class AlimentationTests
{
    [Fact]
    public void Lecture_de_powercfg_en_francais()
    {
        const string output =
            "\r\nModes de gestion de l'alimentation existants (* Actif)\r\n" +
            "-----------------------------------\r\n" +
            "GUID du mode de gestion de l'alimentation : 381b4222-f694-41f0-9685-ff5bb260df2e  (Utilisation normale) *\r\n" +
            "GUID du mode de gestion de l'alimentation : 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (Performances élevées)\r\n";
        var plans = PowerPlans.ParseList(output);
        Assert.Equal(2, plans.Count);
        Assert.True(plans[0].Active);
        Assert.Equal("Utilisation normale", plans[0].Name);
        Assert.Equal(PowerPlans.HighPerformance, plans[1].Id);
        Assert.False(plans[1].Active);
    }

    [Fact]
    public void Guid_du_mode_duplique()
    {
        var id = PowerPlans.ParseDuplicated("GUID du mode de gestion de l'alimentation : 11111111-2222-3333-4444-555555555555  (Performances optimales)\r\n");
        Assert.Equal(new Guid("11111111-2222-3333-4444-555555555555"), id);
        Assert.Null(PowerPlans.ParseDuplicated("Paramètre non valide."));
    }
}

public class ProfilsDebloatTests
{
    [Fact]
    public void Profils_integres_coherents()
    {
        var catalog = DebloatCatalog.Default();
        var ids = catalog.Select(t => t.Id).ToHashSet();
        var profiles = DebloatProfileStore.BuiltIns(catalog);
        Assert.Equal(4, profiles.Count);
        foreach (var p in profiles)
        {
            Assert.NotEmpty(p.TweakIds);
            Assert.True(p.TweakIds.All(ids.Contains));
            Assert.True(p.BuiltIn);
        }
        var gamer = profiles.First(p => p.Name == "Joueur");
        Assert.Contains("ui.mouseaccel", gamer.TweakIds);
        Assert.DoesNotContain(gamer.TweakIds, id => id == "perf.xbox");
        var minimal = profiles.First(p => p.Name == "Minimal");
        Assert.True(minimal.TweakIds.Count < profiles.First(p => p.Name == "Recommandé").TweakIds.Count);
    }

    [Fact]
    public void Enregistrement_et_relecture()
    {
        var dir = Path.Combine(Path.GetTempPath(), "medgeek-profils-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DebloatProfileStore(dir);
            store.Save(new DebloatProfile { Name = "PC bureau / client", TweakIds = ["priv.adid", "wu.noreboot"] });
            var loaded = Assert.Single(store.LoadCustom());
            Assert.Equal("PC bureau / client", loaded.Name);
            Assert.Equal(2, loaded.TweakIds.Count);
            Assert.False(loaded.BuiltIn);
            store.Delete("PC bureau / client");
            Assert.Empty(store.LoadCustom());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("Client: Dupont?", "Client_ Dupont_")]
    [InlineData("   ", "profil")]
    public void Nom_de_fichier_sur(string name, string expected) => Assert.Equal(expected, DebloatProfileStore.SafeFileName(name));

    [Fact]
    public void Nouveaux_reglages_presents()
    {
        var ids = DebloatCatalog.Default().Select(t => t.Id).ToList();
        foreach (var id in new[] { "wu.noreboot", "wu.p2p", "priv.edge", "perf.gpusched", "ui.stickykeys" }) Assert.Contains(id, ids);
        Assert.Equal("Windows Update", DebloatCatalog.CategoryTitle(DebloatCategory.MiseAJour));
    }
}

public class ReparationsTests
{
    [Fact]
    public void Proxy_winhttp()
    {
        // Connexion directe : version 0x18, compteur, drapeau 1, longueur 0
        var direct = new byte[] { 0x18, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        Assert.Null(RepairCatalog.WinHttpProxy(direct));
        var proxy = "127.0.0.1:8888"u8.ToArray();
        var data = new byte[16 + proxy.Length + 4];
        data[0] = 0x18; data[8] = 3;
        BitConverter.GetBytes(proxy.Length).CopyTo(data, 12);
        proxy.CopyTo(data, 16);
        Assert.Equal("127.0.0.1:8888", RepairCatalog.WinHttpProxy(data));
        Assert.Null(RepairCatalog.WinHttpProxy(null));
    }

    [Fact]
    public void Fournisseurs_winsock()
    {
        var packed = new byte[400];
        "%SystemRoot%\\system32\\mswsock.dll"u8.ToArray().CopyTo(packed, 0);
        var path = RepairCatalog.WinsockProviderPath(packed)!;
        Assert.True(RepairCatalog.IsWindowsWinsockProvider(path));
        Assert.False(RepairCatalog.IsWindowsWinsockProvider(@"C:\Program Files\BadLsp\lsp.dll"));
    }

    [Fact]
    public void Strategies_posees_par_medgeek_conservees()
    {
        var kept = RepairCatalog.MedgeekPolicyValues();
        Assert.False(RepairCatalog.ShouldRemovePolicy(@"SOFTWARE\Policies\Microsoft\Edge", "HubsSidebarEnabled", kept));
        Assert.True(RepairCatalog.ShouldRemovePolicy(@"SOFTWARE\Policies\Microsoft\Edge", "HomepageLocation", kept));
        Assert.True(RepairCatalog.ShouldRemovePolicy(@"SOFTWARE\Policies\Google\Chrome", "HubsSidebarEnabled", kept));
    }

    [Fact]
    public void Hosts_d_origine_sans_entree()
    {
        Assert.Empty(AdwareRules.CustomHostsEntries(RepairCatalog.DefaultHosts));
        Assert.Equal(8, RepairCatalog.All().Count);
    }

    [Fact]
    public void Mise_a_niveau_des_regles()
    {
        var file = new AdwareRuleSet { Version = 1, Regles = [new AdwareRule { Id = "wavebrowser", Nom = "Modifiée par le technicien" }] };
        var defaults = AdwareDefaults.Rules();
        Assert.True(AdwareRules.UpgradeRules(file, defaults));
        Assert.Equal(defaults.Version, file.Version);
        Assert.Equal("Modifiée par le technicien", file.Regles.First(r => r.Id == "wavebrowser").Nom);
        Assert.Contains(file.Regles, r => r.Id == "oem.mcafee");
        Assert.False(AdwareRules.UpgradeRules(file, defaults));
    }

    [Fact]
    public void Regles_constructeurs()
    {
        var rules = AdwareDefaults.Rules().Regles;
        var hp = rules.First(r => r.Id == "oem.hp");
        Assert.True(AdwareRules.MatchesAny(hp.Programmes, "HP JumpStart Bridge"));
        Assert.False(AdwareRules.MatchesAny(hp.Programmes, "HP System Event Utility"));
        var mcafee = rules.First(r => r.Id == "oem.mcafee");
        Assert.True(AdwareRules.MatchesAny(mcafee.Programmes, "McAfee LiveSafe"));
        Assert.False(AdwareRules.MatchesAny(mcafee.Programmes, "McAfee WebAdvisor"));
    }
}

public class DetournementTests
{
    [Theory]
    [InlineData("HomepageLocation", true)]
    [InlineData("ExtensionInstallForcelist", true)]
    [InlineData("DefaultSearchProviderSearchURL", true)]
    [InlineData("HubsSidebarEnabled", false)]
    [InlineData("StartupBoostEnabled", false)]
    public void Strategies_de_detournement(string name, bool hijack) => Assert.Equal(hijack, RepairCatalog.IsHijackPolicy(name));
}
