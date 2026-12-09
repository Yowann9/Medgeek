namespace Medgeek.Core.Sensors;

/// <summary>
/// Seuil d'alerte configurable. Une règle s'applique à un type de capteur,
/// éventuellement restreint à une famille de matériel et/ou à un nom de capteur.
/// </summary>
public sealed class ThresholdRule
{
    /// <summary>Famille de matériel visée (Any = toutes).</summary>
    public HardwareCategory Category { get; set; } = HardwareCategory.Any;

    /// <summary>Type de capteur visé.</summary>
    public SensorKind Kind { get; set; }

    /// <summary>Si renseigné, le nom du capteur doit contenir ce texte (insensible à la casse).</summary>
    public string? NameContains { get; set; }

    /// <summary>Valeur à partir de laquelle on passe en orange.</summary>
    public double Warning { get; set; }

    /// <summary>Valeur à partir de laquelle on passe en rouge.</summary>
    public double Critical { get; set; }

    /// <summary>
    /// Vrai si une valeur BASSE est mauvaise (ex. tension 12 V trop basse).
    /// Dans ce cas l'alerte se déclenche quand la valeur descend sous les seuils.
    /// </summary>
    public bool LowerIsWorse { get; set; }

    /// <summary>Score de spécificité : plus la règle est précise, plus elle est prioritaire.</summary>
    internal int Specificity =>
        (Category != HardwareCategory.Any ? 1 : 0) + (string.IsNullOrWhiteSpace(NameContains) ? 0 : 2);

    internal bool Matches(SensorReading r) =>
        r.Kind == Kind
        && (Category == HardwareCategory.Any || Category == r.Category)
        && (string.IsNullOrWhiteSpace(NameContains)
            || r.Name.Contains(NameContains, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Évalue la gravité d'une lecture de capteur selon les règles configurées.</summary>
public sealed class ThresholdEvaluator
{
    private readonly IReadOnlyList<ThresholdRule> _rules;

    public ThresholdEvaluator(IEnumerable<ThresholdRule> rules)
    {
        _rules = rules.ToList();
    }

    /// <summary>Retourne la règle la plus spécifique qui s'applique, ou null.</summary>
    public ThresholdRule? FindRule(SensorReading reading) =>
        _rules.Where(r => r.Matches(reading))
              .OrderByDescending(r => r.Specificity)
              .FirstOrDefault();

    /// <summary>Calcule le voyant d'une lecture (Unknown si pas de valeur, Ok si aucune règle).</summary>
    public Severity Evaluate(SensorReading reading)
    {
        if (reading.Value is not double v || double.IsNaN(v))
            return Severity.Unknown;

        // Une limite (seuil SMART…) n'est pas une mesure : jamais d'alerte
        if (SensorText.IsLimit(reading.Name))
            return Severity.Info;

        // Entrée de carte mère sans sonde (valeur figée et impossible) : grisée, jamais rouge
        if (SensorText.IsUnpluggedProbe(reading))
            return Severity.Unknown;

        var rule = FindRule(reading);
        if (rule is null)
            return Severity.Ok;

        if (rule.LowerIsWorse)
        {
            if (v <= rule.Critical) return Severity.Critical;
            if (v <= rule.Warning) return Severity.Warning;
            return Severity.Ok;
        }

        if (v >= rule.Critical) return Severity.Critical;
        if (v >= rule.Warning) return Severity.Warning;
        return Severity.Ok;
    }

    /// <summary>Seuils par défaut, raisonnables pour un atelier.</summary>
    public static List<ThresholdRule> DefaultRules() =>
    [
        new() { Category = HardwareCategory.Cpu, Kind = SensorKind.Temperature, Warning = 80, Critical = 90 },
        new() { Category = HardwareCategory.Gpu, Kind = SensorKind.Temperature, Warning = 80, Critical = 88 },
        // Le point chaud GPU (hotspot) et la mémoire GDDR tolèrent plus
        new() { Category = HardwareCategory.Gpu, Kind = SensorKind.Temperature, NameContains = "Hot Spot", Warning = 95, Critical = 105 },
        new() { Category = HardwareCategory.Gpu, Kind = SensorKind.Temperature, NameContains = "Memory", Warning = 95, Critical = 105 },
        new() { Category = HardwareCategory.Storage, Kind = SensorKind.Temperature, Warning = 55, Critical = 65 },
        new() { Category = HardwareCategory.Motherboard, Kind = SensorKind.Temperature, Warning = 70, Critical = 85 },
        new() { Category = HardwareCategory.Memory, Kind = SensorKind.Temperature, Warning = 70, Critical = 85 },
        new() { Category = HardwareCategory.Battery, Kind = SensorKind.Temperature, Warning = 45, Critical = 55 },
        // Usure SSD (niveau de vie restante, en %) : bas = mauvais
        new() { Category = HardwareCategory.Storage, Kind = SensorKind.Level, NameContains = "Available Spare", Warning = 20, Critical = 10, LowerIsWorse = true },
        // Durée de vie restante du SSD (%) : bas = mauvais
        new() { Category = HardwareCategory.Storage, Kind = SensorKind.Level, NameContains = "Life", Warning = 30, Critical = 10, LowerIsWorse = true },
    ];
}
