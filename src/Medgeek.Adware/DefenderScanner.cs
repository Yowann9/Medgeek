using System.Text.Json;
using Medgeek.Core;
using Medgeek.Core.Adware;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;

namespace Medgeek.Adware;

public sealed record DefenderStatus(bool Available, bool AntivirusEnabled, bool RealTime, DateTime? SignaturesDate, string Message);

/// <summary>
/// Microsoft Defender (intégré à Windows) : état, mise à jour des signatures, analyse rapide et
/// menaces actives. Defender gère lui-même sa quarantaine ; Medgeek affiche et journalise.
/// </summary>
public static class DefenderScanner
{
    /// <summary>MpCmdRun.exe le plus récent (plateforme mise à jour), sinon celui de Program Files.</summary>
    public static string? MpCmdRun()
    {
        var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
        if (Directory.Exists(platform))
        {
            var latest = Directory.GetDirectories(platform)
                .Select(d => Path.Combine(d, "MpCmdRun.exe")).Where(File.Exists)
                .OrderByDescending(f => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(f))?.Split('-')[0], out var v) ? v : new Version())
                .FirstOrDefault();
            if (latest is not null) return latest;
        }
        var classic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
        return File.Exists(classic) ? classic : null;
    }

    public static async Task<DefenderStatus> StatusAsync(CancellationToken ct)
    {
        try
        {
            var r = await ProcessRunner.PowerShellAsync(
                "Get-MpComputerStatus | Select-Object AntivirusEnabled,RealTimeProtectionEnabled,AntivirusSignatureLastUpdated | ConvertTo-Json -Compress",
                ct, TimeSpan.FromMinutes(1));
            if (r.ExitCode != 0 || r.Output.Trim().Length == 0)
                return new DefenderStatus(false, false, false, null, "Microsoft Defender ne répond pas (autre antivirus installé ?).");
            using var doc = JsonDocument.Parse(r.Output.Trim());
            var root = doc.RootElement;
            bool av = root.TryGetProperty("AntivirusEnabled", out var a) && a.ValueKind == JsonValueKind.True;
            bool rt = root.TryGetProperty("RealTimeProtectionEnabled", out var b) && b.ValueKind == JsonValueKind.True;
            DateTime? sig = null;
            if (root.TryGetProperty("AntivirusSignatureLastUpdated", out var s) && s.ValueKind == JsonValueKind.String)
                sig = ParseJsonDate(s.GetString());
            var msg = !av ? "Defender est désactivé (un autre antivirus le remplace peut-être)."
                : $"Defender actif{(rt ? "" : ", protection en temps réel DÉSACTIVÉE")}, signatures du {sig:dd/MM/yyyy}.";
            return new DefenderStatus(true, av, rt, sig, msg);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("État de Defender", ex);
            return new DefenderStatus(false, false, false, null, "État de Defender illisible : " + ex.Message);
        }
    }

    /// <summary>« /Date(1733748000000)/ » (PowerShell 5) ou date ISO.</summary>
    internal static DateTime? ParseJsonDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(s, @"/Date\((-?\d+)");
        if (m.Success && long.TryParse(m.Groups[1].Value, out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        return DateTime.TryParse(s, out var d) ? d : null;
    }

    /// <summary>Mise à jour des signatures puis analyse rapide (quelques minutes). Renvoie le code de MpCmdRun.</summary>
    public static async Task<(int ExitCode, string Message)> QuickScanAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var mp = MpCmdRun() ?? throw new InvalidOperationException("MpCmdRun.exe introuvable : Microsoft Defender n'est pas disponible.");
        progress?.Report("Mise à jour des signatures Defender…");
        var update = await ProcessRunner.RunAsync(mp, "-SignatureUpdate", ct, TimeSpan.FromMinutes(10));
        AppLog.Info($"Defender : mise à jour des signatures → code {update.ExitCode}");

        progress?.Report("Analyse rapide Defender en cours (quelques minutes)…");
        var scan = await ProcessRunner.RunAsync(mp, "-Scan -ScanType 1", ct, TimeSpan.FromMinutes(45));
        AppLog.Info($"Defender : analyse rapide → code {scan.ExitCode}");
        var message = scan.ExitCode switch
        {
            0 => "Analyse rapide Defender terminée : aucune menace.",
            2 => "Analyse rapide Defender terminée : menace(s) trouvée(s), voir la liste.",
            _ => $"Analyse Defender terminée avec le code {scan.ExitCode}.",
        };
        return (scan.ExitCode, message);
    }

    /// <summary>Menaces connues de Defender encore actives (non nettoyées).</summary>
    public static async Task<List<Detection>> ActiveThreatsAsync(CancellationToken ct)
    {
        var list = new List<Detection>();
        var r = await ProcessRunner.PowerShellAsync(
            "Get-MpThreat | Where-Object { $_.IsActive } | Select-Object ThreatName,SeverityID,@{n='Res';e={($_.Resources -join ' | ')}} | ConvertTo-Json -Compress",
            ct, TimeSpan.FromMinutes(1));
        var text = r.Output.Trim();
        if (r.ExitCode != 0 || text.Length == 0) return list;
        using var doc = JsonDocument.Parse(text);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        foreach (var e in items)
        {
            var name = e.TryGetProperty("ThreatName", out var n) ? n.GetString() ?? "Menace" : "Menace";
            var sev = e.TryGetProperty("SeverityID", out var s) && s.TryGetInt32(out var si) && si >= 4 ? Severity.Critical : Severity.Warning;
            var res = e.TryGetProperty("Res", out var rr) ? rr.GetString() ?? "" : "";
            list.Add(new Detection
            {
                Kind = DetectionKind.Defender, Name = name, Location = res.Length > 0 ? res : "(emplacement non communiqué)",
                Severity = sev, Source = "Microsoft Defender", Category = "Menace détectée par Defender",
                Detail = "Traitée par Defender : ouvrir « Sécurité Windows » → Protection contre les virus → Historique de protection.",
            });
        }
        return list;
    }
}
