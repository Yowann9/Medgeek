using LibreHardwareMonitor.Hardware;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;

namespace Medgeek.Hardware.Sensors;

/// <summary>Résumé d'un composant détecté par la bibliothèque de capteurs.</summary>
public sealed record SensorHardware(string Name, HardwareCategory Category);

/// <summary>
/// Lit les capteurs en continu via LibreHardwareMonitorLib, sur un thread de fond.
/// Les lectures sont publiées par l'événement <see cref="Updated"/> (sur le thread de fond :
/// l'interface doit repasser sur son propre thread).
/// </summary>
public sealed class LhmSensorService : IDisposable
{
    private readonly object _gate = new();
    private Computer? _computer;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly D3dkmtGpuSensors _gpuWindows = new();

    /// <summary>Nouvelle série de lectures disponible.</summary>
    public event Action<IReadOnlyList<SensorReading>>? Updated;

    /// <summary>Composants détectés (disponible après le premier relevé).</summary>
    public IReadOnlyList<SensorHardware> Hardware { get; private set; } = [];

    /// <summary>Dernières lectures connues.</summary>
    public IReadOnlyList<SensorReading> Latest { get; private set; } = [];

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Démarre la lecture périodique. L'ouverture de la bibliothèque se fait en arrière-plan.</summary>
    public void Start(int intervalMs)
    {
        lock (_gate)
        {
            if (IsRunning) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _loop = Task.Run(() => RunAsync(intervalMs, ct), ct);
        }
    }

    private async Task RunAsync(int intervalMs, CancellationToken ct)
    {
        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsStorageEnabled = true,
                IsBatteryEnabled = true,
                IsPsuEnabled = true,
                IsNetworkEnabled = false, // inutile ici et coûteux
            };
            computer.Open();
            _computer = computer;
            AppLog.Info("Bibliothèque de capteurs ouverte.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Ouverture de la bibliothèque de capteurs impossible", ex);
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var readings = Poll();
                Latest = readings;
                Updated?.Invoke(readings);
            }
            catch (Exception ex)
            {
                // Un capteur défaillant ne doit jamais arrêter la surveillance
                AppLog.Warn("Relevé des capteurs en erreur", ex);
            }

            try { await Task.Delay(intervalMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private List<SensorReading> Poll()
    {
        var computer = _computer;
        if (computer is null) return [];

        var readings = new List<SensorReading>(256);
        var hardware = new List<SensorHardware>();

        foreach (var hw in computer.Hardware)
        {
            UpdateSafe(hw);
            var category = MapCategory(hw.HardwareType.ToString());
            hardware.Add(new SensorHardware(hw.Name, category));
            Collect(hw, hw.Name, category, readings);

            foreach (var sub in hw.SubHardware)
            {
                UpdateSafe(sub);
                // Les sous-composants (puce Super I/O, etc.) sont rattachés à leur parent
                Collect(sub, $"{hw.Name} — {sub.Name}", category, readings);
            }
        }

        // Complément : capteurs GPU fournis par Windows pour les cartes que LHM ne lit pas
        var gpusWithTemperature = readings
            .Where(r => r.Category == HardwareCategory.Gpu && r.Kind == SensorKind.Temperature && r.Value is not null)
            .Select(r => r.HardwareName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _gpuWindows.Collect(gpusWithTemperature, readings);

        Hardware = hardware;
        return readings;
    }

    private static void UpdateSafe(IHardware hw)
    {
        try { hw.Update(); }
        catch (Exception ex) { AppLog.Warn($"Mise à jour de « {hw.Name} » impossible", ex); }
    }

    private static void Collect(IHardware hw, string hardwareName, HardwareCategory category, List<SensorReading> into)
    {
        foreach (var s in hw.Sensors)
        {
            var kind = MapKind(s.SensorType.ToString());
            into.Add(new SensorReading(
                s.Identifier.ToString(),
                hardwareName,
                category,
                s.Name,
                kind,
                SensorText.Normalize(kind, ToDouble(s.Value)),
                SensorText.Normalize(kind, ToDouble(s.Min)),
                SensorText.Normalize(kind, ToDouble(s.Max))));
        }
    }

    private static double? ToDouble(float? f) => f is float v && !float.IsNaN(v) ? v : null;

    /// <summary>Type de matériel LHM → catégorie Medgeek (par nom, pour rester compatible entre versions).</summary>
    internal static HardwareCategory MapCategory(string hardwareType) => hardwareType switch
    {
        "Cpu" => HardwareCategory.Cpu,
        "GpuNvidia" or "GpuAmd" or "GpuIntel" => HardwareCategory.Gpu,
        "Memory" => HardwareCategory.Memory,
        "Motherboard" or "SuperIO" or "EmbeddedController" => HardwareCategory.Motherboard,
        "Storage" => HardwareCategory.Storage,
        "Battery" => HardwareCategory.Battery,
        "Psu" => HardwareCategory.Psu,
        "Network" => HardwareCategory.Network,
        "Cooler" => HardwareCategory.Controller,
        _ => HardwareCategory.Other,
    };

    /// <summary>Type de capteur LHM → type Medgeek.</summary>
    internal static SensorKind MapKind(string sensorType) => sensorType switch
    {
        "Temperature" => SensorKind.Temperature,
        "Clock" or "Frequency" => SensorKind.Clock,
        "Load" => SensorKind.Load,
        "Fan" => SensorKind.Fan,
        "Voltage" => SensorKind.Voltage,
        "Current" => SensorKind.Current,
        "Power" => SensorKind.Power,
        "Control" => SensorKind.Control,
        "Level" => SensorKind.Level,
        "Data" or "SmallData" => SensorKind.Data,
        "Throughput" => SensorKind.Throughput,
        "Factor" => SensorKind.Factor,
        _ => SensorKind.Other,
    };

    /// <summary>Arrête la lecture et ferme la bibliothèque (libère le pilote).</summary>
    public void Stop()
    {
        Task? loop;
        lock (_gate)
        {
            _cts?.Cancel();
            loop = _loop;
        }
        try { loop?.Wait(TimeSpan.FromSeconds(5)); } catch { /* annulation */ }
        try { _computer?.Close(); } catch (Exception ex) { AppLog.Warn("Fermeture des capteurs", ex); }
        try { _gpuWindows.Dispose(); } catch { /* sans importance */ }
        _computer = null;
    }

    public void Dispose() => Stop();
}
