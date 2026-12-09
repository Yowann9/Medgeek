using Medgeek.Core.Maintenance;

namespace Medgeek.Core.Debloat;

/// <summary>
/// Réglages proposés par Medgeek. Liste écrite pour Medgeek à partir de la documentation
/// Microsoft (stratégies de groupe, clés documentées) : chaque réglage est réversible.
/// </summary>
public static class DebloatCatalog
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    private static RegistryValueAction Cu(string key, string name, int value) => new(RegHive.CurrentUser, key, name, RegKind.DWord, value.ToString());
    private static RegistryValueAction Lm(string key, string name, int value) => new(RegHive.LocalMachine, key, name, RegKind.DWord, value.ToString());
    private static RegistryValueAction CuS(string key, string name, string value) => new(RegHive.CurrentUser, key, name, RegKind.String, value);
    private const string EdgePol = @"SOFTWARE\Policies\Microsoft\Edge";
    private const string WuPol = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private static ScheduledTaskAction Sched(string path) => new(path);
    private static AppxRemoveAction App(string pattern, string name, string? storeId = null) => new(pattern, name, storeId);

    public static IReadOnlyList<TweakDefinition> Default() =>
    [
        // =============================================================== APPLICATIONS
        new()
        {
            Id = "app.promos", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Jeux et applis promotionnelles",
            Description = "Candy Crush, TikTok, Disney+, Prime Video, Facebook, Instagram… installés d'office par Windows ou le fabricant.",
            Actions =
            [
                App("king.com.*", "Jeux King (Candy Crush…)"),
                App("BytedancePte.Ltd.TikTok", "TikTok"),
                App("Disney.37853FC22B2CE", "Disney+"),
                App("AmazonVideo.PrimeVideo", "Prime Video"),
                App("Facebook.*", "Facebook / Instagram"),
                App("*.Netflix", "Netflix"),
                App("*.HiddenCity*", "Hidden City"),
                App("*.MarchofEmpires", "March of Empires"),
                App("*.BubbleWitch3Saga", "Bubble Witch 3"),
            ],
        },
        new()
        {
            Id = "app.news", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Microsoft Actualités", Description = "Application d'actualités MSN.",
            Actions = [App("Microsoft.BingNews", "Actualités", "9WZDNCRFHVFW")],
        },
        new()
        {
            Id = "app.solitaire", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Microsoft Solitaire Collection", Description = "Jeux de cartes avec publicités.",
            Actions = [App("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection", "9WZDNCRFHWD2")],
        },
        new()
        {
            Id = "app.officehub", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Application « Microsoft 365 (Office) »",
            Description = "Raccourci publicitaire vers l'abonnement Microsoft 365. N'affecte pas Word, Excel… s'ils sont installés.",
            Actions = [App("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)", "9WZDNCRD29V9")],
        },
        new()
        {
            Id = "app.tips", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Astuces (Bien démarrer)", Description = "Application de conseils Windows.",
            Actions = [App("Microsoft.Getstarted", "Astuces")],
        },
        new()
        {
            Id = "app.feedback", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Hub de commentaires", Description = "Envoi de commentaires à Microsoft.",
            Actions = [App("Microsoft.WindowsFeedbackHub", "Hub de commentaires", "9NBLGGH4R32N")],
        },
        new()
        {
            Id = "app.clipchamp", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Clipchamp", Description = "Montage vidéo en ligne de Microsoft.",
            Actions = [App("Clipchamp.Clipchamp", "Clipchamp", "9P1J8S7CCWWT")],
        },
        new()
        {
            Id = "app.teamsperso", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Teams (version personnelle)",
            Description = "Conversation Teams intégrée à Windows 11. N'affecte pas Teams professionnel (« MSTeams »).",
            Actions = [App("MicrosoftTeams", "Teams personnel")],
        },
        new()
        {
            Id = "app.cortana", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Cortana", Description = "Assistant vocal abandonné par Microsoft.",
            Actions = [App("Microsoft.549981C3F5F10", "Cortana", "9NFFX4SZZ23L")],
        },
        new()
        {
            Id = "app.powerautomate", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Power Automate", Description = "Outil d'automatisation pour entreprises.",
            Actions = [App("Microsoft.PowerAutomateDesktop", "Power Automate", "9NFTCH6J7FHV")],
        },
        new()
        {
            Id = "app.devhome", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Dev Home", Description = "Tableau de bord pour développeurs (abandonné).",
            Actions = [App("Microsoft.Windows.DevHome", "Dev Home")],
        },
        new()
        {
            Id = "app.video", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Films et TV", Description = "Ancien lecteur vidéo Microsoft (VLC ou Lecteur multimédia le remplacent).",
            Actions = [App("Microsoft.ZuneVideo", "Films et TV", "9WZDNCRFJ3P2")],
        },
        new()
        {
            Id = "app.people", Category = DebloatCategory.Applications, Recommended = true,
            Title = "Contacts (People)", Description = "Ancienne application Contacts de Windows 10.",
            Actions = [App("Microsoft.People", "Contacts")],
        },
        new()
        {
            Id = "app.copilot", Category = DebloatCategory.Applications,
            Title = "Copilot (application)", Description = "Assistant IA de Microsoft.",
            Warning = "À garder si le client utilise Copilot.",
            Actions = [App("Microsoft.Copilot", "Copilot", "9NHT9RB2F4HD")],
        },
        new()
        {
            Id = "app.weather", Category = DebloatCategory.Applications,
            Title = "Météo", Description = "Application Météo MSN.",
            Actions = [App("Microsoft.BingWeather", "Météo", "9WZDNCRFJ3Q2")],
        },
        new()
        {
            Id = "app.maps", Category = DebloatCategory.Applications,
            Title = "Cartes", Description = "Cartes hors connexion de Microsoft (abandonnées).",
            Actions = [App("Microsoft.WindowsMaps", "Cartes", "9WZDNCRDTBVB")],
        },
        new()
        {
            Id = "app.gethelp", Category = DebloatCategory.Applications,
            Title = "Obtenir de l'aide", Description = "Support Microsoft en ligne.",
            Actions = [App("Microsoft.GetHelp", "Obtenir de l'aide", "9PKDZBMV1H3T")],
        },
        new()
        {
            Id = "app.todo", Category = DebloatCategory.Applications,
            Title = "Microsoft To Do", Description = "Listes de tâches liées au compte Microsoft.",
            Warning = "À garder si le client l'utilise.",
            Actions = [App("Microsoft.Todos", "To Do", "9NBLGGH5R558")],
        },
        new()
        {
            Id = "app.outlooknew", Category = DebloatCategory.Applications,
            Title = "Nouvel Outlook", Description = "Version web d'Outlook préinstallée (remplace Courrier).",
            Warning = "À garder si le client lit ses mails avec.",
            Actions = [App("Microsoft.OutlookForWindows", "Outlook (nouveau)", "9NRX63209R7B")],
        },

        // =============================================================== CONFIDENTIALITÉ
        new()
        {
            Id = "priv.telemetry", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Télémétrie réduite au minimum",
            Description = "Données de diagnostic au niveau le plus bas autorisé par l'édition de Windows, service de télémétrie désactivé.",
            Warning = "PC d'entreprise géré (Intune) : ne pas appliquer.",
            Actions =
            [
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0),
                new ServiceStartAction("DiagTrack", ServiceStart.Desactive),
                new ServiceStartAction("dmwappushservice", ServiceStart.Desactive),
            ],
        },
        new()
        {
            Id = "priv.tasks", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Tâches de collecte de données",
            Description = "Programme d'amélioration de l'expérience utilisateur, évaluateur de compatibilité, collecte de diagnostic disque.",
            Actions =
            [
                Sched(@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"),
                Sched(@"\Microsoft\Windows\Application Experience\ProgramDataUpdater"),
                Sched(@"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator"),
                Sched(@"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip"),
                Sched(@"\Microsoft\Windows\Autochk\Proxy"),
                Sched(@"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector"),
                Sched(@"\Microsoft\Windows\Feedback\Siuf\DmClient"),
                Sched(@"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload"),
            ],
        },
        new()
        {
            Id = "priv.adid", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Identifiant de publicité",
            Description = "Les applications ne peuvent plus suivre l'utilisateur pour la publicité ciblée.",
            Actions =
            [
                Cu(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", 1),
            ],
        },
        new()
        {
            Id = "priv.tailored", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Expériences personnalisées",
            Description = "Microsoft n'utilise plus les données de diagnostic pour des conseils et publicités personnalisés.",
            Actions = [Cu(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)],
        },
        new()
        {
            Id = "priv.activity", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Historique des activités",
            Description = "Windows n'enregistre plus ni n'envoie la liste des documents et sites ouverts.",
            Actions =
            [
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0),
            ],
        },
        new()
        {
            Id = "priv.feedback", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Demandes d'avis de Windows",
            Description = "Plus de fenêtres « Que pensez-vous de Windows ? ».",
            Actions = [Cu(@"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0)],
        },
        new()
        {
            Id = "priv.suggestions", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Publicités et suggestions de Windows",
            Description = "Applis suggérées installées en silence, conseils, « Terminer la configuration de l'appareil », pubs OneDrive dans l'Explorateur, recommandations du menu Démarrer.",
            Actions =
            [
                Cu(Cdm, "SilentInstalledAppsEnabled", 0),
                Cu(Cdm, "SystemPaneSuggestionsEnabled", 0),
                Cu(Cdm, "SoftLandingEnabled", 0),
                Cu(Cdm, "SubscribedContent-310093Enabled", 0),
                Cu(Cdm, "SubscribedContent-338388Enabled", 0),
                Cu(Cdm, "SubscribedContent-338389Enabled", 0),
                Cu(Cdm, "SubscribedContent-353694Enabled", 0),
                Cu(Cdm, "SubscribedContent-353696Enabled", 0),
                Cu(Cdm, "OemPreInstalledAppsEnabled", 0),
                Cu(Cdm, "PreInstalledAppsEnabled", 0),
                Cu(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
                Cu(Advanced, "ShowSyncProviderNotifications", 0),
                Cu(Advanced, "Start_IrisRecommendations", 0),
            ],
        },
        new()
        {
            Id = "priv.bing", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Recherche Bing dans le menu Démarrer",
            Description = "La recherche Windows ne cherche plus sur Internet : résultats locaux uniquement, plus rapides.",
            NeedsExplorerRestart = true,
            Actions =
            [
                Cu(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1),
                Cu(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0),
            ],
        },
        new()
        {
            Id = "priv.copilot", Category = DebloatCategory.Confidentialite, Windows11Only = true,
            Title = "Copilot intégré à Windows",
            Description = "Désactive Copilot dans Windows et masque son bouton dans la barre des tâches.",
            NeedsExplorerRestart = true,
            Actions =
            [
                Cu(@"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1),
                Cu(Advanced, "ShowCopilotButton", 0),
            ],
        },
        new()
        {
            Id = "priv.recall", Category = DebloatCategory.Confidentialite, Windows11Only = true, Recommended = true,
            Title = "Recall (captures d'écran par l'IA)",
            Description = "Empêche Windows de prendre et d'analyser des captures de l'écran (PC Copilot+).",
            Actions =
            [
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "AllowRecallEnablement", 0),
            ],
        },

        // =============================================================== INTERFACE
        new()
        {
            Id = "ui.extensions", Category = DebloatCategory.Interface, Recommended = true,
            Title = "Afficher les extensions des fichiers",
            Description = "« facture.pdf.exe » devient visible : protège contre les pièces jointes piégées.",
            NeedsExplorerRestart = true,
            Actions = [Cu(Advanced, "HideFileExt", 0)],
        },
        new()
        {
            Id = "ui.thispc", Category = DebloatCategory.Interface,
            Title = "L'Explorateur s'ouvre sur « Ce PC »",
            Description = "Au lieu de l'accueil avec les fichiers récents.",
            Actions = [Cu(Advanced, "LaunchTo", 1)],
        },
        new()
        {
            Id = "ui.classicmenu", Category = DebloatCategory.Interface, Windows11Only = true,
            Title = "Menu clic droit complet (style Windows 10)",
            Description = "Supprime l'étape « Afficher d'autres options » du clic droit de Windows 11.",
            NeedsExplorerRestart = true,
            Actions =
            [
                new RegistryValueAction(RegHive.CurrentUser,
                    @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", RegKind.String, ""),
            ],
        },
        new()
        {
            Id = "ui.widgets", Category = DebloatCategory.Interface, Recommended = true,
            Title = "Widgets / Actualités dans la barre des tâches",
            Description = "Retire le panneau météo-actualités MSN de la barre des tâches.",
            NeedsExplorerRestart = true,
            Actions =
            [
                Lm(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\Windows Feeds", "EnableFeeds", 0),
                // Certaines versions de Windows 11 verrouillent ces clés : on retire aussi le moteur des widgets
                App("MicrosoftWindows.Client.WebExperience", "Widgets (Windows Web Experience Pack)", "9MSSGKG348SP"),
            ],
        },
        new()
        {
            Id = "ui.taskbarleft", Category = DebloatCategory.Interface, Windows11Only = true,
            Title = "Barre des tâches alignée à gauche",
            Description = "Bouton Démarrer à gauche, comme sous Windows 10.",
            NeedsExplorerRestart = true,
            Actions = [Cu(Advanced, "TaskbarAl", 0)],
        },
        new()
        {
            Id = "ui.taskview", Category = DebloatCategory.Interface,
            Title = "Masquer le bouton « Vue des tâches »",
            Description = "Bouton rarement utilisé de la barre des tâches.",
            NeedsExplorerRestart = true,
            Actions = [Cu(Advanced, "ShowTaskViewButton", 0)],
        },
        new()
        {
            Id = "ui.searchicon", Category = DebloatCategory.Interface,
            Title = "Recherche réduite à une icône",
            Description = "Libère de la place dans la barre des tâches.",
            NeedsExplorerRestart = true,
            Actions = [Cu(@"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 1)],
        },

        // =============================================================== PERFORMANCE
        new()
        {
            Id = "perf.fastboot", Category = DebloatCategory.Performance,
            Title = "Désactiver le démarrage rapide",
            Description = "Un vrai arrêt à chaque extinction : évite pilotes bloqués, mises à jour en attente et soucis de double démarrage. Le démarrage prend quelques secondes de plus.",
            Actions = [Lm(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0)],
        },
        new()
        {
            Id = "perf.gamedvr", Category = DebloatCategory.Performance,
            Title = "Enregistrement des jeux en arrière-plan",
            Description = "Désactive l'enregistrement permanent de la Xbox Game Bar (gain de performances en jeu).",
            Warning = "Le client ne pourra plus enregistrer ses parties avec la Game Bar.",
            Actions =
            [
                Cu(@"System\GameConfigStore", "GameDVR_Enabled", 0),
                Lm(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0),
            ],
        },
        new()
        {
            Id = "perf.services", Category = DebloatCategory.Performance, Recommended = true,
            Title = "Services inutiles sur un PC particulier",
            Description = "Mode démonstration en magasin, gestionnaire des cartes hors connexion.",
            Actions =
            [
                new ServiceStartAction("RetailDemo", ServiceStart.Desactive),
                new ServiceStartAction("MapsBroker", ServiceStart.Desactive),
            ],
        },
        new()
        {
            Id = "perf.xbox", Category = DebloatCategory.Performance, Risk = RiskLevel.Moyen,
            Title = "Services Xbox Live",
            Description = "Authentification, sauvegardes cloud et réseau Xbox.",
            Warning = "Casse Game Pass, l'application Xbox et les sauvegardes de jeux Microsoft. Les manettes restent fonctionnelles.",
            Actions =
            [
                new ServiceStartAction("XblAuthManager", ServiceStart.Manuel),
                new ServiceStartAction("XblGameSave", ServiceStart.Desactive),
                new ServiceStartAction("XboxNetApiSvc", ServiceStart.Desactive),
            ],
        },

        // =============================================================== CONFIDENTIALITÉ (suite)
        new()
        {
            Id = "priv.edge", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Microsoft Edge : publicités, achats et barre latérale",
            Description = "Coupe les recommandations, l'assistant d'achat, la barre latérale (Copilot) et la collecte de navigation pour la personnalisation.",
            Actions =
            [
                Lm(EdgePol, "ShowRecommendationsEnabled", 0),
                Lm(EdgePol, "EdgeShoppingAssistantEnabled", 0),
                Lm(EdgePol, "HubsSidebarEnabled", 0),
                Lm(EdgePol, "PersonalizationReportingEnabled", 0),
                Lm(EdgePol, "SpotlightExperiencesAndRecommendationsEnabled", 0),
            ],
        },
        new()
        {
            Id = "priv.inking", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Collecte de la saisie et de l'écriture manuscrite",
            Description = "Windows n'apprend plus ce que l'utilisateur tape ou écrit pour « personnaliser » la saisie.",
            Actions =
            [
                Cu(@"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1),
                Cu(@"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1),
                Cu(@"Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0),
            ],
        },
        new()
        {
            Id = "priv.lockscreen", Category = DebloatCategory.Confidentialite, Recommended = true,
            Title = "Astuces et publicités de l'écran de verrouillage",
            Description = "Retire les « le saviez-vous » et suggestions affichés sur l'écran de verrouillage.",
            Actions =
            [
                Cu(Cdm, "RotatingLockScreenOverlayEnabled", 0),
                Cu(Cdm, "SubscribedContent-338387Enabled", 0),
            ],
        },

        // =============================================================== INTERFACE (suite)
        new()
        {
            Id = "ui.stickykeys", Category = DebloatCategory.Interface, Recommended = true,
            Title = "Raccourci des touches rémanentes",
            Description = "Plus de fenêtre « touches rémanentes » après 5 appuis sur Maj (gênant en jeu). La fonction reste disponible dans les paramètres.",
            Actions = [CuS(@"Control Panel\Accessibility\StickyKeys", "Flags", "506")],
        },
        new()
        {
            Id = "ui.endtask", Category = DebloatCategory.Interface, Windows11Only = true,
            Title = "« Fin de tâche » dans la barre des tâches",
            Description = "Ajoute « Fin de tâche » au clic droit sur une application de la barre des tâches pour fermer un programme bloqué.",
            NeedsExplorerRestart = true,
            Actions = [Cu(Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1)],
        },
        new()
        {
            Id = "ui.hidden", Category = DebloatCategory.Interface,
            Title = "Afficher les fichiers cachés",
            Description = "Utile au dépannage ; les fichiers système protégés restent masqués.",
            NeedsExplorerRestart = true,
            Actions = [Cu(Advanced, "Hidden", 1)],
        },
        new()
        {
            Id = "ui.darkmode", Category = DebloatCategory.Interface,
            Title = "Mode sombre",
            Description = "Thème sombre pour Windows et les applications.",
            Actions =
            [
                Cu(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0),
                Cu(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0),
            ],
        },
        new()
        {
            Id = "ui.mouseaccel", Category = DebloatCategory.Interface,
            Title = "Désactiver l'accélération de la souris",
            Description = "Déplacement du curseur proportionnel au geste (« Améliorer la précision du pointeur » décoché) : préféré par les joueurs.",
            Actions =
            [
                CuS(@"Control Panel\Mouse", "MouseSpeed", "0"),
                CuS(@"Control Panel\Mouse", "MouseThreshold1", "0"),
                CuS(@"Control Panel\Mouse", "MouseThreshold2", "0"),
            ],
        },

        // =============================================================== PERFORMANCE (suite)
        new()
        {
            Id = "perf.edgebackground", Category = DebloatCategory.Performance, Recommended = true,
            Title = "Edge ne tourne plus en arrière-plan",
            Description = "Désactive le « démarrage rapide » d'Edge et ses processus qui restent ouverts après fermeture.",
            Actions =
            [
                Lm(EdgePol, "StartupBoostEnabled", 0),
                Lm(EdgePol, "BackgroundModeEnabled", 0),
            ],
        },
        new()
        {
            Id = "perf.menudelay", Category = DebloatCategory.Performance, Recommended = true,
            Title = "Menus plus réactifs",
            Description = "Délai d'ouverture des sous-menus réduit de 400 à 100 ms.",
            Actions = [CuS(@"Control Panel\Desktop", "MenuShowDelay", "100")],
        },
        new()
        {
            Id = "perf.gpusched", Category = DebloatCategory.Performance,
            Title = "Planification GPU à accélération matérielle",
            Description = "La carte graphique gère sa propre mémoire de travail : moins de latence en jeu sur les cartes récentes (GTX 10xx / RX 5000 et plus). Effet après redémarrage.",
            Warning = "Sur de vieux pilotes graphiques, peut provoquer des saccades : à retirer si c'est le cas.",
            Actions = [Lm(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2)],
        },
        new()
        {
            Id = "perf.throttling", Category = DebloatCategory.Performance, Risk = RiskLevel.Moyen,
            Title = "Désactiver la limitation d'énergie des programmes",
            Description = "Windows ne bride plus les programmes en arrière-plan (« Power Throttling »). Pour PC fixe orienté performances.",
            Warning = "Sur un portable, l'autonomie sur batterie baisse.",
            Actions = [Lm(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1)],
        },

        // =============================================================== WINDOWS UPDATE
        new()
        {
            Id = "wu.noreboot", Category = DebloatCategory.MiseAJour, Recommended = true,
            Title = "Pas de redémarrage forcé pendant l'utilisation",
            Description = "Windows Update n'impose plus de redémarrage tant qu'une session est ouverte. Les mises à jour s'installent toujours.",
            Actions = [Lm(WuPol + @"\AU", "NoAutoRebootWithLoggedOnUsers", 1)],
        },
        new()
        {
            Id = "wu.p2p", Category = DebloatCategory.MiseAJour, Recommended = true,
            Title = "Pas de partage des mises à jour par Internet",
            Description = "Windows ne se sert plus de la connexion du client pour envoyer des mises à jour à d'autres PC (optimisation de la distribution).",
            Actions = [Lm(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0)],
        },
        new()
        {
            Id = "wu.activehours", Category = DebloatCategory.MiseAJour,
            Title = "Heures d'activité de 7 h à 23 h",
            Description = "Aucune installation ni redémarrage automatique entre 7 h et 23 h.",
            Actions =
            [
                Lm(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "SmartActiveHoursState", 0),
                Lm(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "ActiveHoursStart", 7),
                Lm(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "ActiveHoursEnd", 23),
            ],
        },
        new()
        {
            Id = "wu.nodrivers", Category = DebloatCategory.MiseAJour,
            Title = "Ne plus installer de pilotes par Windows Update",
            Description = "Évite qu'un pilote générique remplace celui du fabricant (carte graphique, audio…).",
            Warning = "Les pilotes devront être mis à jour à la main ou avec l'outil du fabricant.",
            Actions = [Lm(WuPol, "ExcludeWUDriversInQualityUpdate", 1)],
        },
        new()
        {
            Id = "wu.deferfeature", Category = DebloatCategory.MiseAJour, Risk = RiskLevel.Moyen,
            Title = "Repousser les grosses mises à jour de 6 mois",
            Description = "Les nouvelles versions de Windows (ex. 24H2 → 25H2) arrivent 180 jours plus tard, une fois les bugs corrigés. Les correctifs de sécurité ne sont pas retardés.",
            Warning = "Sans effet sur Windows Famille.",
            Actions =
            [
                Lm(WuPol, "DeferFeatureUpdates", 1),
                Lm(WuPol, "DeferFeatureUpdatesPeriodInDays", 180),
            ],
        },
    ];

    public static string CategoryTitle(DebloatCategory category) => category switch
    {
        DebloatCategory.Applications => "Applications préinstallées",
        DebloatCategory.Confidentialite => "Confidentialité et publicités",
        DebloatCategory.Interface => "Confort d'utilisation",
        DebloatCategory.Performance => "Performances et services",
        DebloatCategory.MiseAJour => "Windows Update",
        _ => category.ToString(),
    };
}
