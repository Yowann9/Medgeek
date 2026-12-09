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
    private const string Oem = "Préinstallé par le fabricant";

    public static AdwareRuleSet Rules() => new()
    {
        Version = 2,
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

            // ------------------------------------------------ Préinstallés par le fabricant (version 2)
            R("oem.mcafee", "McAfee (version d'essai)", Oem, Severity.Warning,
                "Antivirus en essai préinstallé : il se périme puis harcèle le client. À retirer sauf abonnement en cours (Windows Defender prend le relais).",
                programmes: [@"^McAfee (LiveSafe|Total Protection|Security Scan|Internet Security|AntiVirus|Safe Connect)", @"^McAfee$"]),
            R("oem.norton", "Norton (version d'essai)", Oem, Severity.Warning,
                "Suite Norton en essai préinstallée. À retirer sauf abonnement en cours.",
                programmes: [@"^Norton (360|Security|Internet Security|AntiVirus|Online Backup|Utilities)"]),
            R("oem.wildtangent", "WildTangent Games", Oem, Severity.Warning,
                "Jeux d'essai payants préinstallés (HP, Dell, Acer).",
                programmes: [@"^WildTangent", @"^HP Games$", @"^Dell Games$"], editeurs: [@"^WildTangent"],
                dossiers: [@"%PROGRAMFILES(X86)%\WildTangent Games", @"%PROGRAMFILES%\WildTangent Games"]),
            R("oem.dropboxpromo", "Offre Dropbox préinstallée", Oem, Severity.Warning,
                "Raccourci promotionnel vers Dropbox (pas l'application Dropbox elle-même).",
                programmes: [@"^Dropbox (Promotion|25 GB|20 GB|Update Helper)$"]),
            R("oem.expressvpn", "ExpressVPN (essai fabricant)", Oem, Severity.Info,
                "VPN payant préinstallé sur certains PC (Dell, HP). À retirer si le client n'en veut pas.",
                programmes: [@"^ExpressVPN"]),
            R("oem.hp", "Logiciels HP superflus", Oem, Severity.Warning,
                "Enregistrement, offres et assistants d'accueil HP. Les pilotes et « HP System Event Utility » (touches de fonction) ne sont pas concernés.",
                programmes: [@"^HP (JumpStart|Registration Service|Welcome|Customer Experience Enhancements|Documentation|Connection Optimizer|Sure Connect|Orbit|ePrint SW)\b",
                             @"^HP Smart Support$"]),
            R("oem.hpassist", "Outils HP lourds", Oem, Severity.Info,
                "Assistants HP utiles à certains clients, mais lourds au démarrage.",
                programmes: [@"^HP Support Assistant", @"^myHP$", @"^HP Wolf Security", @"^HP Audio Switch"]),
            R("oem.dell", "Logiciels Dell superflus", Oem, Severity.Warning,
                "Livraison d'offres, enregistrement et collecte d'usage Dell.",
                programmes: [@"^Dell (Digital Delivery|Customer Connect|Product Registration|Getting Started|Mobile Connect|Peripheral Manager Updater)\b"]),
            R("oem.dellassist", "Outils Dell lourds", Oem, Severity.Info,
                "SupportAssist, Optimizer, Update : utiles mais lourds ; plusieurs failles de sécurité passées.",
                programmes: [@"^Dell (SupportAssist|Optimizer|Update|Power Manager)\b"]),
            R("oem.acer", "Logiciels Acer superflus", Oem, Severity.Warning,
                "Portail d'offres, enregistrement et accueil Acer.",
                programmes: [@"^Acer (Jumpstart|Collection|Portal|Product Registration|Registration|Quick Access|Care Center|UEIP Framework|User Experience Improvement)\b",
                             @"^App Explorer$"]),
            R("oem.asus", "Logiciels ASUS superflus", Oem, Severity.Warning,
                "Offres et jeux ASUS (GiftBox), assistant d'accueil.",
                programmes: [@"^ASUS (GiftBox|Giftbox|WebStorage|Welcome|Hello)\b", @"^ASUS Live Update$"]),
            R("oem.lenovo", "Logiciels Lenovo superflus", Oem, Severity.Info,
                "Offres et outils d'accueil Lenovo. « Lenovo Vantage » reste utile pour les mises à jour du fabricant.",
                programmes: [@"^Lenovo (Now|Welcome|App Explorer|Utility|Hotkeys Promotion)\b", @"^Lenovo Smart Appearance$"]),
            R("oem.cyberlink", "Logiciels multimédia fournis (CyberLink)", Oem, Severity.Info,
                "Versions limitées de PowerDVD, Power2Go, YouCam… souvent inutiles sur un PC sans lecteur de disque.",
                programmes: [@"^CyberLink (PowerDVD|Power2Go|YouCam|PowerDirector|PhotoDirector|Media Suite|MediaEspresso|LabelPrint)\b"]),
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
