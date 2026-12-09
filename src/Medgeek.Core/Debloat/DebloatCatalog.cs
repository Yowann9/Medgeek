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
    ];

    public static string CategoryTitle(DebloatCategory category) => category switch
    {
        DebloatCategory.Applications => "Applications préinstallées",
        DebloatCategory.Confidentialite => "Confidentialité et publicités",
        DebloatCategory.Interface => "Confort d'utilisation",
        DebloatCategory.Performance => "Performances et services",
        _ => category.ToString(),
    };
}
