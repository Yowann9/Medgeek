using System.Diagnostics.Eventing.Reader;

namespace Medgeek.Diagnostic;

/// <summary>Un événement simplifié du journal Windows.</summary>
public sealed record LogEvent(DateTime When, string Provider, int Id, string Level, string Message);

/// <summary>Lecture des journaux d'événements par requêtes XPath (rapide, côté système).</summary>
internal static class EventLogs
{
    private const long MsPerDay = 86_400_000L;

    /// <summary>Événements d'un journal correspondant aux fournisseurs/identifiants, sur N jours.</summary>
    /// <param name="withMessage">Formater le message (plus lent : à réserver aux petites requêtes).</param>
    public static List<LogEvent> Query(string log, string filter, int days, int max = 500, bool withMessage = false)
    {
        var xpath = $"*[System[{filter} and TimeCreated[timediff(@SystemTime) <= {days * MsPerDay}]]]";
        var list = new List<LogEvent>();
        var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        for (var record = reader.ReadEvent(); record is not null && list.Count < max; record = reader.ReadEvent())
        {
            using (record)
            {
                string message = "";
                if (withMessage)
                {
                    try { message = record.FormatDescription() ?? ""; }
                    catch { message = ""; }
                    if (message.Length == 0 && record.Properties.Count > 0)
                        message = string.Join(" ", record.Properties.Select(p => p.Value?.ToString()));
                }
                list.Add(new LogEvent(
                    record.TimeCreated ?? DateTime.MinValue,
                    record.ProviderName ?? "",
                    record.Id,
                    LevelName(record.Level),
                    message));
            }
        }
        return list;
    }

    public static string Provider(string name) => $"Provider[@Name='{name}']";

    public static string Ids(params int[] ids) => "(" + string.Join(" or ", ids.Select(i => $"EventID={i}")) + ")";

    /// <summary>Niveaux : 1 critique, 2 erreur, 3 avertissement.</summary>
    public static string Levels(params int[] levels) => "(" + string.Join(" or ", levels.Select(l => $"Level={l}")) + ")";

    private static string LevelName(byte? level) => level switch
    {
        1 => "Critique",
        2 => "Erreur",
        3 => "Avertissement",
        4 => "Information",
        _ => "",
    };
}
