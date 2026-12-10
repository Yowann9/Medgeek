using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;

namespace Medgeek.App.ViewModels;

/// <summary>Entrée du menu de navigation. La page est créée à la première ouverture.</summary>
public sealed class NavItem
{
    private readonly Func<object> _factory;
    private object? _page;

    public NavItem(string title, string glyph, Func<object> factory, string? badge = null)
    {
        Title = title;
        Glyph = glyph;
        _factory = factory;
        Badge = badge;
    }

    public string Title { get; }
    public string Glyph { get; }

    /// <summary>Rubrique du menu (les pages sont rangées par usage pour un menu lisible).</summary>
    public string Group => Title switch
    {
        "Accueil" or "Intervention" => "",
        "Diagnostic" or "Composants" or "Capteurs" => "ANALYSER",
        "Nettoyage" or "Désinstallation" or "Logiciels" or "Pilotes" or "Utilitaires" => "ENTRETENIR",
        "Debloat" or "Anti-adware" => "OPTIMISER ET PROTÉGER",
        "Stress tests" or "Benchmark" => "TESTER",
        _ => "RÉGLAGES",
    };
    /// <summary>Petite étiquette (ex. "Étape 2" pour un module pas encore développé).</summary>
    public string? Badge { get; }
    /// <summary>
    /// Page créée à la première ouverture. Si elle ne peut pas démarrer (fonction de Windows retirée ou modifiée
    /// par une mise à jour…), une page d'explication la remplace : le reste de Medgeek continue de fonctionner.
    /// </summary>
    public object Page => _page ??= Create();

    private object Create()
    {
        try { return _factory(); }
        catch (Exception ex)
        {
            Medgeek.Core.Logging.AppLog.Error($"Ouverture de la page « {Title} »", ex);
            return new PlaceholderViewModel(Title,
                $"Cette page n'a pas pu démarrer sur ce Windows ({ex.GetType().Name} : {ex.Message}). "
                + "Le reste de Medgeek fonctionne normalement. Le détail est dans le dossier logs : envoyez-le pour une correction.",
                "Indisponible");
        }
    }
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;

    public MainViewModel(AppServices services)
    {
        _services = services;
        Hub = new SensorHub(services);
        Components = new ComponentsViewModel(services);
        Diagnostic = new DiagnosticViewModel(services, Components);
        Cleanup = new CleanupViewModel(services);
        Software = new SoftwareViewModel(services);
        Debloat = new DebloatViewModel(services);
        Adware = new AdwareViewModel(services);
        Stress = new StressViewModel(services);
        Benchmark = new BenchmarkViewModel(services, Components);
        Uninstaller = new UninstallerViewModel(services);
        Utilities = new UtilitiesViewModel(services);
        Details = new DetailsViewModel(services, Components);
        Drivers = new DriversViewModel(services, Components);

        Items =
        [
            new("Accueil", "", () => new HomeViewModel(Hub, Components, Diagnostic, this)),
            new("Intervention", "", () => Intervention ??= new InterventionViewModel(services, this)),
            new("Diagnostic", "", () => Diagnostic),
            new("Composants", "", () => Details),
            new("Capteurs", "", () => new SensorsViewModel(Hub)),
            new("Nettoyage", "", () => Cleanup),
            new("Désinstallation", "\uE74D", () => Uninstaller),
            new("Logiciels", "", () => Software),
            new("Pilotes", "\uE964", () => Drivers),
            new("Utilitaires", "\uE90F", () => Utilities),
            new("Debloat", "", () => Debloat),
            new("Anti-adware", "", () => Adware),
            new("Stress tests", "", () => Stress),
            new("Benchmark", "\uEC4A", () => Benchmark),
            new("Paramètres", "", () => new SettingsViewModel(services, RefreshDriverState, () => RunAutoTest?.Invoke() ?? Task.CompletedTask)),
        ];

        NavView = System.Windows.Data.CollectionViewSource.GetDefaultView(Items);
        NavView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(NavItem.Group)));
        SelectedItem = Items[0];
        Version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "";
        RefreshDriverState();
    }

    public SensorHub Hub { get; }
    public ComponentsViewModel Components { get; }
    public DiagnosticViewModel Diagnostic { get; }
    public CleanupViewModel Cleanup { get; }
    public SoftwareViewModel Software { get; }
    public DebloatViewModel Debloat { get; }
    public AdwareViewModel Adware { get; }
    public StressViewModel Stress { get; }
    public BenchmarkViewModel Benchmark { get; }
    public UninstallerViewModel Uninstaller { get; }
    public UtilitiesViewModel Utilities { get; }
    public DetailsViewModel Details { get; }
    public InterventionViewModel? Intervention { get; private set; }
    public DriversViewModel Drivers { get; }

    /// <summary>Menu groupé par rubriques.</summary>
    public System.ComponentModel.ICollectionView NavView { get; private set; } = null!;
    public ObservableCollection<NavItem> Items { get; }
    public string Version { get; }

    /// <summary>Lance le test automatique (fourni par App au démarrage).</summary>
    public Func<Task>? RunAutoTest { get; set; }

    [ObservableProperty] private NavItem? _selectedItem;
    [ObservableProperty] private object? _currentPage;
    [ObservableProperty] private string _driverMessage = "";
    [ObservableProperty] private bool _showDriverBanner;

    partial void OnSelectedItemChanged(NavItem? value)
    {
        if (value is null) return;
        CurrentPage = value.Page;
        if (CurrentPage is ComponentsViewModel or HomeViewModel)
            _ = Components.EnsureLoadedAsync();
        if (CurrentPage is SoftwareViewModel sw)
            _ = sw.EnsureLoadedAsync();
        if (CurrentPage is DebloatViewModel db)
            _ = db.EnsureScannedAsync();
        if (CurrentPage is AdwareViewModel adw)
            _ = adw.EnsureScannedAsync();
        if (CurrentPage is InterventionViewModel iv)
            iv.RefreshHistory();
        if (CurrentPage is DriversViewModel drv)
            _ = drv.EnsureLoadedAsync();
        if (CurrentPage is DetailsViewModel det)
            _ = det.EnsureLoadedAsync();
        if (CurrentPage is UninstallerViewModel un)
            _ = un.EnsureLoadedAsync();
    }

    /// <summary>Met à jour le bandeau d'état du pilote de capteurs.</summary>
    public void RefreshDriverState()
    {
        DriverMessage = _services.Driver.StatusMessage;
        // Bandeau seulement si une tentative a échoué (pas pendant le chargement initial)
        ShowDriverBanner = !_services.Driver.IsAvailable
                           && _services.Driver.State != Medgeek.Hardware.Driver.DriverState.NotLoaded;
    }

    [RelayCommand]
    private void OpenSettings() => SelectedItem = Items[^1];

    /// <summary>Message de la dernière correction « Résoudre » (bandeau en haut de la fenêtre).</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>Bouton « Résoudre » d'un problème du diagnostic (Accueil et Diagnostic).</summary>
    [RelayCommand]
    private async Task FixAsync(Medgeek.Core.Finding? finding)
    {
        if (finding is null) return;
        var msg = await FixService.ExecuteAsync(finding, this);
        if (!string.IsNullOrWhiteSpace(msg)) Notice = msg;
    }

    [RelayCommand]
    private void CloseNotice() => Notice = "";

    /// <summary>Ouvre une page par son titre (et éventuellement un onglet : « Composants/Disques »).</summary>
    public void Navigate(string target)
    {
        var parts = target.Split('/', 2);
        var item = Items.FirstOrDefault(i => i.Title.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        SelectedItem = item;
        if (parts.Length < 2) return;
        switch (CurrentPage)
        {
            case DetailsViewModel d: d.SelectedTab = parts[1]; break;
            case DebloatViewModel db: db.SelectedTab = parts[1]; break;
            case AdwareViewModel a: a.SelectedTab = parts[1]; break;
            case CleanupViewModel c when c.Tabs.FirstOrDefault(t => t.Label == parts[1]) is { } tab: c.SelectedTab = tab; break;
        }
    }

    private static PlaceholderViewModel Placeholder(string title, string description, string step) =>
        new(title, description, step);
}
