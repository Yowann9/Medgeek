using System.Text.RegularExpressions;
using Medgeek.Core.Maintenance;

namespace Medgeek.Core.Uninstall;

/// <summary>Technologie du désinstalleur, qui détermine les options silencieuses connues.</summary>
public enum InstallerKind
{
    Inconnu,
    /// <summary>Windows Installer (msiexec).</summary>
    Msi,
    /// <summary>Inno Setup (unins000.exe).</summary>
    InnoSetup,
    /// <summary>Nullsoft Scriptable Install System.</summary>
    Nsis,
    /// <summary>Le programme déclare lui-même sa commande silencieuse (QuietUninstallString).</summary>
    Declaree,
    /// <summary>Application du Microsoft Store (paquet Appx/MSIX).</summary>
    Store,
}

/// <summary>Degré de certitude qu'un élément restant appartient bien au programme désinstallé.</summary>
public enum LeftoverConfidence
{
    /// <summary>Nom proche mais pas identique : à vérifier, non coché.</summary>
    Possible,
    /// <summary>Nom identique au programme ou à son éditeur + programme : coché.</summary>
    Probable,
    /// <summary>Emplacement déclaré par le programme lui-même (dossier d'installation, clé de désinstallation).</summary>
    Sur,
}

/// <summary>Règles pures du désinstalleur en masse (testables sans Windows).</summary>
public static partial class UninstallRules
{
    /// <summary>Technologie probable d'après la commande de désinstallation.</summary>
    /// <param name="nsisMarker">Vrai si l'exécutable contient la signature « Nullsoft » (lue par l'appelant).</param>
    public static InstallerKind Detect(string? uninstallString, string? quietUninstallString, bool isMsi, bool nsisMarker = false)
    {
        if (!string.IsNullOrWhiteSpace(quietUninstallString)) return InstallerKind.Declaree;
        if (isMsi || (uninstallString ?? "").Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return InstallerKind.Msi;
        var (exe, _) = MaintenanceRules.SplitCommand(uninstallString);
        var file = FileName(exe);
        if (InnoUninstaller().IsMatch(file)) return InstallerKind.InnoSetup;
        if (nsisMarker) return InstallerKind.Nsis;
        return InstallerKind.Inconnu;
    }

    [GeneratedRegex(@"^unins\d{3}\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex InnoUninstaller();

    /// <summary>
    /// Commande silencieuse (exécutable, arguments), ou null si la technologie est inconnue :
    /// dans ce cas la désinstallation se fait avec l'interface du désinstalleur.
    /// </summary>
    public static (string Exe, string Args)? SilentCommand(InstallerKind kind, string? uninstallString, string? quietUninstallString, string? msiCode)
    {
        switch (kind)
        {
            case InstallerKind.Declaree:
                return MaintenanceRules.SplitCommand(quietUninstallString);
            case InstallerKind.Msi when msiCode is not null:
                return ("msiexec.exe", $"/x {msiCode} /qn /norestart");
            case InstallerKind.InnoSetup:
            {
                var (exe, args) = MaintenanceRules.SplitCommand(uninstallString);
                return (exe, Append(args, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"));
            }
            case InstallerKind.Nsis:
            {
                var (exe, args) = MaintenanceRules.SplitCommand(uninstallString);
                return (exe, Append(args, "/S"));
            }
            default:
                return null;
        }
    }

    private static string Append(string args, string extra)
    {
        // On n'ajoute pas une option déjà présente
        var missing = extra.Split(' ').Where(o => !args.Contains(o, StringComparison.OrdinalIgnoreCase));
        return string.Join(' ', new[] { args }.Concat(missing).Where(s => s.Length > 0));
    }

    /// <summary>Libellé de la technologie pour l'interface.</summary>
    public static string Label(InstallerKind kind) => kind switch
    {
        InstallerKind.Msi => "MSI",
        InstallerKind.InnoSetup => "Inno Setup",
        InstallerKind.Nsis => "NSIS",
        InstallerKind.Declaree => "Silencieux déclaré",
        InstallerKind.Store => "Microsoft Store",
        _ => "",
    };

    public static bool CanBeSilent(InstallerKind kind) => kind is not InstallerKind.Inconnu;

    // ------------------------------------------------------------------ Restes

    /// <summary>Mots trop génériques pour identifier un programme à eux seuls.</summary>
    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "corporation", "corp", "inc", "ltd", "llc", "gmbh", "sa", "sas", "co", "company",
        "software", "softwares", "systems", "technologies", "technology", "the", "and", "for", "de", "du", "la", "le", "les",
        "x64", "x86", "64", "32", "bit", "64bit", "32bit", "edition", "version", "update", "updater", "setup", "installer",
        "app", "apps", "application", "tools", "tool", "common", "files", "shared", "data", "program", "programs", "client",
        "service", "services", "runtime", "driver", "drivers", "package", "packages", "user", "users", "temp", "cache",
        "free", "pro", "professional", "home", "plus", "premium", "standard", "lite", "portable", "en", "fr", "us",
        "intel", "amd", "nvidia", "google", "apple", "adobe", "oracle", "realtek", "dell", "hp", "lenovo", "asus", "acer",
    };

    /// <summary>
    /// Dossiers à ne jamais proposer, même si leur nom correspond (partagés par plusieurs programmes
    /// ou par Windows).
    /// </summary>
    private static readonly HashSet<string> SharedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Microsoft Shared", "Common Files", "Windows Defender", "Windows NT", "WindowsApps",
        "Internet Explorer", "Windows Mail", "Windows Media Player", "Windows Photo Viewer", "Windows Sidebar",
        "Reference Assemblies", "MSBuild", "dotnet", "Packages", "Package Cache", "Temp", "Programs", "Intel", "NVIDIA Corporation",
        "AMD", "Realtek", "Google", "Mozilla", "Apple", "Adobe", "Oracle", "Java", "Steam", "Medgeek", "Microsoft.NET",
        "Microsoft OneDrive", "OneDrive", "Application Data", "Downloaded Installations", "Installer", "regid.1991-06.com.microsoft",
        "ssh", "Comms", "ConnectedDevicesPlatform", "D3DSCache", "PlaceholderTileLogoFolder", "Publishers", "CrashDumps",
    };

    /// <summary>Nom simplifié : sans version, sans architecture, sans ponctuation, en minuscules.</summary>
    public static string Normalize(string? name)
    {
        var s = (name ?? "").ToLowerInvariant();
        s = Parenthesis().Replace(s, " ");        // « (64 bits) », « (x64) »…
        s = VersionNumber().Replace(s, " ");      // « 1.2.3 », « v24 », « 2024 »
        s = NonAlnum().Replace(s, " ");
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                     .Where(w => w is not ("x64" or "x86" or "64" or "32" or "bit" or "bits" or "64bit" or "32bit"));
        return string.Join(' ', words);
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Parenthesis();

    [GeneratedRegex(@"\bv?\d+([.,_]\d+)+[a-z]?\b|\bv\d+\b|\b(19|20)\d{2}\b")]
    private static partial Regex VersionNumber();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlnum();

    /// <summary>Mots significatifs d'un nom (au moins 3 lettres, non génériques).</summary>
    public static List<string> SignificantWords(string? name) =>
        Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                       .Where(w => w.Length >= 3 && !GenericWords.Contains(w))
                       .Distinct()
                       .ToList();

    /// <summary>Nom d'éditeur simplifié (« Mozilla Corporation » → « mozilla »).</summary>
    public static string NormalizePublisher(string? publisher)
    {
        var words = Normalize(publisher).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("inc" or "ltd" or "llc" or "gmbh" or "corp" or "corporation" or "co" or "sa" or "sas" or "srl" or "limited" or "company"));
        return string.Join(' ', words);
    }

    /// <summary>Le dossier est-il partagé (jamais proposé) ?</summary>
    public static bool IsSharedFolderName(string folderName) => SharedFolders.Contains(folderName.Trim());

    /// <summary>
    /// Le nom d'un dossier ou d'une clé de registre correspond-il au programme ?
    /// Probable : nom identique (normalisé) au programme, ou au programme sans son éditeur en tête.
    /// Possible : le premier mot significatif du programme (5 lettres et plus) est le nom complet du dossier.
    /// Null : aucun rapport.
    /// </summary>
    public static LeftoverConfidence? MatchName(string? candidate, string? programName, string? publisher)
    {
        if (string.IsNullOrWhiteSpace(candidate) || IsSharedFolderName(candidate)) return null;
        var c = Normalize(candidate);
        if (c.Length < 3) return null;
        var p = Normalize(programName);
        if (p.Length == 0) return null;

        if (c == p || c.Replace(" ", "") == p.Replace(" ", "")) return LeftoverConfidence.Probable;

        // « Mozilla Firefox » → dossier « Firefox »
        var pub = NormalizePublisher(publisher);
        if (pub.Length > 0 && p.StartsWith(pub + " ", StringComparison.Ordinal))
        {
            var rest = p[(pub.Length + 1)..];
            if (rest.Length >= 4 && (c == rest || c.Replace(" ", "") == rest.Replace(" ", ""))) return LeftoverConfidence.Probable;
        }

        var words = SignificantWords(programName);
        if (words.Count > 0 && words[0].Length >= 5 && c == words[0]) return LeftoverConfidence.Possible;
        return null;
    }

    /// <summary>
    /// Le dossier porte-t-il le nom de l'éditeur (pour descendre dans « Éditeur\Programme ») ?
    /// Un dossier d'éditeur partagé peut être parcouru, mais n'est jamais proposé lui-même.
    /// </summary>
    public static bool MatchesPublisher(string? candidate, string? publisher)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var pub = NormalizePublisher(publisher);
        if (pub.Length < 3) return false;
        var c = NormalizePublisher(candidate);
        return c == pub || c.Replace(" ", "") == pub.Replace(" ", "");
    }

    /// <summary>
    /// Le chemin est-il à l'intérieur du dossier d'installation (pour tâches, services, raccourcis) ?
    /// Un dossier d'installation trop court (racine de disque, Program Files…) ne compte pas.
    /// </summary>
    public static bool IsInside(string? path, string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(installLocation)) return false;
        var root = installLocation.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
        if (root.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false; // ex. « C:\Program Files »
        if (MaintenanceRules.IsProtectedPath(root)) return false;
        var p = path.Trim().Trim('"').Replace('/', '\\');
        return p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || p.Equals(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Le fichier binaire contient-il la signature d'un désinstalleur NSIS ?</summary>
    public static bool ContainsNsisMarker(ReadOnlySpan<byte> data) =>
        data.IndexOf("Nullsoft"u8) >= 0 || data.IndexOf("NullsoftInst"u8) >= 0;

    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>Le programme a-t-il bien disparu (sa clé de désinstallation n'existe plus) ?</summary>
    public static string Outcome(int exitCode, bool keyStillPresent, bool cancelledByUser) => (exitCode, keyStillPresent) switch
    {
        _ when cancelledByUser => "Annulée",
        (_, false) => "Désinstallé",
        (0, true) or (3010, true) or (1641, true) => "Terminé (redémarrage peut-être nécessaire)",
        (1602, true) => "Annulée",
        _ => $"Échec (code {exitCode})",
    };
}
