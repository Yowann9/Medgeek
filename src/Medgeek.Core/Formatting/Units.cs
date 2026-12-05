using System.Globalization;
using Medgeek.Core.Sensors;

namespace Medgeek.Core.Formatting;

/// <summary>Mise en forme des valeurs pour l'affichage (en français).</summary>
public static class Units
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Taille lisible : 512 o, 1,5 Ko, 931,5 Go… (base 1024).</summary>
    public static string FormatBytes(double bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To", "Po"];
        if (bytes < 0) return "-" + FormatBytes(-bytes);
        int i = 0;
        while (bytes >= 1024 && i < units.Length - 1)
        {
            bytes /= 1024;
            i++;
        }
        return i == 0
            ? string.Create(Fr, $"{bytes:0} {units[i]}")
            : string.Create(Fr, $"{bytes:0.#} {units[i]}");
    }

    /// <summary>Valeur de capteur avec son unité.</summary>
    public static string FormatSensor(SensorKind kind, double? value)
    {
        if (value is not double v || double.IsNaN(v)) return "—";
        return kind switch
        {
            SensorKind.Temperature => string.Create(Fr, $"{v:0.0} °C"),
            SensorKind.Clock => v >= 1000 ? string.Create(Fr, $"{v / 1000:0.00} GHz") : string.Create(Fr, $"{v:0} MHz"),
            SensorKind.Load or SensorKind.Control or SensorKind.Level => string.Create(Fr, $"{v:0.0} %"),
            SensorKind.Fan => string.Create(Fr, $"{v:0} tr/min"),
            SensorKind.Voltage => string.Create(Fr, $"{v:0.000} V"),
            SensorKind.Current => string.Create(Fr, $"{v:0.00} A"),
            SensorKind.Power => string.Create(Fr, $"{v:0.0} W"),
            SensorKind.Data => string.Create(Fr, $"{v:0.0} Go"),
            SensorKind.Throughput => FormatBytes(v) + "/s",
            _ => string.Create(Fr, $"{v:0.##}"),
        };
    }

    /// <summary>Libellé français d'un type de capteur.</summary>
    public static string KindLabel(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "Températures",
        SensorKind.Clock => "Fréquences",
        SensorKind.Load => "Charges",
        SensorKind.Fan => "Ventilateurs",
        SensorKind.Voltage => "Tensions",
        SensorKind.Current => "Intensités",
        SensorKind.Power => "Puissances",
        SensorKind.Control => "Commandes ventilateurs",
        SensorKind.Level => "Niveaux",
        SensorKind.Data => "Données",
        SensorKind.Throughput => "Débits",
        SensorKind.Factor => "Facteurs",
        _ => "Autres",
    };

    /// <summary>Durée lisible : "3 j 4 h 12 min".</summary>
    public static string FormatDuration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{(int)t.TotalSeconds} s";
        var parts = new List<string>();
        if (t.Days > 0) parts.Add($"{t.Days} j");
        if (t.Hours > 0) parts.Add($"{t.Hours} h");
        if (t.Minutes > 0) parts.Add($"{t.Minutes} min");
        return string.Join(' ', parts);
    }
}
