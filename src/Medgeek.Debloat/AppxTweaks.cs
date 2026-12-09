using Medgeek.Core.Processes;
using System.Text.Json;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;

namespace Medgeek.Debloat;

/// <summary>Application du Store installée pour l'utilisateur courant.</summary>
public sealed record AppxPackageInfo(string Name, string FullName, string? InstallLocation, bool NonRemovable, bool IsFramework);

/// <summary>Retrait et réinscription des applications du Store (module Appx de PowerShell).</summary>
internal static class AppxTweaks
{
    public static async Task<List<AppxPackageInfo>> ListAsync(CancellationToken ct)
    {
        var r = await ProcessRunner.PowerShellAsync(
            "Get-AppxPackage | Select-Object Name,PackageFullName,InstallLocation,NonRemovable,IsFramework | ConvertTo-Json -Compress",
            ct, TimeSpan.FromMinutes(2));
        if (r.ExitCode != 0) throw new InvalidOperationException("Liste des applications : " + ProcessRunner.CleanError(r.Error));
        return Parse(r.Output);
    }

    /// <summary>Lit la sortie JSON de PowerShell (un objet seul ou un tableau).</summary>
    internal static List<AppxPackageInfo> Parse(string json)
    {
        var result = new List<AppxPackageInfo>();
        var text = json.Trim();
        if (text.Length == 0) return result;
        using var doc = JsonDocument.Parse(text);
        IEnumerable<JsonElement> items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            var name = Str(e, "Name");
            var full = Str(e, "PackageFullName");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(full)) continue;
            result.Add(new AppxPackageInfo(name, full, Str(e, "InstallLocation"), Bool(e, "NonRemovable"), Bool(e, "IsFramework")));
        }
        return result;
    }

    private static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Paquets installés correspondant à l'action (hors bibliothèques et applis système non retirables).</summary>
    public static List<AppxPackageInfo> Matches(AppxRemoveAction a, IEnumerable<AppxPackageInfo> installed) =>
        installed.Where(p => !p.IsFramework && !p.NonRemovable && DebloatRules.MatchesPattern(p.Name, a.PackagePattern)).ToList();

    public static async Task<AppxUndo> RemoveAsync(AppxRemoveAction a, AppxPackageInfo package, string tweakId, CancellationToken ct)
    {
        var r = await ProcessRunner.PowerShellAsync($"Remove-AppxPackage -Package {Quote(package.FullName)}", ct);
        if (r.ExitCode != 0) throw new InvalidOperationException($"{a.DisplayName} : {ProcessRunner.CleanError(r.Error)}");
        return new AppxUndo
        {
            TweakId = tweakId, PackageName = package.Name, PackageFullName = package.FullName,
            InstallLocation = package.InstallLocation, DisplayName = a.DisplayName, StoreId = a.StoreId,
        };
    }

    /// <summary>
    /// Réinscrit l'application depuis ses fichiers restés dans Windows (WindowsApps) : rapide,
    /// hors ligne, version identique. Renvoie faux si les fichiers ne sont plus là.
    /// </summary>
    public static async Task<bool> ReRegisterAsync(AppxUndo u, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(u.InstallLocation)) return false;
        var manifest = Path.Combine(u.InstallLocation, "AppxManifest.xml");
        if (!File.Exists(manifest)) return false;
        var r = await ProcessRunner.PowerShellAsync($"Add-AppxPackage -DisableDevelopmentMode -Register {Quote(manifest)}", ct);
        if (r.ExitCode == 0) return true;
        AppLog.Warn($"Réinscription de {u.PackageName} impossible : {ProcessRunner.CleanError(r.Error)}");
        return false;
    }

    /// <summary>Le paquet est-il de nouveau installé pour l'utilisateur ?</summary>
    public static async Task<bool> IsInstalledAsync(string packageName, CancellationToken ct)
    {
        var list = await ListAsync(ct);
        return list.Any(p => p.Name.Equals(packageName, StringComparison.OrdinalIgnoreCase));
    }

    private static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
}
