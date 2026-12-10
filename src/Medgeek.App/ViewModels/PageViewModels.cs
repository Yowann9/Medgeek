using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Formatting;
using Medgeek.Core.Hardware;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;

namespace Medgeek.App.ViewModels;

/// <summary>Une ligne "libellé : valeur" dans une carte.</summary>
public sealed record InfoRow(string Label, string Value);

/// <summary>Une carte de la fiche matérielle (ex. "Processeur").</summary>
public sealed record InfoSection(string Glyph, string Title, IReadOnlyList<InfoRow> Rows);

// ====================================================================================
// Accueil
// ====================================================================================

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public HomeViewModel(SensorHub sensors, ComponentsViewModel components, DiagnosticViewModel diagnostic, MainViewModel main)
    {
        Sensors = sensors;
        Components = components;
        Diagnostic = diagnostic;
        _main = main;
    }

    public SensorHub Sensors { get; }
    public ComponentsViewModel Components { get; }
    public DiagnosticViewModel Diagnostic { get; }

    public string Greeting => DateTime.Now.Hour switch { < 5 => "Bonsoir", < 18 => "Bonjour", _ => "Bonsoir" };

    /// <summary>Lance le diagnostic depuis l'accueil (les problèmes s'affichent ici avec leur bouton « Résoudre »).</summary>
    [RelayCommand]
    private async Task RunDiagnosticAsync()
    {
        if (Diagnostic.RunCommand.IsRunning) return;
        await Diagnostic.RunCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void Go(string? page)
    {
        if (!string.IsNullOrEmpty(page)) _main.Navigate(page);
    }
}

// ====================================================================================
// Composants (fiche matérielle)
// ====================================================================================

public sealed partial class ComponentsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private HardwareSheet? _sheet;

    public ComponentsViewModel(AppServices services)
    {
        _services = services;
    }

    public ObservableCollection<InfoSection> Sections { get; } = [];

    /// <summary>Dernière fiche collectée (null tant que l'analyse n'est pas faite).</summary>
    public HardwareSheet? LastSheet => _sheet;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _headline = "Bienvenue dans Medgeek";
    [ObservableProperty] private string _subline = "Analyse du matériel en cours…";
    /// <summary>Résumé d'une ligne pour l'accueil (processeur · carte graphique · mémoire · stockage).</summary>
    [ObservableProperty] private string _oneLine = "";

    /// <summary>Charge la fiche si ce n'est pas déjà fait.</summary>
    public Task EnsureLoadedAsync() => _sheet is null && !IsBusy ? RefreshAsync() : Task.CompletedTask;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "Analyse du matériel…";
        try
        {
            var psu = _services.Sensors.Hardware.FirstOrDefault(h => h.Category == HardwareCategory.Psu)?.Name;
            var sheet = await Task.Run(() => _services.Inventory.Collect(psu));
            _sheet = sheet;
            Fill(sheet);
            var parts = new List<string>();
            if (sheet.Cpus.FirstOrDefault() is { } cpu) parts.Add(cpu.Name);
            parts.AddRange(sheet.Gpus.Select(g => g.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Take(2));
            if (sheet.TotalMemoryBytes > 0) parts.Add($"{Math.Round(sheet.TotalMemoryBytes / 1073741824.0):0} Go de mémoire");
            if (sheet.Disks.Count > 0) parts.Add(string.Join(" + ", sheet.Disks.Select(d => Units.FormatBytes(d.SizeBytes))));
            OneLine = string.Join("  ·  ", parts);
            Status = sheet.CollectionErrors.Count == 0
                ? $"Analysé à {sheet.CollectedAt:HH:mm:ss}"
                : $"Analysé à {sheet.CollectedAt:HH:mm:ss} — {sheet.CollectionErrors.Count} information(s) indisponible(s), voir le journal.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Inventaire matériel", ex);
            Status = "Erreur pendant l'analyse : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CopySheet() => Copy(forResale: false);

    [RelayCommand]
    private void CopySheetForResale() => Copy(forResale: true);

    private void Copy(bool forResale)
    {
        if (_sheet is null) return;
        var text = SpecSheetFormatter.Format(_sheet, forResale);
        // Le presse-papiers peut être momentanément occupé par une autre appli
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                Status = forResale ? "Fiche « revente » copiée (sans nom du PC)." : "Fiche copiée dans le presse-papiers.";
                return;
            }
            catch { Thread.Sleep(100); }
        }
        Status = "Presse-papiers indisponible, réessayez.";
    }

    private void Fill(HardwareSheet s)
    {
        Sections.Clear();

        if (s.System is { } sys)
        {
            Headline = HardwareNames.MachineTitle(sys, s.Board);
            Subline = $"{sys.OsName} {sys.OsVersion} · {sys.ComputerName}";
            Sections.Add(new InfoSection("", "Système",
            [
                new("Ordinateur", HardwareNames.MachineTitle(sys, s.Board)),
                new("Nom du PC", sys.ComputerName),
                new("Windows", $"{sys.OsName} {sys.OsVersion}"),
                new("Build", sys.OsBuild),
                new("Installé le", sys.InstallDate?.ToString("dd/MM/yyyy") ?? "—"),
                new("Allumé depuis", sys.LastBoot is { } b ? Units.FormatDuration(DateTime.Now - b) : "—"),
            ]));
        }

        foreach (var c in s.Cpus)
            Sections.Add(new InfoSection("", "Processeur",
            [
                new("Modèle", c.Name),
                new("Cœurs / threads", $"{c.Cores} / {c.Threads}"),
                new("Fréquence de base", c.BaseClockMhz > 0 ? Units.FormatSensor(SensorKind.Clock, c.BaseClockMhz) : "—"),
                new("Socket", c.Socket),
                new("Cache L2 / L3", $"{Units.FormatBytes(c.L2CacheKb * 1024)} / {Units.FormatBytes(c.L3CacheKb * 1024)}"),
            ]));

        if (s.Board is { } bd)
            Sections.Add(new InfoSection("", "Carte mère et BIOS",
            [
                new("Carte mère", SpecSheetFormatter.Join(HardwareNames.ShortVendor(bd.Manufacturer), HardwareNames.CleanBoardProduct(bd.Product))),
                new("Révision", bd.Version),
                new("BIOS", SpecSheetFormatter.Join(HardwareNames.ShortVendor(bd.BiosVendor), bd.BiosVersion)),
                new("Date du BIOS", bd.BiosDate?.ToString("dd/MM/yyyy") ?? "—"),
            ]));

        if (s.Memory.Count > 0)
        {
            var rows = new List<InfoRow> { new("Total", $"{Units.FormatBytes(s.TotalMemoryBytes)} en {s.Memory.Count} barrette(s)") };
            rows.AddRange(s.Memory.Select(m => new InfoRow(
                m.Slot,
                $"{Units.FormatBytes(m.CapacityBytes)} {m.MemoryType} {(m.ConfiguredSpeedMts > 0 ? m.ConfiguredSpeedMts : m.SpeedMts)} MT/s — {SpecSheetFormatter.Join(m.Manufacturer, m.PartNumber)}"
                + (m.Timings is null ? "" : $" — {m.Timings}"))));
            Sections.Add(new InfoSection("", "Mémoire vive", rows));
        }

        foreach (var g in s.Gpus)
            Sections.Add(new InfoSection("", "Carte graphique",
            [
                new("Modèle", g.Name),
                new("Mémoire vidéo", g.VramBytes is > 0 ? Units.FormatBytes(g.VramBytes.Value) : "—"),
                new("Pilote", g.DriverVersion + (g.DriverDate is { } d ? $" du {d:dd/MM/yyyy}" : "")),
                new("Résolution", string.IsNullOrEmpty(g.Resolution) ? "—" : g.Resolution),
            ]));

        foreach (var d in s.Disks)
        {
            var rows = new List<InfoRow>
            {
                new("Modèle", d.Model),
                new("Capacité", $"{Units.FormatDiskCapacity(d.SizeBytes)} ({Units.FormatBytes(d.SizeBytes)} utilisables dans Windows)"),
                new("Type", $"{d.MediaType} {d.BusType}".Trim()),
                new("État (Windows)", d.Health),
            };
            rows.AddRange(d.Volumes.Select(v => new InfoRow(
                $"Volume {v.Letter}",
                $"{Units.FormatBytes(v.FreeBytes)} libres sur {Units.FormatBytes(v.SizeBytes)} ({v.FileSystem})")));
            Sections.Add(new InfoSection("", "Stockage", rows));
        }

        if (s.Monitors.Count > 0)
            Sections.Add(new InfoSection("", "Écrans",
                s.Monitors.Select((m, i) => new InfoRow($"Écran {i + 1}",
                    SpecSheetFormatter.Join(m.Manufacturer, m.Name) + (m.YearOfManufacture is int y ? $" ({y})" : ""))).ToList()));

        if (s.Network.Count > 0)
            Sections.Add(new InfoSection("", "Réseau",
                s.Network.Select(n => new InfoRow(n.Name,
                    (n.Connected ? "Connecté" : "Déconnecté") + (n.SpeedBps is long sp ? $" — {sp / 1_000_000} Mb/s" : ""))).ToList()));

        if (s.Audio.Count > 0)
            Sections.Add(new InfoSection("", "Audio",
                s.Audio.Select(a => new InfoRow(a.Name, a.Manufacturer)).ToList()));

        foreach (var bat in s.Batteries)
            Sections.Add(new InfoSection("", "Batterie",
            [
                new("Modèle", bat.Name),
                new("Capacité d'origine", bat.DesignCapacityMwh is long dc ? $"{dc / 1000.0:0.0} Wh" : "—"),
                new("Capacité actuelle", bat.FullChargeCapacityMwh is long fc ? $"{fc / 1000.0:0.0} Wh" : "—"),
                new("Usure", bat.WearPercent is double w ? $"{w:0} %" : "—"),
                new("Cycles", bat.CycleCount?.ToString() ?? "—"),
            ]));

        if (!string.IsNullOrWhiteSpace(s.PowerSupply))
            Sections.Add(new InfoSection("", "Alimentation", [new("Modèle", s.PowerSupply!)]));
    }
}

// ====================================================================================
// Capteurs (tableau de bord temps réel)
// ====================================================================================

public sealed record KindFilter(string Label, SensorKind? Kind);

public sealed partial class SensorsViewModel : ObservableObject
{
    public SensorsViewModel(SensorHub hub)
    {
        Hub = hub;
        SelectedFilter = Filters[0];
    }

    public SensorHub Hub { get; }

    public IReadOnlyList<KindFilter> Filters { get; } =
    [
        new("Tout", null),
        new("Températures", SensorKind.Temperature),
        new("Fréquences", SensorKind.Clock),
        new("Charges", SensorKind.Load),
        new("Puissances", SensorKind.Power),
        new("Tensions", SensorKind.Voltage),
        new("Ventilateurs", SensorKind.Fan),
    ];

    [ObservableProperty] private KindFilter _selectedFilter;

    partial void OnSelectedFilterChanged(KindFilter value) => Hub.SetFilter(value?.Kind);
}

// ====================================================================================
// Module à venir
// ====================================================================================

public sealed record PlaceholderViewModel(string Title, string Description, string Step);

// ====================================================================================
// Paramètres
// ====================================================================================

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;

    public SettingsViewModel(AppServices services, Action onDriverChanged, Func<Task> runAutoTest)
    {
        _services = services;
        _onDriverChanged = onDriverChanged;
        _runAutoTest = runAutoTest;
        Company = services.Settings.Company;
        Thresholds = new ObservableCollection<ThresholdRule>(services.Settings.Thresholds);
        RefreshMs = services.Settings.SensorRefreshMs;
        AutoLoadDriver = services.Settings.AutoLoadSensorDriver;
    }

    private readonly Action _onDriverChanged;
    private readonly Func<Task> _runAutoTest;

    public Medgeek.Core.Settings.CompanyInfo Company { get; }
    public ObservableCollection<ThresholdRule> Thresholds { get; }

    public string DriverStatus => _services.Driver.StatusMessage;
    public bool DriverOk => _services.Driver.IsAvailable;
    public string DriverSourcePath => _services.Driver.SourceDriverPath;
    public string SettingsPath => _services.Paths.SettingsFile;

    [ObservableProperty] private int _refreshMs;
    [ObservableProperty] private bool _autoLoadDriver;
    [ObservableProperty] private string _message = "";

    [RelayCommand]
    private void Save()
    {
        _services.Settings.SensorRefreshMs = RefreshMs;
        _services.Settings.AutoLoadSensorDriver = AutoLoadDriver;
        _services.Settings.Thresholds = Thresholds.ToList();
        _services.Settings.Sanitize();
        RefreshMs = _services.Settings.SensorRefreshMs;
        _services.SaveSettings();
        _services.ReloadThresholds();
        Message = "Paramètres enregistrés. (L'intervalle de rafraîchissement s'applique au prochain lancement.)";
    }

    [RelayCommand]
    private void ResetThresholds()
    {
        Thresholds.Clear();
        foreach (var r in ThresholdEvaluator.DefaultRules()) Thresholds.Add(r);
        Message = "Seuils par défaut rétablis (pensez à enregistrer).";
    }

    [RelayCommand]
    private async Task RunAutoTestAsync()
    {
        Message = "Test automatique en cours (environ 1 minute)…";
        await _runAutoTest();
        Message = $"Test terminé : résultats dans {Path.Combine(_services.Paths.BaseDirectory, "autotest")}";
    }

    [RelayCommand]
    private void ImportDriver()
    {
        try
        {
            var path = _services.Driver.ImportFromInstalledService();
            Message = path is null
                ? "PawnIO n'est pas installé sur ce PC. Installez-le une fois (winget install namazso.PawnIO), puis recommencez."
                : $"Pilote copié vers {path}. Relancez Medgeek pour l'utiliser.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Import du pilote", ex);
            Message = "Import impossible : " + ex.Message;
        }
    }

    [RelayCommand]
    private void RetryDriver()
    {
        // Les capteurs doivent être fermés avant de (re)charger le pilote
        _services.Sensors.Stop();
        _services.Driver.EnsureLoaded();
        _services.Sensors.Start(_services.Settings.SensorRefreshMs);
        OnPropertyChanged(nameof(DriverStatus));
        OnPropertyChanged(nameof(DriverOk));
        _onDriverChanged();
        Message = _services.Driver.StatusMessage;
    }

    [RelayCommand]
    private void OpenFolder(string? which)
    {
        var dir = which switch
        {
            "tools" => _services.Paths.ToolsDirectory,
            "logs" => _services.Paths.LogsDirectory,
            _ => _services.Paths.BaseDirectory,
        };
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Message = "Ouverture du dossier impossible : " + ex.Message;
        }
    }
}
