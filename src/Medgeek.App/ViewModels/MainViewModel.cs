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
    /// <summary>Petite étiquette (ex. "Étape 2" pour un module pas encore développé).</summary>
    public string? Badge { get; }
    public object Page => _page ??= _factory();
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

        Items =
        [
            new("Accueil", "", () => new HomeViewModel(Hub, Components)),
            new("Intervention", "", () => Intervention ??= new InterventionViewModel(services, this)),
            new("Diagnostic", "", () => Diagnostic),
            new("Composants", "", () => Components),
            new("Détails du PC", "\uE946", () => Details),
            new("Capteurs", "", () => new SensorsViewModel(Hub)),
            new("Nettoyage", "", () => Cleanup),
            new("Logiciels", "", () => Software),
            new("Désinstallation", "\uE74D", () => Uninstaller),
            new("Utilitaires", "\uE90F", () => Utilities),
            new("Debloat", "", () => Debloat),
            new("Anti-adware", "", () => Adware),
            new("Stress tests", "", () => Stress),
            new("Benchmark", "\uEC4A", () => Benchmark),
            new("Paramètres", "", () => new SettingsViewModel(services, RefreshDriverState, () => RunAutoTest?.Invoke() ?? Task.CompletedTask)),
        ];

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

    private static PlaceholderViewModel Placeholder(string title, string description, string step) =>
        new(title, description, step);
}
