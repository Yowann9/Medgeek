using System.Text.Json;
using Medgeek.Cleanup;
using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;
using Medgeek.Core.Processes;
using Medgeek.Core.Uninstall;

namespace Medgeek.Uninstaller;

/// <summary>Un programme ou une application du Store, prêt à être désinstallé.</summary>
public sealed record UninstallTarget
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; init; }
    public InstallerKind Kind { get; init; }
    public string InstallLocation { get; init; } = "";
    /// <summary>Clé de désinstallation (programmes classiques).</summary>
    public string RegistryKey { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string QuietUninstallString { get; init; } = "";
    public string? MsiCode { get; init; }
    /// <summary>Nom complet du paquet (applications du Store).</summary>
    public string PackageFullName { get; init; } = "";
    public bool IsStore => Kind == InstallerKind.Store;
    /// <summary>Source d'origine, pour la désinstallation avec interface.</summary>
    public InstalledProgram? Program { get; init; }
}

/// <summary>Inventaire des programmes classiques et des applications du Store retirables.</summary>
public static class AppInventory
{
    public static List<UninstallTarget> ListPrograms()
    {
        var result = new List<UninstallTarget>();
        foreach (var p in ProgramInventory.List())
        {
            var code = MaintenanceRules.MsiProductCode(p.UninstallString) ?? (p.IsMsi ? MaintenanceRules.MsiProductCode(p.RegistryKey) : null);
            var kind = UninstallRules.Detect(p.UninstallString, p.QuietUninstallString, p.IsMsi && code is not null, IsNsis(p.UninstallString));
            // Medgeek ne se désinstalle pas lui-même (il est portable de toute façon)
            if (p.Name.StartsWith("Medgeek", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(new UninstallTarget
            {
                Name = p.Name, Publisher = p.Publisher, Version = p.Version, InstallDate = p.InstallDate,
                SizeBytes = p.SizeBytes > 0 ? p.SizeBytes : FolderSize(p.InstallLocation),
                Kind = kind, InstallLocation = p.InstallLocation.Trim().Trim('"'), RegistryKey = p.RegistryKey,
                UninstallString = p.UninstallString, QuietUninstallString = p.QuietUninstallString, MsiCode = code, Program = p,
            });
        }
        return result;
    }

    /// <summary>Taille du dossier d'installation quand le programme ne la déclare pas (plafonnée en temps).</summary>
    private static long FolderSize(string? folder)
    {
        folder = folder?.Trim().Trim('"');
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || MaintenanceRules.IsProtectedPath(folder)) return 0;
        long total = 0;
        var budget = 20_000; // fichiers au maximum, pour rester rapide
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                total += f.Length;
                if (--budget == 0) break;
            }
        }
        catch (Exception) { /* dossier inaccessible : taille inconnue */ }
        return total;
    }

    /// <summary>Le désinstalleur est-il un exécutable NSIS (signature dans le fichier) ?</summary>
    private static bool IsNsis(string uninstallString)
    {
        try
        {
            var (exe, _) = MaintenanceRules.SplitCommand(Environment.ExpandEnvironmentVariables(uninstallString));
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return false;
            var info = new FileInfo(exe);
            if (info.Length > 16 * 1024 * 1024) return false;
            return UninstallRules.ContainsNsisMarker(File.ReadAllBytes(exe));
        }
        catch (Exception) { return false; }
    }

    private const string StoreScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | ForEach-Object {
          $m = $null; try { $m = Get-AppxPackageManifest $_ } catch {}
          $dn = ''; $pn = ''
          if ($m) { $dn = [string]$m.Package.Properties.DisplayName; $pn = [string]$m.Package.Properties.PublisherDisplayName }
          [pscustomobject]@{ Name = $_.Name; Full = $_.PackageFullName; Version = $_.Version.ToString(); Display = $dn; Publisher = $pn; Location = $_.InstallLocation; Date = (Get-Item $_.InstallLocation).CreationTime.ToString('yyyy-MM-dd') }
        } | ConvertTo-Json -Compress
        """;

    public static async Task<List<UninstallTarget>> ListStoreAppsAsync(CancellationToken ct)
    {
        var r = await ProcessRunner.PowerShellAsync(StoreScript, ct, TimeSpan.FromMinutes(3));
        if (r.ExitCode != 0 && r.Output.Trim().Length == 0)
            throw new InvalidOperationException("Liste des applications du Store : " + ProcessRunner.CleanError(r.Error));
        return ParseStore(r.Output);
    }

    internal static List<UninstallTarget> ParseStore(string json)
    {
        var result = new List<UninstallTarget>();
        var text = json.Trim();
        if (text.Length == 0) return result;
        using var doc = JsonDocument.Parse(text);
        List<JsonElement> items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            var name = Str(e, "Name");
            var full = Str(e, "Full");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(full)) continue;
            var display = Str(e, "Display");
            if (string.IsNullOrWhiteSpace(display) || display.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase))
                display = PrettyPackageName(name);
            var publisher = Str(e, "Publisher");
            if (publisher?.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase) == true) publisher = "";
            result.Add(new UninstallTarget
            {
                Name = display, Publisher = publisher ?? "", Version = Str(e, "Version") ?? "",
                InstallDate = DateTime.TryParse(Str(e, "Date"), out var d) ? d : null,
                Kind = InstallerKind.Store, InstallLocation = Str(e, "Location") ?? "", PackageFullName = full,
            });
        }
        return result;
    }

    /// <summary>« Microsoft.WindowsCalculator » → « Windows Calculator ».</summary>
    public static string PrettyPackageName(string name)
    {
        var last = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
        if (last.Length < 3) last = name;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < last.Length; i++)
        {
            if (i > 0 && char.IsUpper(last[i]) && char.IsLower(last[i - 1])) sb.Append(' ');
            sb.Append(last[i]);
        }
        return sb.ToString();
    }

    private static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
