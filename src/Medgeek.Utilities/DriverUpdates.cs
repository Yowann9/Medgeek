using System.Globalization;
using System.Management;
using Medgeek.Core.Details;
using Medgeek.Core.Logging;

namespace Medgeek.Utilities;

/// <summary>
/// Mises à jour de pilotes façon Driver Booster, mais uniquement depuis la source officielle :
/// l'agent Windows Update (catalogue Microsoft où les fabricants publient leurs pilotes signés).
/// </summary>
public sealed class DriverUpdateService
{
    private readonly Dictionary<string, object> _updates = new(StringComparer.OrdinalIgnoreCase);
    private object? _session;

    /// <summary>Recherche les pilotes plus récents proposés par Windows Update (1 à 3 minutes).</summary>
    public Task<List<DriverUpdateInfo>> SearchAsync(CancellationToken ct) => Task.Run(() =>
    {
        _updates.Clear();
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                   ?? throw new InvalidOperationException("Agent Windows Update absent de ce Windows.");
        dynamic session = Activator.CreateInstance(type)!;
        _session = session;
        try { session.ClientApplicationID = "Medgeek"; } catch { /* facultatif */ }
        dynamic searcher = session.CreateUpdateSearcher();
        try { searcher.ServerSelection = 2; } catch { /* 2 = Windows Update (pas le serveur d'entreprise) */ }
        try { searcher.Online = true; } catch { /* facultatif */ }
        ct.ThrowIfCancellationRequested();
        dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
        var list = new List<DriverUpdateInfo>();
        int count = result.Updates.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic u = result.Updates.Item(i);
            try
            {
                string id = u.Identity.UpdateID;
                DateTime? date = null;
                try { date = (DateTime)u.DriverVerDate; } catch { /* absente */ }
                long size = 0;
                try { size = Convert.ToInt64(u.MaxDownloadSize); } catch { /* inconnue */ }
                list.Add(new DriverUpdateInfo(id, (string)u.Title, S(() => u.DriverManufacturer), S(() => u.DriverModel),
                    S(() => u.DriverClass), date, S(() => u.DriverHardwareID), size));
                _updates[id] = u;
            }
            catch (Exception ex) { AppLog.Warn("Pilote Windows Update illisible", ex); }
        }
        AppLog.Info($"Pilotes : {list.Count} mise(s) à jour proposée(s) par Windows Update.");
        return list;
    }, ct);

    private static string S(Func<object?> get)
    {
        try { return get()?.ToString() ?? ""; } catch { return ""; }
    }

    /// <summary>Télécharge puis installe un pilote ; renvoie (code résultat, redémarrage nécessaire).</summary>
    public Task<(int Code, bool Reboot)> InstallAsync(string updateId, CancellationToken ct) => Task.Run(() =>
    {
        if (_session is null || !_updates.TryGetValue(updateId, out var obj)) throw new InvalidOperationException("Relancez la recherche.");
        dynamic session = _session;
        dynamic u = obj;
        try { if (!(bool)u.EulaAccepted) u.AcceptEula(); } catch { /* pas de licence */ }
        var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!;
        dynamic coll = Activator.CreateInstance(collType)!;
        coll.Add(u);
        ct.ThrowIfCancellationRequested();
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = coll;
        downloader.Download();
        ct.ThrowIfCancellationRequested();
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = coll;
        try { installer.ForceQuiet = true; } catch { /* facultatif */ }
        dynamic res = installer.Install();
        int code = (int)res.ResultCode;
        bool reboot = false;
        try { reboot = (bool)res.RebootRequired; } catch { }
        return (code, reboot);
    }, ct);

    /// <summary>Identifiants matériels des pilotes installés (→ date) et des périphériques sans pilote.</summary>
    public static (Dictionary<string, DateTime?> Installed, HashSet<string> Missing) HardwareState()
    {
        var installed = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        var missing = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using (var s = new ManagementObjectSearcher("root\\cimv2", "SELECT HardWareID, DriverDate FROM Win32_PnPSignedDriver"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        if (o["HardWareID"] is not string hw || hw.Length == 0) continue;
                        DateTime? date = null;
                        if (o["DriverDate"] is string d && d.Length >= 8 &&
                            DateTime.TryParseExact(d[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) date = dt;
                        var key = hw.ToUpperInvariant();
                        if (!installed.TryGetValue(key, out var prev) || (date ?? DateTime.MinValue) > (prev ?? DateTime.MinValue)) installed[key] = date;
                    }
            using (var s = new ManagementObjectSearcher("root\\cimv2", "SELECT HardwareID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        if (o["ConfigManagerErrorCode"] is uint code && code == 22) continue; // désactivé volontairement
                        if (o["HardwareID"] is string[] ids)
                            foreach (var id in ids) missing.Add(id.ToUpperInvariant());
                    }
        }
        catch (Exception ex) { AppLog.Warn("État des pilotes", ex); }
        return (installed, missing);
    }

    /// <summary>Pilotes installés des périphériques importants (hors pilotes génériques Microsoft).</summary>
    public static List<InstalledDriver> Installed()
    {
        var list = new List<InstalledDriver>();
        try
        {
            using var s = new ManagementObjectSearcher("root\\cimv2",
                "SELECT DeviceName, DriverProviderName, DriverVersion, DriverDate, DeviceClass FROM Win32_PnPSignedDriver");
            foreach (ManagementObject o in s.Get())
            {
                using (o)
                {
                    var name = o["DeviceName"] as string;
                    var cls = o["DeviceClass"] as string ?? "";
                    var provider = o["DriverProviderName"] as string ?? "";
                    if (string.IsNullOrWhiteSpace(name) || !DriverSources.ImportantClasses.Contains(cls)) continue;
                    if (provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime? date = null;
                    if (o["DriverDate"] is string d && d.Length >= 8 &&
                        DateTime.TryParseExact(d[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) date = dt;
                    list.Add(new InstalledDriver(name, provider, o["DriverVersion"] as string ?? "", date, cls));
                }
            }
        }
        catch (Exception ex) { AppLog.Warn("Liste des pilotes installés", ex); }
        return list
            .GroupBy(d => d.Device + "|" + d.Version)
            .Select(g => g.First())
            .OrderBy(d => DriverSources.ClassText(d.DeviceClass))
            .ThenBy(d => d.Device)
            .ToList();
    }
}
