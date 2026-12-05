using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Formatting;
using Medgeek.Core.Sensors;

namespace Medgeek.App.ViewModels;

/// <summary>Une ligne de capteur affichée (valeur, min, max, voyant, mini-graphique).</summary>
public sealed partial class SensorRowViewModel : ObservableObject
{
    private readonly RollingHistory _buffer;

    public SensorRowViewModel(SensorReading r, int historyPoints)
    {
        Id = r.Id;
        Name = r.Name;
        Kind = r.Kind;
        KindLabel = Units.KindLabel(r.Kind);
        _buffer = new RollingHistory(historyPoints);
    }

    public string Id { get; }
    public string Name { get; }
    public SensorKind Kind { get; }
    public string KindLabel { get; }

    [ObservableProperty] private string _valueText = "—";
    [ObservableProperty] private string _minText = "—";
    [ObservableProperty] private string _maxText = "—";
    [ObservableProperty] private Severity _severity = Severity.Unknown;
    [ObservableProperty] private double[]? _history;
    [ObservableProperty] private bool _isVisible = true;

    public void Update(SensorReading r, Severity severity)
    {
        ValueText = Units.FormatSensor(r.Kind, r.Value);
        MinText = Units.FormatSensor(r.Kind, r.Min);
        MaxText = Units.FormatSensor(r.Kind, r.Max);
        Severity = severity;
        if (r.Value is double v)
        {
            _buffer.Add(v);
            History = _buffer.ToArray();
        }
    }
}

/// <summary>Groupe de capteurs d'un même composant.</summary>
public sealed partial class HardwareGroupViewModel : ObservableObject
{
    public HardwareGroupViewModel(string name, HardwareCategory category)
    {
        Name = name;
        Category = category;
    }

    public string Name { get; }
    public HardwareCategory Category { get; }
    public ObservableCollection<SensorRowViewModel> Rows { get; } = [];

    [ObservableProperty] private bool _isVisible = true;
    /// <summary>Pire voyant du groupe (pour l'en-tête).</summary>
    [ObservableProperty] private Severity _worst = Severity.Unknown;
}

/// <summary>
/// État des capteurs côté interface, partagé par les pages Accueil et Capteurs.
/// Reçoit les relevés du thread de fond et les applique sur le thread de l'interface.
/// </summary>
public sealed partial class SensorHub : ObservableObject
{
    private readonly AppServices _services;
    private readonly Dictionary<string, SensorRowViewModel> _rows = [];
    private readonly Dictionary<string, HardwareGroupViewModel> _groups = [];
    private SensorKind? _filter;

    public SensorHub(AppServices services)
    {
        _services = services;
        _services.Sensors.Updated += OnUpdated;
    }

    public ObservableCollection<HardwareGroupViewModel> Groups { get; } = [];

    [ObservableProperty] private string _cpuTemp = "—";
    [ObservableProperty] private Severity _cpuTempSeverity = Severity.Unknown;
    [ObservableProperty] private string _gpuTemp = "—";
    [ObservableProperty] private Severity _gpuTempSeverity = Severity.Unknown;
    [ObservableProperty] private string _cpuLoad = "—";
    [ObservableProperty] private string _cpuPower = "—";
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private int _sensorCount;

    /// <summary>Filtre par type (null = tout afficher).</summary>
    public void SetFilter(SensorKind? kind)
    {
        _filter = kind;
        ApplyFilter();
    }

    private void OnUpdated(IReadOnlyList<SensorReading> readings)
    {
        // On repasse sur le thread de l'interface, sans bloquer le thread des capteurs
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => Apply(readings)));
    }

    private void Apply(IReadOnlyList<SensorReading> readings)
    {
        var eval = _services.Evaluator;
        var points = _services.Settings.SensorHistoryPoints;
        var touchedGroups = new HashSet<HardwareGroupViewModel>();

        foreach (var r in readings)
        {
            if (!_rows.TryGetValue(r.Id, out var row) && r.Value is null)
                continue; // capteur muet (ex. CPU sans pilote) : affiché seulement quand il mesure quelque chose

            if (!_groups.TryGetValue(r.HardwareName, out var group))
            {
                group = new HardwareGroupViewModel(r.HardwareName, r.Category);
                _groups[r.HardwareName] = group;
                Groups.Add(group);
            }

            if (row is null)
            {
                row = new SensorRowViewModel(r, points) { IsVisible = Matches(r.Kind) };
                _rows[r.Id] = row;
                // Tri : par type puis par nom, pour une lecture stable
                var index = 0;
                while (index < group.Rows.Count && Compare(group.Rows[index], row) <= 0) index++;
                group.Rows.Insert(index, row);
            }

            row.Update(r, eval.Evaluate(r));
            touchedGroups.Add(group);
        }

        foreach (var g in touchedGroups)
        {
            g.Worst = g.Rows.Select(x => x.Severity).DefaultIfEmpty(Severity.Unknown).Max();
            g.IsVisible = g.Rows.Any(x => x.IsVisible);
        }

        var cpuT = SensorSummary.CpuTemperature(readings);
        CpuTemp = Units.FormatSensor(SensorKind.Temperature, cpuT?.Value);
        CpuTempSeverity = cpuT is null ? Severity.Unknown : eval.Evaluate(cpuT);
        var gpuT = SensorSummary.GpuTemperature(readings);
        GpuTemp = Units.FormatSensor(SensorKind.Temperature, gpuT?.Value);
        GpuTempSeverity = gpuT is null ? Severity.Unknown : eval.Evaluate(gpuT);
        CpuLoad = Units.FormatSensor(SensorKind.Load, SensorSummary.CpuLoad(readings)?.Value);
        CpuPower = Units.FormatSensor(SensorKind.Power, SensorSummary.CpuPower(readings)?.Value);
        SensorCount = readings.Count;
        HasData = readings.Count > 0;
    }

    private static int Compare(SensorRowViewModel a, SensorRowViewModel b)
    {
        var k = ((int)a.Kind).CompareTo((int)b.Kind);
        return k != 0 ? k : SensorText.NaturalCompare(a.Name, b.Name);
    }

    private bool Matches(SensorKind kind) => _filter is null || _filter == kind;

    private void ApplyFilter()
    {
        foreach (var g in Groups)
        {
            foreach (var row in g.Rows) row.IsVisible = Matches(row.Kind);
            g.IsVisible = g.Rows.Any(x => x.IsVisible);
        }
    }
}
