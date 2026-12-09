using System.Text.Json;
using Medgeek.Core.Adware;
using Xunit;

namespace Medgeek.Core.Tests;

public class AdwareTests
{
    private static readonly Dictionary<string, string> Env = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LOCALAPPDATA"] = @"C:\Users\Jo\AppData\Local",
        ["APPDATA"] = @"C:\Users\Jo\AppData\Roaming",
        ["TEMP"] = @"C:\Users\Jo\AppData\Local\Temp",
        ["PUBLIC"] = @"C:\Users\Public",
        ["PROGRAMDATA"] = @"C:\ProgramData",
    };

    [Fact]
    public void Motifs_regex_insensibles_a_la_casse()
    {
        Assert.True(AdwareRules.MatchesAny([@"^Wave ?Browser"], "WAVE BROWSER"));
        Assert.True(AdwareRules.MatchesAny(["Mindspark"], "Mindspark Interactive Network"));
        Assert.False(AdwareRules.MatchesAny([@"^Hola\b"], "Holager"));
        Assert.False(AdwareRules.MatchesAny(["x"], null));
        Assert.False(AdwareRules.MatchesAny(["(invalide"], "(invalide")); // motif cassé ignoré, pas d'exception
    }

    [Fact]
    public void Variables_de_chemin()
    {
        Assert.Equal(@"C:\Users\Jo\AppData\Local\WaveBrowser", AdwareRules.ExpandPath(@"%LOCALAPPDATA%\WaveBrowser", Env));
        Assert.Equal(@"C:\Users\Jo\AppData\Local\X", AdwareRules.ExpandPath(@"%localappdata%\X", Env));
        var unresolved = AdwareRules.ExpandPath(@"%INCONNUE%\X", Env);
        Assert.True(AdwareRules.HasUnresolvedVariable(unresolved));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "http://pub.example/?q=1", "http://pub.example/?q=1")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--profile-directory=Default www.recherche-piege.com", "www.recherche-piege.com")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "--profile-directory=Default", null)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "--profile-directory=Default --app-id=abc --app-url=https://x", null)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "--app=https://mail.google.com", null)]
    [InlineData(@"C:\Windows\notepad.exe", "https://x.com", null)]
    [InlineData("", "", null)]
    public void Raccourci_detourne(string target, string args, string? expected) =>
        Assert.Equal(expected, AdwareRules.HijackedShortcutUrl(target, args));

    [Theory]
    [InlineData(@"C:\Users\Jo\AppData\Local\Temp\x.exe", true)]
    [InlineData(@"C:\Users\Jo\AppData\Roaming\abc\abc.exe", true)]
    [InlineData(@"""C:\Users\Jo\AppData\Local\Prog\p.exe""", true)]
    [InlineData(@"C:\ProgramData\Bizarre\x.exe", true)]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\x.exe", false)]
    [InlineData(@"C:\Program Files\App\app.exe", false)]
    [InlineData(@"C:\Users\Jo\AppData\LocalX\a.exe", false)]
    public void Emplacements_modifiables_par_l_utilisateur(string path, bool expected) =>
        Assert.Equal(expected, AdwareRules.IsUserWritableLocation(path, Env));

    [Theory]
    [InlineData(@"""C:\Program Files\A B\a.exe"" -silent", @"C:\Program Files\A B\a.exe")]
    [InlineData(@"C:\Prog\b.exe --start", @"C:\Prog\b.exe")]
    [InlineData(@"C:\Prog\Mon Appli\b.EXE /x", @"C:\Prog\Mon Appli\b.EXE")]
    [InlineData("rundll32 x.dll,Entry", "rundll32")]
    public void Executable_d_une_commande(string command, string expected) =>
        Assert.Equal(expected, AdwareRules.ExecutableOf(command));

    [Fact]
    public void Fichier_hosts()
    {
        var content = "# commentaire\r\n127.0.0.1 localhost\r\n::1 localhost\r\n\r\n0.0.0.0 pub.tracker.net # bloqueur\r\n10.1.2.3   www.google.com\r\n";
        var entries = AdwareRules.CustomHostsEntries(content);
        Assert.Equal(2, entries.Count);
        Assert.Equal("0.0.0.0 pub.tracker.net", entries[0]);
        Assert.False(AdwareRules.IsSensitiveHostsEntry(entries[0]));
        Assert.True(AdwareRules.IsSensitiveHostsEntry(entries[1]));
        Assert.True(AdwareRules.IsSensitiveHostsEntry("0.0.0.0 www.malwarebytes.com"));
        Assert.Empty(AdwareRules.CustomHostsEntries(""));
    }

    [Fact]
    public void Extensions_Chromium()
    {
        var json = """
        {"extensions":{"settings":{
          "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa":{"location":1,"from_webstore":true,"manifest":{"name":"Bloqueur"},"state":1},
          "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb":{"location":7,"manifest":{"name":"Recherche Plus"}},
          "cccccccccccccccccccccccccccccccc":{"location":5},
          "dddddddddddddddddddddddddddddddd":{"location":4,"state":0}
        }}}
        """;
        var list = AdwareRules.ParseChromiumExtensions(json);
        Assert.Equal(3, list.Count); // composant (5) ignoré
        Assert.Equal("Bloqueur", list[0].Name);
        Assert.True(list[0].FromWebstore);
        Assert.Equal(7, list[1].Location);
        Assert.False(list[2].Enabled);
        Assert.Empty(AdwareRules.ParseChromiumExtensions("{ pas du json"));
        Assert.Empty(AdwareRules.ParseChromiumExtensions("{}"));
        Assert.True(AdwareRules.IsExtensionId("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.False(AdwareRules.IsExtensionId("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz"));
    }

    [Fact]
    public void Extension_imposee()
    {
        var official = AdwareRules.ParseForcedExtension("abcdefghijklmnopabcdefghijklmnop;https://clients2.google.com/service/update2/crx");
        Assert.True(official.Official);
        Assert.Equal("abcdefghijklmnopabcdefghijklmnop", official.Id);
        var rogue = AdwareRules.ParseForcedExtension("abcdefghijklmnopabcdefghijklmnop;http://update.pub-xyz.com/crx.xml");
        Assert.False(rogue.Official);
        Assert.Equal("http://update.pub-xyz.com/crx.xml", rogue.UpdateUrl);
    }

    private static Detection D(string name, string location, DetectionKind kind = DetectionKind.Tache) => new()
    {
        Kind = kind, Name = name, Location = location, Severity = Severity.Warning, Source = "test",
    };

    [Fact]
    public void Liste_blanche()
    {
        var wl = AdwareDefaults.WhitelistDefaults();
        Assert.True(AdwareRules.IsWhitelisted(D("Tâche planifiée suspecte", @"\Winhance\BloatRemoval"), wl));
        Assert.False(AdwareRules.IsWhitelisted(D("Tâche planifiée suspecte", @"\Wavesor\Update"), wl));

        var d = D("Proxy activé", @"HKEY_CURRENT_USER\Software\X", DetectionKind.ValeurRegistre) with { ValueName = "ProxyEnable" };
        wl.Entrees.Add(AdwareRules.ExactEntry(d, "Proxy de l'entreprise"));
        Assert.True(AdwareRules.IsWhitelisted(d, wl));
        // L'entrée exacte ne couvre pas une autre valeur de la même clé
        Assert.False(AdwareRules.IsWhitelisted(d with { ValueName = "AutoConfigURL" }, wl));
    }

    [Fact]
    public void Regles_par_defaut_valides()
    {
        var set = AdwareDefaults.Rules();
        Assert.True(set.Regles.Count >= 15);
        Assert.Equal(set.Regles.Count, set.Regles.Select(r => r.Id).Distinct().Count());
        foreach (var r in set.Regles)
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Nom));
            foreach (var p in r.Programmes.Concat(r.Editeurs).Concat(r.Taches).Concat(r.Services).Concat(r.Demarrage))
                _ = new System.Text.RegularExpressions.Regex(p); // compile sans erreur
            foreach (var path in r.Dossiers.Concat(r.Fichiers))
                Assert.StartsWith("%", path); // toujours relatif à une variable, jamais un chemin absolu figé
        }
        // Aucune règle ne vise un logiciel courant et légitime
        string[] legit = ["Google Chrome", "Microsoft Edge", "Mozilla Firefox", "Opera", "Brave", "7-Zip", "VLC media player",
                          "Discord", "Steam", "Microsoft Office Professional Plus 2021", "AnyDesk", "Malwarebytes", "CCleaner",
                          "Avast Free Antivirus", "Adobe Acrobat Reader", "Spotify", "WhatsApp", "NVIDIA App", "Logitech G HUB",
                          "Holaf Editor", "Wave Link", "Shift Scheduler"];
        foreach (var name in legit)
            Assert.DoesNotContain(set.Regles, r => AdwareRules.MatchesAny(r.Programmes, name));
    }

    [Fact]
    public void Regles_json_aller_retour()
    {
        var json = JsonSerializer.Serialize(AdwareDefaults.Rules(), AdwareRules.JsonOptions);
        Assert.Contains("\"gravite\": \"Critical\"", json);
        var back = JsonSerializer.Deserialize<AdwareRuleSet>(json, AdwareRules.JsonOptions)!;
        Assert.Equal(AdwareDefaults.Rules().Regles.Count, back.Regles.Count);
        Assert.Equal(Severity.Critical, back.Regles[0].Gravite);
    }

    [Fact]
    public void Fichiers_de_regles_crees_et_relus()
    {
        var dir = Path.Combine(Path.GetTempPath(), "medgeek-adw-" + Guid.NewGuid().ToString("N"));
        try
        {
            var rulesPath = Path.Combine(dir, "regles-adware.json");
            var set = AdwareRules.LoadRules(rulesPath);
            Assert.True(File.Exists(rulesPath));
            Assert.NotEmpty(set.Regles);

            // Règle ajoutée à la main (avec commentaire et virgule finale, tolérés)
            File.WriteAllText(rulesPath, """
                { "version": 2, // ajout du technicien
                  "regles": [ { "id": "test", "nom": "Truc", "gravite": "Info", "programmes": ["^Truc$"], }, ] }
                """);
            var custom = AdwareRules.LoadRules(rulesPath);
            Assert.Single(custom.Regles);
            Assert.Equal(Severity.Info, custom.Regles[0].Gravite);

            // Fichier abîmé : règles intégrées, sans planter
            File.WriteAllText(rulesPath, "{ abîmé");
            Assert.NotEmpty(AdwareRules.LoadRules(rulesPath).Regles);

            var wl = AdwareRules.LoadWhitelist(Path.Combine(dir, "liste-blanche.json"));
            Assert.Contains(wl.Entrees, e => e.Motif == "Winhance");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Quarantaine_serialisee()
    {
        var s = new QuarantineSession
        {
            Id = "20261209-160000", Date = new DateTime(2026, 12, 9, 16, 0, 0), Machine = "PC", User = "Jo",
            Items =
            [
                new ProgramRemoval { DetectionName = "Wave", Program = "Wave Browser", ExitCode = 0 },
                new FileQuarantine { DetectionName = "Wave", OriginalPath = @"C:\a", StoredPath = @"C:\q\a", IsDirectory = true },
                new RegistryQuarantine { DetectionName = "Wave", KeyPath = @"HKEY_CURRENT_USER\Software\W", RegFile = @"C:\q\1.reg" },
                new TaskQuarantine { DetectionName = "Wave", TaskPath = @"\Wavesor", XmlFile = @"C:\q\t.xml", Restored = true },
                new ServiceQuarantine { DetectionName = "S", Service = "Seg", OriginalStart = 2, OriginalDelayed = true },
                new ShortcutQuarantine { DetectionName = "R", ShortcutPath = @"C:\Users\Jo\Desktop\Chrome.lnk", BackupFile = @"C:\q\c.lnk" },
            ],
        };
        var back = QuarantineStore.Deserialize(QuarantineStore.Serialize(s))!;
        Assert.Equal(6, back.Items.Count);
        Assert.False(back.Items[0].Restorable);   // une désinstallation ne se restaure pas
        Assert.True(((FileQuarantine)back.Items[1]).IsDirectory);
        Assert.True(back.Items[3].Restored);
        Assert.False(back.FullyRestored);
        foreach (var i in back.Items) i.Restored = true;
        Assert.True(back.FullyRestored);
    }

    [Fact]
    public void Cle_de_detection_stable()
    {
        var a = D("X", @"HKEY_CURRENT_USER\Run", DetectionKind.Demarrage) with { ValueName = "Truc" };
        var b = a with { Name = "Autre nom", Severity = Severity.Critical };
        Assert.Equal(a.Key, b.Key);
        Assert.NotEqual(a.Key, (a with { ValueName = "Bidule" }).Key);
        Assert.True(a.CanAct);
        Assert.False(D("Hosts", "hosts", DetectionKind.Hosts).CanAct);
    }
}

public class SondesNonBrancheesTests
{
    private static Medgeek.Core.Sensors.SensorReading R(string name, double v, double mn, double mx,
        Medgeek.Core.Sensors.HardwareCategory cat = Medgeek.Core.Sensors.HardwareCategory.Motherboard) =>
        new("id", "Nuvoton NCT6793D", cat, name, Medgeek.Core.Sensors.SensorKind.Temperature, v, mn, mx);

    [Fact]
    public void Entree_figee_impossible_grisee()
    {
        var eval = new Medgeek.Core.Sensors.ThresholdEvaluator(Medgeek.Core.Sensors.ThresholdEvaluator.DefaultRules());
        Assert.Equal(Severity.Unknown, eval.Evaluate(R("Temperature #6", 93, 93, 93)));
        Assert.Equal(Severity.Unknown, eval.Evaluate(R("Temperature #3", 3, 3, 3)));
        // Une sonde qui bouge reste surveillée normalement
        Assert.NotEqual(Severity.Unknown, eval.Evaluate(R("Temperature #6", 93, 90, 93)));
        // Valeur plausible figée : surveillée
        Assert.Equal(Severity.Ok, eval.Evaluate(R("Temperature #2", 25, 25, 25)));
        // Jamais pour le processeur
        Assert.NotEqual(Severity.Unknown, eval.Evaluate(R("Temperature #6", 93, 93, 93, Medgeek.Core.Sensors.HardwareCategory.Cpu)));
    }
}
