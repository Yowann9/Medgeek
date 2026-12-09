namespace Medgeek.Core.Sensors;

/// <summary>Règles de nettoyage et de tri des capteurs.</summary>
public static class SensorText
{
    /// <summary>
    /// Une valeur nulle ou négative de température, fréquence, tension ou puissance signifie
    /// « non mesuré » (cas typique : capteur CPU sans pilote) : on la remplace par null pour
    /// afficher « — » au lieu d'un faux 0. Les ventilateurs à 0 tr/min restent (arrêt réel).
    /// </summary>
    public static double? Normalize(SensorKind kind, double? value)
    {
        if (value is not double v || double.IsNaN(v) || double.IsInfinity(v)) return null;
        return (kind is SensorKind.Temperature or SensorKind.Clock or SensorKind.Voltage or SensorKind.Power) && v <= 0
            ? null
            : v;
    }

    /// <summary>
    /// Capteurs qui affichent une LIMITE et non une mesure (seuils SMART des SSD, etc.) :
    /// ils ne doivent jamais déclencher d'alerte.
    /// </summary>
    public static bool IsLimit(string sensorName) =>
        sensorName.Contains("Warning Temperature", StringComparison.OrdinalIgnoreCase)
        || sensorName.Contains("Critical Temperature", StringComparison.OrdinalIgnoreCase)
        || sensorName.Contains("Threshold", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Entrée de température générique d'une puce de carte mère (« Temperature #6 ») qui ne bouge
    /// jamais et affiche une valeur impossible (3 °C, 93 °C, 127 °C…) : aucune sonde n'y est
    /// branchée, le chiffre ne veut rien dire. Ces entrées ne déclenchent pas d'alerte.
    /// </summary>
    public static bool IsUnpluggedProbe(SensorReading r) =>
        r.Category == HardwareCategory.Motherboard
        && r.Kind == SensorKind.Temperature
        && System.Text.RegularExpressions.Regex.IsMatch(r.Name, @"^(Temperature|AUXTIN|SYSTIN|PECI Agent)\s*#?\d*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        && r.Value is double v && r.Min is double mn && r.Max is double mx
        && mn == mx && mx == v
        && (v <= 10 || v >= 85);

    /// <summary>Comparaison « naturelle » : Core #2 avant Core #10.</summary>
    public static int NaturalCompare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
