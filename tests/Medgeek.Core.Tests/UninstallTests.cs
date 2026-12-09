using Medgeek.Core.Uninstall;
using Xunit;

namespace Medgeek.Core.Tests;

public class UninstallTests
{
    [Fact]
    public void Detection_de_la_technologie()
    {
        Assert.Equal(InstallerKind.Declaree, UninstallRules.Detect(@"C:\x\uninst.exe", @"C:\x\uninst.exe /S", false));
        Assert.Equal(InstallerKind.Msi, UninstallRules.Detect("MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", "", true));
        Assert.Equal(InstallerKind.InnoSetup, UninstallRules.Detect(@"""C:\Program Files\App\unins000.exe""", "", false));
        Assert.Equal(InstallerKind.Nsis, UninstallRules.Detect(@"C:\Program Files\App\uninstall.exe", "", false, nsisMarker: true));
        Assert.Equal(InstallerKind.Inconnu, UninstallRules.Detect(@"C:\Program Files\App\remove.exe", "", false));
    }

    [Fact]
    public void Commandes_silencieuses()
    {
        var inno = UninstallRules.SilentCommand(InstallerKind.InnoSetup, @"""C:\Program Files\App\unins000.exe""", "", null);
        Assert.NotNull(inno);
        Assert.Equal(@"C:\Program Files\App\unins000.exe", inno!.Value.Exe);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", inno.Value.Args);

        var nsis = UninstallRules.SilentCommand(InstallerKind.Nsis, @"""C:\App\uninst.exe"" _?=C:\App", "", null);
        Assert.Equal(@"_?=C:\App /S", nsis!.Value.Args);

        var msi = UninstallRules.SilentCommand(InstallerKind.Msi, "", "", "{11111111-2222-3333-4444-555555555555}");
        Assert.Equal("/x {11111111-2222-3333-4444-555555555555} /qn /norestart", msi!.Value.Args);

        // Option déjà présente : pas de doublon
        var dup = UninstallRules.SilentCommand(InstallerKind.Nsis, @"C:\App\uninst.exe /S", "", null);
        Assert.Equal("/S", dup!.Value.Args);

        Assert.Null(UninstallRules.SilentCommand(InstallerKind.Inconnu, @"C:\App\remove.exe", "", null));
        Assert.Null(UninstallRules.SilentCommand(InstallerKind.Msi, "msiexec /x", "", null)); // pas de code produit
    }

    [Fact]
    public void Normalisation_des_noms()
    {
        Assert.Equal("mozilla firefox", UninstallRules.Normalize("Mozilla Firefox (x64 fr)"));
        Assert.Equal("7 zip", UninstallRules.Normalize("7-Zip 24.08 (x64)"));
        Assert.Equal("vlc media player", UninstallRules.Normalize("VLC media player 3.0.21"));
        Assert.Equal("mozilla", UninstallRules.NormalizePublisher("Mozilla Corporation"));
        Assert.Equal(["chrome"], UninstallRules.SignificantWords("Google Chrome"));
    }

    [Fact]
    public void Correspondance_des_restes()
    {
        Assert.Equal(LeftoverConfidence.Probable, UninstallRules.MatchName("VLC media player", "VLC media player 3.0.21", "VideoLAN"));
        Assert.Equal(LeftoverConfidence.Probable, UninstallRules.MatchName("Firefox", "Mozilla Firefox (x64 fr)", "Mozilla"));
        Assert.Equal(LeftoverConfidence.Probable, UninstallRules.MatchName("Notepad++", "Notepad++ (64-bit x64)", "Notepad++ Team"));
        Assert.Equal(LeftoverConfidence.Possible, UninstallRules.MatchName("Discord", "Discord PTB", "Discord Inc."));
        // Dossiers partagés ou sans rapport : jamais
        Assert.Null(UninstallRules.MatchName("Microsoft", "Microsoft Teams", "Microsoft Corporation"));
        Assert.Null(UninstallRules.MatchName("Common Files", "Common Files Helper", ""));
        Assert.Null(UninstallRules.MatchName("Steam", "Steam", "Valve"));
        Assert.Null(UninstallRules.MatchName("Zoom", "VLC media player", "VideoLAN"));
        // Mot trop court ou générique : pas de correspondance « possible »
        Assert.Null(UninstallRules.MatchName("Tool", "Tool Suite Deluxe", ""));
    }

    [Fact]
    public void Editeur_et_emplacements()
    {
        Assert.True(UninstallRules.MatchesPublisher("VideoLAN", "VideoLAN"));
        Assert.True(UninstallRules.MatchesPublisher("Mozilla", "Mozilla Corporation"));
        Assert.False(UninstallRules.MatchesPublisher("Mozilla", ""));

        Assert.True(UninstallRules.IsInside(@"C:\Program Files\VideoLAN\VLC\vlc.exe", @"C:\Program Files\VideoLAN\VLC\"));
        Assert.False(UninstallRules.IsInside(@"C:\Program Files\Other\x.exe", @"C:\Program Files\VideoLAN\VLC"));
        // Dossier d'installation trop large : ignoré
        Assert.False(UninstallRules.IsInside(@"C:\Program Files\Other\x.exe", @"C:\Program Files"));
        Assert.False(UninstallRules.IsInside(@"C:\Windows\System32\x.exe", @"C:\Windows\System32"));
    }

    [Fact]
    public void Signature_NSIS_et_resultat()
    {
        Assert.True(UninstallRules.ContainsNsisMarker("MZ....NullsoftInst...."u8));
        Assert.False(UninstallRules.ContainsNsisMarker("MZ....Inno Setup...."u8));

        Assert.Equal("Désinstallé", UninstallRules.Outcome(0, false, false));
        Assert.Equal("Annulée", UninstallRules.Outcome(1602, true, false));
        Assert.StartsWith("Terminé", UninstallRules.Outcome(3010, true, false));
        Assert.Equal("Échec (code 5)", UninstallRules.Outcome(5, true, false));
    }
}
