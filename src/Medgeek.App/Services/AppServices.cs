using Medgeek.Core;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;
using Medgeek.Core.Settings;
using Medgeek.Hardware.Driver;
using Medgeek.Hardware.Inventory;
using Medgeek.Hardware.Sensors;

namespace Medgeek.App.Services;

/// <summary>
/// Point central des services de l'application (composition manuelle, sans conteneur).
/// </summary>
public sealed class AppServices : IDisposable
{
    private int _disposed;

    public AppServices(AppPaths paths, AppSettings settings)
    {
        Paths = paths;
        Settings = settings;
        Driver = new PawnIoDriverManager(paths);
        Sensors = new LhmSensorService();
        Inventory = new WmiInventoryService();
        Evaluator = new ThresholdEvaluator(settings.Thresholds);
    }

    public AppPaths Paths { get; }
    public AppSettings Settings { get; }
    public PawnIoDriverManager Driver { get; }
    public LhmSensorService Sensors { get; }
    public WmiInventoryService Inventory { get; }
    public ThresholdEvaluator Evaluator { get; private set; }

    /// <summary>Espace libéré pendant la session (pour le rapport final).</summary>
    public long SessionFreedBytes { get; set; }

    /// <summary>Stress tests réalisés pendant la session (repris dans le rapport d'intervention).</summary>
    public List<Medgeek.Stress.StressResult> StressResults { get; } = [];

    private Task<string?>? _restorePoint;

    /// <summary>
    /// Crée UN point de restauration par session, avant la première modification du PC.
    /// Renvoie null si réussi, sinon le message d'erreur (l'action continue : le point de
    /// restauration est une sécurité supplémentaire, les sauvegardes propres à chaque module restent faites).
    /// </summary>
    public Task<string?> EnsureRestorePointAsync() =>
        _restorePoint ??= Task.Run(() => Medgeek.Diagnostic.RestorePoint.Create($"Medgeek - intervention du {DateTime.Now:dd/MM/yyyy HH:mm}"));

    /// <summary>Catalogue des logiciels (data\catalogue-logiciels.json à côté de l'exe).</summary>
    public string CatalogFile => System.IO.Path.Combine(Paths.DataDirectory, "catalogue-logiciels.json");

    /// <summary>À appeler après modification des seuils.</summary>
    public void ReloadThresholds() => Evaluator = new ThresholdEvaluator(Settings.Thresholds);

    public void SaveSettings()
    {
        if (!SettingsStore.TrySave(Paths.SettingsFile, Settings))
            AppLog.Warn("Enregistrement des paramètres impossible (clé protégée en écriture ?)");
    }

    /// <summary>Remet le PC en l'état : ferme les capteurs PUIS retire le pilote. Idempotent.</summary>
    public void Dispose()
    {
        // Peut être appelé depuis plusieurs chemins (fermeture, crash, fin de session) : une seule exécution
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { Sensors.Stop(); } catch (Exception ex) { AppLog.Warn("Arrêt des capteurs", ex); }
        try { Driver.Unload(); } catch (Exception ex) { AppLog.Warn("Retrait du pilote", ex); }
    }
}
