using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Logging;

namespace Medgeek.Diagnostic;

/// <summary>
/// Vérification de l'intégrité de Windows : DISM /RestoreHealth puis SFC /scannow, avec suivi
/// de progression. Ces outils RÉPARENT ce qu'ils trouvent : l'appelant doit avoir demandé
/// confirmation et créé un point de restauration avant.
/// </summary>
public sealed partial class IntegrityChecker
{
    [GeneratedRegex(@"(\d{1,3})(?:[.,]\d)?\s*%")]
    private static partial Regex Percent();

    /// <param name="progress">Avancement global 0-100 et étape en cours.</param>
    public async Task<DiagnosticSection> RunAsync(IProgress<DiagnosticProgress>? progress, CancellationToken ct)
    {
        var sec = new DiagnosticSection("integrity", "Intégrité de Windows", "\uE9D5");

        // 1. DISM répare d'abord le magasin de composants (source des réparations de SFC)
        progress?.Report(new DiagnosticProgress(0, "DISM : réparation de l'image Windows"));
        var dism = await RunToolAsync("dism.exe", "/Online /Cleanup-Image /RestoreHealth",
            OemEncoding(), p => progress?.Report(new DiagnosticProgress(p / 2, $"DISM : {p} %")), ct);
        if (dism.ExitCode == 0)
            sec.Ok("dism", "Image Windows saine (DISM)", LastLines(dism.Output));
        else
            sec.Add(Severity.Critical, "dism", $"DISM n'a pas pu réparer l'image Windows (code {dism.ExitCode})",
                LastLines(dism.Output), "Vérifier la connexion internet (DISM télécharge les fichiers sains) ou réparer avec une image ISO.");

        // 2. SFC vérifie et répare les fichiers système (sortie en UTF-16)
        progress?.Report(new DiagnosticProgress(50, "SFC : vérification des fichiers système"));
        var sfc = await RunToolAsync("sfc.exe", "/scannow", Encoding.Unicode,
            p => progress?.Report(new DiagnosticProgress(50 + p / 2, $"SFC : {p} %")), ct);
        var verdict = DiagnosticRules.ClassifySfc(sfc.Output);
        switch (verdict)
        {
            case SfcResult.Clean:
                sec.Ok("sfc", "Fichiers système intacts (SFC)");
                break;
            case SfcResult.Repaired:
                sec.Add(Severity.Warning, "sfc", "Fichiers système endommagés, réparés par SFC", LastLines(sfc.Output),
                    "Redémarrer le PC pour terminer la réparation.");
                break;
            case SfcResult.NotRepaired:
                sec.Add(Severity.Critical, "sfc", "Fichiers système endommagés que SFC n'a pas pu réparer", LastLines(sfc.Output),
                    "Relancer après un redémarrage ; sinon réparation de Windows (mise à niveau sur place).");
                break;
            default:
                sec.Add(Severity.Info, "sfc", $"Résultat de SFC indéterminé (code {sfc.ExitCode})", LastLines(sfc.Output));
                break;
        }

        progress?.Report(new DiagnosticProgress(100, "Intégrité vérifiée"));
        return sec;
    }

    private sealed record ToolResult(int ExitCode, string Output);

    private static async Task<ToolResult> RunToolAsync(string exe, string args, Encoding encoding, Action<int> onPercent, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} n'a pas démarré");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { /* déjà terminé */ } });

        var sb = new StringBuilder();
        var buffer = new char[512];
        int lastPercent = -1;
        int read;
        while ((read = await p.StandardOutput.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            sb.Append(buffer, 0, read);
            // La progression est réécrite sur la même ligne (\r) : on lit le dernier pourcentage affiché
            var tail = sb.Length > 200 ? sb.ToString(sb.Length - 200, 200) : sb.ToString();
            var matches = Percent().Matches(tail);
            if (matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out var pct) && pct != lastPercent && pct <= 100)
            {
                lastPercent = pct;
                onPercent(pct);
            }
        }
        await p.WaitForExitAsync(ct);
        AppLog.Info($"{exe} {args} → code {p.ExitCode}");
        return new ToolResult(p.ExitCode, sb.ToString().Replace("\0", ""));
    }

    private static Encoding OemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { return Encoding.UTF8; }
    }

    private static string LastLines(string output) =>
        string.Join(" ", output.Split('\r', '\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains('%')).TakeLast(3));
}

/// <summary>Création d'un point de restauration système (obligatoire avant toute réparation).</summary>
public static class RestorePoint
{
    /// <returns>Null si réussi, sinon le message d'erreur à afficher.</returns>
    public static string? Create(string description)
    {
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            using var inParams = cls.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = description;
            inParams["RestorePointType"] = 0;  // APPLICATION_INSTALL
            inParams["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
            using var result = cls.InvokeMethod("CreateRestorePoint", inParams, null);
            var code = Convert.ToUInt32(result["ReturnValue"]);
            AppLog.Info($"Point de restauration « {description} » : code {code}");
            return code == 0 ? null : code switch
            {
                1058 => "La protection du système est désactivée sur ce PC.",
                _ => $"Windows a refusé la création (code {code}). La protection du système est peut-être désactivée.",
            };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Point de restauration impossible", ex);
            return ex.Message;
        }
    }
}
