using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Medgeek.Core.Software;

/// <summary>Un logiciel du catalogue (identifiant winget officiel).</summary>
public sealed class CatalogApp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>Un pack de logiciels enregistrable (« PC client standard »…).</summary>
public sealed class SoftwarePack
{
    public string Name { get; set; } = "";
    public List<string> Ids { get; set; } = [];
}

/// <summary>Catalogue et packs, stockés en JSON dans data\ à côté de l'exe (modifiables).</summary>
public sealed class SoftwareCatalog
{
    public int SchemaVersion { get; set; } = 1;
    public List<CatalogApp> Apps { get; set; } = [];
    public List<SoftwarePack> Packs { get; set; } = [];

    private static CatalogApp A(string id, string name, string cat, string desc) => new() { Id = id, Name = name, Category = cat, Description = desc };

    /// <summary>Catalogue par défaut. Identifiants vérifiés dans le dépôt officiel winget-pkgs.</summary>
    public static SoftwareCatalog Default() => new()
    {
        Apps =
        [
            A("Google.Chrome", "Google Chrome", "Navigateurs", "Navigateur web de Google"),
            A("Mozilla.Firefox", "Mozilla Firefox", "Navigateurs", "Navigateur web libre"),
            A("Brave.Brave", "Brave", "Navigateurs", "Navigateur avec bloqueur de pubs intégré"),
            A("Opera.Opera", "Opera", "Navigateurs", "Navigateur web"),
            A("7zip.7zip", "7-Zip", "Utilitaires", "Archives zip, 7z, rar…"),
            A("VideoLAN.VLC", "VLC", "Multimédia", "Lecteur vidéo et audio universel"),
            A("Notepad++.Notepad++", "Notepad++", "Utilitaires", "Éditeur de texte"),
            A("voidtools.Everything", "Everything", "Utilitaires", "Recherche de fichiers instantanée"),
            A("Adobe.Acrobat.Reader.64-bit", "Adobe Acrobat Reader", "PDF et bureautique", "Lecteur PDF d'Adobe"),
            A("SumatraPDF.SumatraPDF", "SumatraPDF", "PDF et bureautique", "Lecteur PDF léger (alternative à Adobe)"),
            A("TheDocumentFoundation.LibreOffice", "LibreOffice", "PDF et bureautique", "Suite bureautique gratuite"),
            A("ONLYOFFICE.DesktopEditors", "ONLYOFFICE", "PDF et bureautique", "Suite bureautique compatible Office"),
            A("Mozilla.Thunderbird", "Thunderbird", "Communication", "Messagerie e-mail"),
            A("Discord.Discord", "Discord", "Communication", "Discussion vocale et texte"),
            A("Zoom.Zoom", "Zoom", "Communication", "Visioconférence"),
            A("Microsoft.Teams", "Microsoft Teams", "Communication", "Visioconférence et discussion"),
            A("Telegram.TelegramDesktop", "Telegram", "Communication", "Messagerie"),
            A("Valve.Steam", "Steam", "Jeux", "Plateforme de jeux"),
            A("EpicGames.EpicGamesLauncher", "Epic Games Launcher", "Jeux", "Plateforme de jeux"),
            A("ElectronicArts.EADesktop", "EA app", "Jeux", "Plateforme de jeux EA"),
            A("Ubisoft.Connect", "Ubisoft Connect", "Jeux", "Plateforme de jeux Ubisoft"),
            A("GOG.Galaxy", "GOG Galaxy", "Jeux", "Plateforme de jeux GOG"),
            A("Blizzard.BattleNet", "Battle.net", "Jeux", "Plateforme de jeux Blizzard"),
            A("AnyDesk.AnyDesk", "AnyDesk", "Assistance à distance", "Prise en main à distance"),
            A("TeamViewer.TeamViewer", "TeamViewer", "Assistance à distance", "Prise en main à distance"),
            A("Malwarebytes.Malwarebytes", "Malwarebytes", "Sécurité", "Anti-malware (version gratuite à la demande)"),
            A("Bitwarden.Bitwarden", "Bitwarden", "Sécurité", "Gestionnaire de mots de passe"),
            A("KeePassXCTeam.KeePassXC", "KeePassXC", "Sécurité", "Gestionnaire de mots de passe local"),
            A("Spotify.Spotify", "Spotify", "Multimédia", "Musique en streaming"),
            A("Audacity.Audacity", "Audacity", "Multimédia", "Édition audio"),
            A("GIMP.GIMP", "GIMP", "Multimédia", "Retouche photo"),
            A("IrfanSkiljan.IrfanView", "IrfanView", "Multimédia", "Visionneuse d'images"),
            A("OBSProject.OBSStudio", "OBS Studio", "Multimédia", "Enregistrement et streaming"),
            A("HandBrake.HandBrake", "HandBrake", "Multimédia", "Conversion vidéo"),
            A("ShareX.ShareX", "ShareX", "Utilitaires", "Captures d'écran avancées"),
            A("Microsoft.PowerToys", "PowerToys", "Utilitaires", "Outils avancés pour Windows"),
            A("Google.GoogleDrive", "Google Drive", "Cloud", "Synchronisation Google Drive"),
            A("Dropbox.Dropbox", "Dropbox", "Cloud", "Synchronisation Dropbox"),
            A("CPUID.CPU-Z", "CPU-Z", "Diagnostic", "Informations processeur et mémoire"),
            A("TechPowerUp.GPU-Z", "GPU-Z", "Diagnostic", "Informations carte graphique"),
            A("CrystalDewWorld.CrystalDiskInfo", "CrystalDiskInfo", "Diagnostic", "Santé des disques"),
            A("Microsoft.VCRedist.2015+.x64", "Visual C++ 2015-2022 (x64)", "Composants", "Requis par de nombreux jeux et logiciels"),
            A("Microsoft.DotNet.DesktopRuntime.8", ".NET Desktop Runtime 8", "Composants", "Requis par certains logiciels"),
            A("Microsoft.DirectX", "DirectX (anciens jeux)", "Composants", "Bibliothèques DirectX 9 pour anciens jeux"),
            A("Logitech.GHUB", "Logitech G HUB", "Périphériques", "Logiciel des souris et claviers Logitech"),
            A("Corsair.iCUE.5", "Corsair iCUE", "Périphériques", "Logiciel des périphériques Corsair"),
        ],
        Packs =
        [
            new() { Name = "PC client standard", Ids = ["Google.Chrome", "7zip.7zip", "VideoLAN.VLC", "SumatraPDF.SumatraPDF", "TheDocumentFoundation.LibreOffice", "AnyDesk.AnyDesk", "Microsoft.VCRedist.2015+.x64"] },
            new() { Name = "PC gamer", Ids = ["Google.Chrome", "7zip.7zip", "VideoLAN.VLC", "Discord.Discord", "Valve.Steam", "EpicGames.EpicGamesLauncher", "Microsoft.VCRedist.2015+.x64", "Microsoft.DirectX", "OBSProject.OBSStudio"] },
            new() { Name = "Bureautique senior", Ids = ["Google.Chrome", "Adobe.Acrobat.Reader.64-bit", "TheDocumentFoundation.LibreOffice", "VideoLAN.VLC", "Mozilla.Thunderbird", "AnyDesk.AnyDesk"] },
        ],
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Charge le catalogue ; le crée avec les valeurs par défaut s'il n'existe pas.</summary>
    public static SoftwareCatalog Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var c = JsonSerializer.Deserialize<SoftwareCatalog>(File.ReadAllText(path), Json);
                if (c is { Apps.Count: > 0 }) return c;
            }
        }
        catch { /* fichier abîmé : on repart du catalogue par défaut */ }
        var d = Default();
        TrySave(path, d);
        return d;
    }

    public static bool TrySave(string path, SoftwareCatalog catalog)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(catalog, Json));
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Lecture des sorties de winget.</summary>
public static partial class WingetOutput
{
    /// <summary>Identifiants installés, d'après un fichier « winget export ».</summary>
    public static HashSet<string> ParseExportedIds(string json)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Sources", out var sources)) return ids;
        foreach (var source in sources.EnumerateArray())
        {
            if (!source.TryGetProperty("Packages", out var packages)) continue;
            foreach (var p in packages.EnumerateArray())
                if (p.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } s)
                    ids.Add(s);
        }
        return ids;
    }

    [GeneratedRegex(@"(\d{1,3})\s*%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"([\d.,]+)\s*(KB|MB|GB)\s*/\s*([\d.,]+)\s*(KB|MB|GB)", RegexOptions.IgnoreCase)]
    private static partial Regex Ratio();

    /// <summary>Dernier pourcentage affiché par la barre de progression de winget, ou null.</summary>
    public static int? LastPercent(string tail)
    {
        int? result = null;
        foreach (Match m in Percent().Matches(tail))
            if (int.TryParse(m.Groups[1].Value, out var p) && p <= 100) result = p;
        var r = Ratio().Matches(tail);
        if (r.Count > 0)
        {
            var last = r[^1];
            var done = ToBytes(last.Groups[1].Value, last.Groups[2].Value);
            var total = ToBytes(last.Groups[3].Value, last.Groups[4].Value);
            if (total > 0) result = (int)Math.Clamp(100 * done / total, 0, 100);
        }
        return result;
    }

    private static double ToBytes(string value, string unit)
    {
        double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v);
        return unit.ToUpperInvariant() switch { "KB" => v * 1e3, "MB" => v * 1e6, "GB" => v * 1e9, _ => v };
    }

    /// <summary>Code de sortie de winget → message lisible.</summary>
    public static string Describe(int exitCode) => unchecked((uint)exitCode) switch
    {
        // Codes officiels : doc winget-cli, returnCodes.md
        0 => "Installé",
        0x8A150061 or 0x8A15010D => "Déjà installé",
        0x8A15002B => "Déjà à jour",
        0x8A150014 => "Logiciel introuvable dans le catalogue winget",
        0x8A150010 => "Aucun installateur compatible avec ce PC",
        0x8A150011 => "Empreinte de l'installateur invalide (téléchargement corrompu)",
        0x8A150101 or 0x8A150111 => "Le logiciel est en cours d'utilisation : le fermer et réessayer",
        0x8A150102 => "Une autre installation est déjà en cours",
        0x8A150103 => "Un fichier est utilisé par un autre programme",
        0x8A150104 or 0x8A150110 => "Dépendance manquante",
        0x8A150105 => "Espace disque insuffisant",
        0x8A150106 => "Mémoire insuffisante",
        0x8A150107 => "Connexion internet requise",
        0x8A150108 => "Échec de l'installateur (contacter l'éditeur)",
        0x8A150109 => "Installé — redémarrage nécessaire pour terminer",
        0x8A15010A => "Redémarrage nécessaire avant l'installation",
        0x8A15010B => "L'installateur a lancé un redémarrage",
        0x8A15010C => "Installation annulée",
        0x8A15010E => "Une version plus récente est déjà installée",
        0x8A15010F => "Installation bloquée par une stratégie",
        0x8A150112 => "Paramètre invalide",
        0x8A150113 => "Système non pris en charge par ce logiciel",
        _ => $"Échec (code 0x{unchecked((uint)exitCode):X8})",
    };

    /// <summary>Le code signifie-t-il que le logiciel est bien présent à la fin ?</summary>
    public static bool IsSuccess(int exitCode) =>
        unchecked((uint)exitCode) is 0 or 0x8A150061 or 0x8A15010D or 0x8A15002B or 0x8A150109 or 0x8A15010E;
}
