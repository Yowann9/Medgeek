using System.Text.Json;
using System.Text.Json.Serialization;
using Medgeek.Core.Sensors;
using Medgeek.Core.Stress;

namespace Medgeek.Core.Settings;

/// <summary>Coordonnées de l'entreprise, reprises dans les rapports.</summary>
public sealed class CompanyInfo
{
    public string Name { get; set; } = "CLIC 58";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Website { get; set; } = "";
    public string Siret { get; set; } = "";
    /// <summary>Chemin du logo, relatif au dossier de l'exe (ex. "logo.png").</summary>
    public string LogoPath { get; set; } = "logo.png";
}

/// <summary>Paramètres de l'application, stockés dans settings.json à côté de l'exe.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public CompanyInfo Company { get; set; } = new();

    /// <summary>Intervalle de rafraîchissement des capteurs, en millisecondes.</summary>
    public int SensorRefreshMs { get; set; } = 1000;

    /// <summary>Nombre de points conservés pour les mini-graphiques.</summary>
    public int SensorHistoryPoints { get; set; } = 120;

    /// <summary>Charger automatiquement le pilote de capteurs au démarrage.</summary>
    public bool AutoLoadSensorDriver { get; set; } = true;

    public List<ThresholdRule> Thresholds { get; set; } = ThresholdEvaluator.DefaultRules();

    /// <summary>Seuils d'arrêt automatique des stress tests (bornés à des valeurs sûres).</summary>
    public StressLimits Stress { get; set; } = new();

    /// <summary>Normalise les valeurs aberrantes (fichier modifié à la main).</summary>
    public void Sanitize()
    {
        Company ??= new CompanyInfo();
        Thresholds ??= ThresholdEvaluator.DefaultRules();
        Stress = (Stress ?? new StressLimits()).Sanitized();
        SensorRefreshMs = Math.Clamp(SensorRefreshMs, 250, 10_000);
        SensorHistoryPoints = Math.Clamp(SensorHistoryPoints, 10, 3600);
    }
}

/// <summary>Lecture / écriture du fichier de paramètres JSON.</summary>
public static class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Charge les paramètres. Si le fichier n'existe pas, il est créé avec les valeurs par défaut.
    /// Si le fichier est illisible, il est renommé en .bak et les valeurs par défaut sont utilisées.
    /// </summary>
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new AppSettings();
            TrySave(path, fresh);
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.Sanitize();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Copy(path, path + ".bak", overwrite: true); } catch { /* sans importance */ }
            return new AppSettings();
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Écriture atomique : fichier temporaire puis remplacement
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static bool TrySave(string path, AppSettings settings)
    {
        try { Save(path, settings); return true; }
        catch { return false; }
    }
}
