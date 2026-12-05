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

        Items =
        [
            new("Accueil", "", () => new HomeViewModel(Hub, Components)),
            new("Diagnostic", "", () => Placeholder("Diagnostic",
                "Scan complet : Windows, disques SMART, écrans bleus, journaux, pilotes, démarrage, sécurité, batterie, intégrité. Score de santé et rapport PDF.", "Étape 2"), "Étape 2"),
            new("Composants", "", () => Components),
            new("Capteurs", "", () => new SensorsViewModel(Hub)),
            new("Nettoyage", "", () => Placeholder("Nettoyage",
                "Fichiers temporaires, caches navigateurs, Windows Update, démarrage, désinstallation, registre prudent.", "Étape 3"), "Étape 3"),
            new("Logiciels", "", () => Placeholder("Installation de logiciels",
                "Catalogue, packs enregistrables, installation silencieuse via winget, mise à jour de tout.", "Étape 3"), "Étape 3"),
            new("Debloat", "", () => Placeholder("Debloat et optimisation",
                "Applis préinstallées, confidentialité, optimisation, confort. Tout est réversible.", "Étape 4"), "Étape 4"),
            new("Anti-adware", "", () => Placeholder("Anti-adware / PUP",
                "Règles maison en JSON, heuristiques navigateurs, Microsoft Defender, quarantaine restaurable.", "Étape 5"), "Étape 5"),
            new("Stress tests", "", () => Placeholder("Stress tests",
                "CPU (avec et sans AVX), RAM, GPU, combiné. Surveillance et arrêt automatique sur seuil.", "Étape 6"), "Étape 6"),
            new("Intervention", "", () => Placeholder("Intervention complète",
                "Assistant guidé de bout en bout, journal d'intervention et rapport client PDF avant/après.", "Étape 7"), "Étape 7"),
            new("Paramètres", "", () => new SettingsViewModel(services, RefreshDriverState, () => RunAutoTest?.Invoke() ?? Task.CompletedTask)),
        ];

        SelectedItem = Items[0];
        Version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "";
        RefreshDriverState();
    }

    public SensorHub Hub { get; }
    public ComponentsViewModel Components { get; }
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
