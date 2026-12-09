namespace Medgeek.Core.Adware;

/// <summary>
/// Règles et liste blanche par défaut, rédigées pour Medgeek à partir des noms publics des
/// logiciels indésirables courants (PUP). Écrites dans data\regles-adware.json au premier lancement :
/// ce fichier peut être complété sans recompiler.
/// </summary>
public static class AdwareDefaults
{
    private static AdwareRule R(string id, string nom, string categorie, Severity gravite, string description,
        string[]? programmes = null, string[]? editeurs = null, string[]? dossiers = null, string[]? taches = null,
        string[]? services = null, string[]? demarrage = null, string[]? cles = null) => new()
    {
        Id = id, Nom = nom, Categorie = categorie, Gravite = gravite, Description = description,
        Programmes = [.. programmes ?? []], Editeurs = [.. editeurs ?? []], Dossiers = [.. dossiers ?? []],
        Taches = [.. taches ?? []], Services = [.. services ?? []], Demarrage = [.. demarrage ?? []], Cles = [.. cles ?? []],
    };

    private const string Browser = "Navigateur publicitaire";
    private const string Toolbar = "Barre d'outils / pirate de navigateur";
    private const string Scareware = "Optimiseur alarmiste";
    private const string Bundle = "Logiciel souvent installé à l'insu";

    public static AdwareRuleSet Rules() => new()
    {
        Version = 1,
        Commentaire = "Règles anti-adware de Medgeek. Noms = expressions régulières (insensibles à la casse). " +
                      "Chemins : variables %LOCALAPPDATA%, %APPDATA%, %PROGRAMDATA%, %PROGRAMFILES%, %PROGRAMFILES(X86)%, %TEMP% ; « * » accepté en fin de chemin. " +
                      "Gravité : Critical (à retirer), Warning (à vérifier), Info (signalé).",
        Regles =
        [
            // ------------------------------------------------ Navigateurs publicitaires
            R("wavebrowser", "Wave Browser", Browser, Severity.Critical,
                "Navigateur installé par des publicités, détourne la recherche.",
                programmes: [@"^Wave ?Browser"], editeurs: ["Wavesor"], dossiers: [@"%LOCALAPPDATA%\WaveBrowser"],
                taches: ["Wavesor", "WaveBrowser"], demarrage: ["Wavesor", "WaveBrowser"], cles: [@"HKCU\Software\WaveBrowser"]),
            R("onestart", "OneStart", Browser, Severity.Critical,
                "Navigateur publicitaire installé avec des PDF ou logiciels gratuits.",
                programmes: [@"^OneStart"], dossiers: [@"%LOCALAPPDATA%\OneStart.ai"], taches: ["OneStart"], demarrage: ["OneStart"]),
            R("onelaunch", "OneLaunch", Browser, Severity.Critical,
                "Barre de lancement et navigateur publicitaires.",
                programmes: [@"^OneLaunch"], dossiers: [@"%LOCALAPPDATA%\OneLaunch"], taches: ["OneLaunch"], demarrage: ["OneLaunch"]),
            R("fakechromium", "Faux navigateurs Chromium", Browser, Severity.Critical,
                "Copies de Chromium installées à l'insu (eFast, Olcinium, BeagleBrowser…).",
                programmes: [@"^(eFast|Olcinium|BeagleBrowser|Palikan|Qword|Torch Browser|BoBrowser|Chedot|Tortuga)\b"],
                dossiers: [@"%LOCALAPPDATA%\eFast", @"%LOCALAPPDATA%\Olcinium", @"%LOCALAPPDATA%\BeagleBrowser"]),
            R("webdiscover", "WebDiscover", Browser, Severity.Critical,
                "Navigateur et barre de recherche publicitaires.",
                programmes: [@"^WebDiscover"], dossiers: [@"%LOCALAPPDATA%\WebDiscoverBrowser"], taches: ["WebDiscover"], demarrage: ["WebDiscover"]),
            R("shiftbrowser", "Shift Browser", Browser, Severity.Warning,
                "Navigateur souvent installé par des offres groupées.",
                programmes: [@"^Shift Browser"], dossiers: [@"%LOCALAPPDATA%\Shift"], demarrage: [@"\\Shift\\"]),

            // ------------------------------------------------ Barres d'outils / pirates de navigateur
            R("toolbars", "Barres d'outils publicitaires", Toolbar, Severity.Critical,
                "Barres d'outils et moteurs de recherche imposés (Ask, Conduit, Babylon, Mindspark…).",
                programmes: [@"\bAsk Toolbar\b", @"^Conduit", @"^Babylon", @"Search Protect", @"MyWebSearch|MyWay\b|Mindspark",
                             @"^Yontoo", @"^Crossrider", @"Snap\.?Do", @"^Delta (Toolbar|Chrome)", @"^Iminent", @"SweetIM", @"^Funmoods"],
                editeurs: [@"^Mindspark", @"^Conduit", @"^Babylon Ltd", @"^Spigot", @"^APN, LLC"]),
            R("searchapps", "Applications de recherche détournée", Toolbar, Severity.Critical,
                "Programmes qui modifient le moteur de recherche (convertisseurs PDF, météo, recettes…).",
                programmes: [@"^(EasyPDFCombine|PDFSuperHero|PDF Pro 10|FromDocToPDF|ConvertDocsNow|MapsGalaxy|MyRecipesXP)", @"^Manual Guide"]),

            // ------------------------------------------------ Faux antivirus / optimiseurs alarmistes
            R("segurazo", "SAntivirus (Segurazo)", Scareware, Severity.Critical,
                "Faux antivirus difficile à désinstaller.",
                programmes: [@"SAntivirus|Segurazo"], dossiers: [@"%PROGRAMFILES%\Segurazo", @"%PROGRAMFILES(X86)%\Segurazo"],
                services: ["SAntivirus", "Segurazo"], demarrage: ["Segurazo", "SAntivirus"]),
            R("bytefence", "ByteFence", Scareware, Severity.Warning,
                "Anti-malware souvent installé en même temps que d'autres logiciels.",
                programmes: [@"^ByteFence"], services: ["ByteFence"], demarrage: ["ByteFence"]),
            R("repairscare", "Réparateurs alarmistes", Scareware, Severity.Warning,
                "Analyse gratuite qui annonce des centaines de problèmes puis réclame un paiement.",
                programmes: [@"^(Reimage Repair|Restoro|Fortect|PC Accelerate|PC Cleaner Pro|OneSafe PC Cleaner|Advanced PC Cleaner|Advanced System Repair|PC Optimizer Pro|MyCleanPC|SlimCleaner)"],
                demarrage: ["Restoro", "Fortect", "Reimage", "PCAccelerate"]),
            R("driverupdaters", "Mises à jour de pilotes payantes", Scareware, Severity.Warning,
                "Logiciels qui exagèrent le nombre de pilotes « obsolètes » pour vendre une licence.",
                programmes: [@"^(Driver Support|DriverSupport|Driver Updater|Outbyte Driver|Driver Tonic|Advanced Driver Updater|Smart Driver Care|Driver Reviver|DriverMax)"],
                demarrage: ["DriverSupport", "DriverUpdater", "Outbyte"]),
            R("iobit", "Optimiseurs IObit", Scareware, Severity.Info,
                "Souvent installés par surprise ; utilité discutable (à voir avec le client).",
                programmes: [@"^(Advanced SystemCare|Driver Booster|IObit Uninstaller|Smart Defrag|IObit Malware Fighter)"]),

            // ------------------------------------------------ Logiciels livrés avec d'autres
            R("webcompanion", "Web Companion", Bundle, Severity.Warning,
                "Modifie les réglages du navigateur ; installé avec des logiciels gratuits.",
                programmes: [@"^Web Companion"], editeurs: [@"Lavasoft|Adaware"], demarrage: ["WebCompanion"]),
            R("pcappstore", "PC App Store", Bundle, Severity.Warning,
                "Magasin d'applications publicitaire.",
                programmes: [@"^PC App Store"], demarrage: ["PC App Store", "PCAppStore"]),
            R("hola", "Hola VPN", Bundle, Severity.Warning,
                "VPN gratuit qui revend la connexion de l'utilisateur à des tiers.",
                programmes: [@"^Hola\b"], services: ["hola_svc", "hola_updater"]),
            R("bundledbrowsers", "Navigateurs ajoutés par un antivirus", Bundle, Severity.Info,
                "Navigateurs installés avec Avast, AVG ou CCleaner, souvent sans que le client le sache.",
                programmes: [@"^(Avast Secure Browser|AVG Secure Browser|CCleaner Browser|Norton Private Browser)"]),
            R("webadvisor", "McAfee WebAdvisor", Bundle, Severity.Info,
                "Extension et service installés avec Adobe Reader, des pilotes ou préinstallés.",
                programmes: [@"^McAfee WebAdvisor"]),
        ],
    };

    public static Whitelist WhitelistDefaults() => new()
    {
        Entrees =
        [
            new() { Motif = "Winhance", Raison = "Outil d'optimisation utilisé par le technicien (tâches de suppression d'applis)." },
            new() { Motif = "Medgeek", Raison = "Medgeek lui-même." },
            new() { Motif = @"\\Microsoft\\Windows Defender", Raison = "Microsoft Defender." },
        ],
    };
}
