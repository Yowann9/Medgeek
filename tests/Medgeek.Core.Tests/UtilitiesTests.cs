using Medgeek.Core.Utilities;
using Xunit;

namespace Medgeek.Core.Tests;

public class UtilitiesTests
{
    private static FileEntry F(string p, long size, int day = 1) => new(p, size, new DateTime(2024, 1, day));

    [Fact]
    public void Doublons_par_taille_puis_contenu()
    {
        var files = new[] { F("a", 5_000_000), F("b", 5_000_000), F("c", 7_000_000), F("d", 100), F("e", 100) };
        var bySize = UtilityRules.GroupBySize(files, 1024);
        Assert.Single(bySize); // « d » et « e » sont sous la taille minimale, « c » est seul
        Assert.Equal(2, bySize[0].Count);

        var byHash = UtilityRules.GroupByHash(new[] { F("x", 10), F("y", 10), F("z", 10) }, f => f.Path == "z" ? "B" : "A");
        Assert.Single(byHash);
        Assert.Equal("x,y", string.Join(",", byHash[0].Select(f => f.Path)));

        var g = new DuplicateGroup(10, "A", [F("x", 10), F("y", 10), F("z", 10)]);
        Assert.Equal(20, g.Wasted);
    }

    [Fact]
    public void Exemplaire_garde()
    {
        var keep = UtilityRules.Keeper([F(@"C:\Users\a\Downloads\photo (1).jpg", 10, 5), F(@"C:\Users\a\Pictures\photo.jpg", 10, 2)]);
        Assert.Equal(@"C:\Users\a\Pictures\photo.jpg", keep.Path);
    }

    [Fact]
    public void Candidats_doublons_et_dossiers_vides()
    {
        Assert.True(UtilityRules.IsDuplicateCandidate(@"C:\Users\a\Pictures\photo.jpg"));
        Assert.False(UtilityRules.IsDuplicateCandidate(@"C:\Windows\System32\x.jpg"));
        Assert.False(UtilityRules.IsDuplicateCandidate(@"C:\Users\a\AppData\Local\x.jpg"));
        Assert.False(UtilityRules.IsDuplicateCandidate(@"C:\Users\a\Documents\outil.exe"));

        Assert.True(UtilityRules.IsEmptyFolderCandidate(@"C:\Users\a\Documents\Ancien projet"));
        Assert.False(UtilityRules.IsEmptyFolderCandidate(@"C:\Users\a\Documents"));
        Assert.False(UtilityRules.IsEmptyFolderCandidate(@"C:\Users\a\Downloads"));
        Assert.False(UtilityRules.IsEmptyFolderCandidate(@"C:\Windows\Temp\x"));
        Assert.False(UtilityRules.IsEmptyFolderCandidate(@"D:\Vide"));
    }

    [Fact]
    public void Parts_et_extensions()
    {
        Assert.Equal(0.25, UtilityRules.Share(25, 100));
        Assert.Equal(0, UtilityRules.Share(5, 0));
        Assert.Equal(".MP4", UtilityRules.ExtensionLabel("film.mp4"));
        Assert.Equal("(sans extension)", UtilityRules.ExtensionLabel("README"));

        var root = new FolderNode { Path = "r", Size = 10 };
        root.Children.Add(new FolderNode { Path = "a", Size = 2 });
        root.Children.Add(new FolderNode { Path = "b", Size = 8 });
        UtilityRules.SortBySize(root);
        Assert.Equal("b", root.Children[0].Path);
    }

    [Fact]
    public void Extensions_Firefox_et_Chromium()
    {
        var json = """
            {"addons":[{"id":"ublock@raymondhill.net","type":"extension","active":true,"location":"app-profile","defaultLocale":{"name":"uBlock Origin"}},
                       {"id":"formautofill@mozilla.org","type":"extension","active":true,"location":"app-builtin"},
                       {"id":"fr@dictionaries","type":"dictionary","active":true,"location":"app-profile"}]}
            """;
        var list = FirefoxExtensions.Parse(json);
        Assert.Single(list);
        Assert.Equal("uBlock Origin", list[0].Name);

        var manifest = "{\"name\":\"__MSG_appName__\",\"default_locale\":\"en\"}";
        const string messages = "{\"appName\":{\"message\":\"Traducteur\"}}";
        var name = ChromiumManifest.Name(manifest, l => l == "fr" ? messages : null);
        Assert.Equal("Traducteur", name);
        Assert.Equal("Simple", ChromiumManifest.Name("{\"name\":\"Simple\"}", _ => null));
    }

    [Fact]
    public void Menu_contextuel()
    {
        Assert.Equal("Ouvrir avec Code", ContextMenuRules.DisplayName("VSCode", "Ouvrir avec &Code", null));
        Assert.Equal("7-Zip", ContextMenuRules.DisplayName("7-Zip", "@shell32.dll,-1", null));
        Assert.Equal("{23170F69-40C1-278A-1000-000100020000}", ContextMenuRules.Clsid("7-Zip", "{23170f69-40c1-278a-1000-000100020000}"));
        Assert.Null(ContextMenuRules.Clsid("Rien", ""));
        Assert.True(ContextMenuRules.IsSystemVerb("open"));
        Assert.False(ContextMenuRules.IsSystemVerb("VSCode"));
    }
}
