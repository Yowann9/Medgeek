using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using Medgeek.Core;
using Medgeek.Core.Details;
using Medgeek.Core.Logging;

namespace Medgeek.Hardware.Details;

/// <summary>Test de connexion façon UserDiag : passerelle, Internet, DNS, HTTPS, IP publique, débit.</summary>
public static class ConnectionTester
{
    private const string SpeedUrl = "https://speed.cloudflare.com/__down?bytes=50000000";

    public static async Task<List<ConnectionStep>> RunAsync(IProgress<ConnectionStep>? progress, CancellationToken ct)
    {
        var steps = new List<ConnectionStep>();
        void Report(string name, Severity sev, string result)
        {
            var s = new ConnectionStep(name, sev, result);
            steps.Add(s);
            progress?.Report(s);
        }

        // 1. Carte réseau
        var nets = DetailsCollector.ReadNetwork();
        var active = nets.FirstOrDefault(n => n.Up && n.Gateways.Count > 0 && !DetailsCollector.IsVirtualAdapter(n.Description))
                     ?? nets.FirstOrDefault(n => n.Up && n.Gateways.Count > 0);
        if (active is null)
        {
            Report("Carte réseau", Severity.Critical, "Aucune carte connectée à un réseau (câble débranché, Wi-Fi coupé ou pilote absent).");
            return steps;
        }
        Report("Carte réseau", Severity.Ok, $"{active.Type} — {active.Description}" + (active.SpeedMbps > 0 ? $" ({active.SpeedMbps} Mb/s)" : ""));

        // 2. Box / passerelle
        var gw = active.Gateways.FirstOrDefault(g => g.Contains('.')) ?? active.Gateways[0];
        var gwMs = await PingAsync(gw, ct);
        Report("Box (passerelle)", gwMs is null ? Severity.Critical : gwMs < 20 ? Severity.Ok : Severity.Warning,
            gwMs is null ? $"{gw} ne répond pas : problème entre le PC et la box (Wi-Fi faible, câble, box)." : $"{gw} répond en {gwMs:0} ms.");

        // 3. Internet par adresse IP
        var netMs = await PingAsync("1.1.1.1", ct) ?? await PingAsync("8.8.8.8", ct);
        Report("Internet", netMs is null ? Severity.Critical : ConnectionVerdict.ForLatency(netMs.Value),
            netMs is null ? "Aucune réponse d'Internet : la box n'est pas connectée ou un pare-feu bloque." : $"Latence {netMs:0} ms.");

        // 4. DNS
        var sw = Stopwatch.StartNew();
        try
        {
            var addr = await Dns.GetHostAddressesAsync("www.microsoft.com", ct);
            Report("Résolution des noms (DNS)", addr.Length > 0 ? Severity.Ok : Severity.Critical,
                $"Fonctionne ({sw.ElapsedMilliseconds} ms). Serveurs : {string.Join(", ", active.Dns.Take(3))}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report("Résolution des noms (DNS)", Severity.Critical,
                $"Échec : les sites ne s'ouvrent pas par leur nom. Serveurs : {string.Join(", ", active.Dns.Take(3))}. Essayer la réparation DNS / Winsock (page Anti-adware).");
        }

        using var http = new HttpClient(new HttpClientHandler { UseProxy = true }) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Medgeek/1.0");

        // 5. HTTPS
        try
        {
            sw.Restart();
            var text = await http.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt", ct);
            using (var https = await http.GetAsync("https://www.microsoft.com/", HttpCompletionOption.ResponseHeadersRead, ct)) { }
            Report("Accès aux sites (HTTPS)", text.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ? Severity.Ok : Severity.Warning,
                text.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ? $"OK ({sw.ElapsedMilliseconds} ms)." : "Réponse inattendue : portail captif (hôtel, gare) ou proxy.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report("Accès aux sites (HTTPS)", Severity.Critical, "Échec : " + (ex.InnerException?.Message ?? ex.Message));
        }

        // 6. IP publique
        try
        {
            var ip = (await http.GetStringAsync("https://api.ipify.org", ct)).Trim();
            Report("Adresse IP publique", Severity.Info, ip);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report("Adresse IP publique", Severity.Unknown, "Indisponible.");
            AppLog.Warn("IP publique", ex);
        }

        // 7. Débit descendant (10 s maximum)
        try
        {
            var mbps = await DownloadSpeedAsync(http, TimeSpan.FromSeconds(10), ct);
            Report("Débit descendant", ConnectionVerdict.ForDownload(mbps),
                $"{mbps:0.0} Mb/s" + (active.Type == "Wi-Fi" ? " (en Wi-Fi : comparer au câble si c'est lent)" : ""));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report("Débit descendant", Severity.Unknown, "Mesure impossible : " + ex.Message);
        }
        return steps;
    }

    private static async Task<double?> PingAsync(string host, CancellationToken ct)
    {
        using var ping = new Ping();
        var times = new List<long>();
        for (int i = 0; i < 4; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var r = await ping.SendPingAsync(host, 1500);
                if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
            }
            catch (PingException) { /* hôte injoignable */ }
        }
        return times.Count == 0 ? null : times.Average();
    }

    private static async Task<double> DownloadSpeedAsync(HttpClient http, TimeSpan max, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var resp = await http.GetAsync(SpeedUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
        var buffer = new byte[1 << 16];
        long total = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < max)
        {
            int n = await stream.ReadAsync(buffer, cts.Token);
            if (n == 0) break;
            total += n;
        }
        return ConnectionVerdict.Mbps(total, sw.Elapsed);
    }
}
