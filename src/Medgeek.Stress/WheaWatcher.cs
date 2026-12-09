using System.Diagnostics.Eventing.Reader;
using Medgeek.Core.Logging;

namespace Medgeek.Stress;

/// <summary>
/// Surveille en direct les erreurs matérielles signalées par Windows (WHEA : processeur, cache,
/// bus PCIe, mémoire). Une erreur « corrigée » passe inaperçue pour l'utilisateur mais révèle
/// un système à la limite : c'est l'un des meilleurs indicateurs d'instabilité.
/// </summary>
internal sealed class WheaWatcher : IDisposable
{
    private readonly EventLogWatcher? _watcher;

    public WheaWatcher(Action<string> onError)
    {
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger']]]");
            _watcher = new EventLogWatcher(query);
            _watcher.EventRecordWritten += (_, e) =>
            {
                if (e.EventRecord is null) return;
                using var record = e.EventRecord;
                string text;
                try { text = record.FormatDescription() ?? ""; } catch { text = ""; }
                var first = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                onError($"Erreur matérielle WHEA (événement {record.Id}{(record.Id == 19 || record.Id == 47 ? ", corrigée" : "")}) : {first}");
            };
            _watcher.Enabled = true;
            IsActive = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Surveillance WHEA indisponible", ex);
        }
    }

    public bool IsActive { get; }

    public void Dispose()
    {
        try
        {
            if (_watcher is not null) _watcher.Enabled = false;
            _watcher?.Dispose();
        }
        catch { /* fermeture */ }
    }
}
