using System.Diagnostics;
using System.Text;
using Medgeek.Core.Logging;
using Medgeek.Core.Software;

namespace Medgeek.Installer;

/// <summary>Résultat d'une installation.</summary>
public sealed record InstallResult(string Id, int ExitCode, string Message, bool Success, string Output);

/// <summary>
/// Pilote winget (gestionnaire de paquets officiel de Microsoft) en ligne de commande :
/// installations silencieuses, liste des logiciels installés, mises à jour.
/// </summary>
public sealed class WingetClient
{
    private string? _path;

    /// <summary>Chemin de winget.exe, ou null s'il est absent.</summary>
    public string? Path => _path ??= Locate();

    public bool IsAvailable => Path is not null;

    /// <summary>
    /// Cherche winget : alias de l'utilisateur, puis dossier du paquet App Installer
    /// (utile quand Medgeek tourne avec un autre compte administrateur).
    /// </summary>
    private static string? Locate()
    {
        var alias = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WindowsApps\winget.exe");
        if (File.Exists(alias) && Works(alias)) return alias;

        try
        {
            var r = Run("powershell.exe",
                "-NoProfile -NonInteractive -Command \"(Get-AppxPackage -AllUsers Microsoft.DesktopAppInstaller | Sort-Object Version -Descending | Select-Object -First 1).InstallLocation\"",
                TimeSpan.FromSeconds(30));
            var dir = r.Output.Trim();
            var exe = dir.Length > 0 ? System.IO.Path.Combine(dir, "winget.exe") : "";
            if (exe.Length > 0 && File.Exists(exe) && Works(exe)) return exe;
        }
        catch (Exception ex) { AppLog.Warn("Recherche de winget", ex); }
        return null;
    }

    private static bool Works(string exe)
    {
        try { return Run(exe, "--version", TimeSpan.FromSeconds(20)).ExitCode == 0; }
        catch { return false; }
    }

    public string Version()
    {
        if (Path is null) return "";
        try { return Run(Path, "--version", TimeSpan.FromSeconds(20)).Output.Trim(); }
        catch { return ""; }
    }

    /// <summary>Identifiants winget des logiciels installés (via « winget export »).</summary>
    public async Task<HashSet<string>> InstalledIdsAsync(CancellationToken ct)
    {
        if (Path is null) return new(StringComparer.OrdinalIgnoreCase);
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"medgeek-winget-{Guid.NewGuid():N}.json");
        try
        {
            await RunStreamingAsync(Path,
                $"export -o \"{tmp}\" --source winget --accept-source-agreements --disable-interactivity", null, ct);
            return File.Exists(tmp) ? WingetOutput.ParseExportedIds(await File.ReadAllTextAsync(tmp, ct)) : new(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* sans importance */ }
        }
    }

    /// <summary>Installe un logiciel en silence. La progression (0-100) est remontée si winget l'affiche.</summary>
    public async Task<InstallResult> InstallAsync(string id, IProgress<int>? progress, CancellationToken ct)
    {
        if (Path is null) return new InstallResult(id, -1, "winget n'est pas disponible", false, "");
        var args = $"install --id \"{id}\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
        var (code, output) = await RunStreamingAsync(Path, args, progress, ct);
        var result = new InstallResult(id, code, WingetOutput.Describe(code), WingetOutput.IsSuccess(code), Tail(output));
        AppLog.Info($"winget install {id} → {result.Message} (0x{unchecked((uint)code):X8})");
        return result;
    }

    /// <summary>Installe une application du Microsoft Store (source « msstore »), ex. pour annuler un debloat.</summary>
    public async Task<InstallResult> InstallFromStoreAsync(string storeId, CancellationToken ct)
    {
        if (Path is null) return new InstallResult(storeId, -1, "winget n'est pas disponible", false, "");
        var args = $"install --id \"{storeId}\" --exact --source msstore --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
        var (code, output) = await RunStreamingAsync(Path, args, null, ct);
        var result = new InstallResult(storeId, code, WingetOutput.Describe(code), WingetOutput.IsSuccess(code), Tail(output));
        AppLog.Info($"winget install (Store) {storeId} → {result.Message} (0x{unchecked((uint)code):X8})");
        return result;
    }

    /// <summary>Met à jour tout ce qui peut l'être. Chaque ligne de sortie est remontée.</summary>
    public async Task<int> UpgradeAllAsync(IProgress<string>? lines, CancellationToken ct)
    {
        if (Path is null) return -1;
        var args = "upgrade --all --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
        var (code, _) = await RunStreamingAsync(Path, args, null, ct, lines);
        AppLog.Info($"winget upgrade --all → code 0x{unchecked((uint)code):X8}");
        return code;
    }

    private static string Tail(string output)
    {
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains('█') && !l.Contains('▒')).ToList();
        return string.Join(Environment.NewLine, lines.TakeLast(6));
    }

    private static async Task<(int Code, string Output)> RunStreamingAsync(string exe, string args, IProgress<int>? percent,
        CancellationToken ct, IProgress<string>? lines = null)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("winget n'a pas démarré");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { /* déjà terminé */ } });
        _ = p.StandardError.ReadToEndAsync(ct);

        var sb = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[256];
        int read;
        while ((read = await p.StandardOutput.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            sb.Append(buffer, 0, read);
            for (int i = 0; i < read; i++)
            {
                var c = buffer[i];
                if (c == '\n')
                {
                    var text = line.ToString().Trim();
                    if (text.Length > 0 && !text.Contains('█') && !text.Contains('▒')) lines?.Report(text);
                    line.Clear();
                }
                else if (c == '\r')
                {
                    line.Clear(); // barre de progression réécrite sur la même ligne
                }
                else line.Append(c);
            }
            if (percent is not null)
            {
                var tail = sb.Length > 200 ? sb.ToString(sb.Length - 200, 200) : sb.ToString();
                if (WingetOutput.LastPercent(tail) is int pct) percent.Report(pct);
            }
        }
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, sb.ToString());
    }

    private static (int ExitCode, string Output) Run(string exe, string args, TimeSpan timeout)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        })!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(true); } catch { /* déjà terminé */ }
            return (-1, "");
        }
        return (p.ExitCode, output.Result);
    }

    /// <summary>
    /// Installe winget (App Installer) depuis la dernière version officielle publiée par Microsoft
    /// sur GitHub, avec ses dépendances. Nécessite internet.
    /// </summary>
    public async Task<(bool Ok, string Log)> InstallWingetAsync(CancellationToken ct)
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            $dir = Join-Path $env:TEMP ('medgeek-winget-' + [guid]::NewGuid())
            New-Item -ItemType Directory -Path $dir | Out-Null
            $rel = Invoke-RestMethod 'https://api.github.com/repos/microsoft/winget-cli/releases/latest' -Headers @{ 'User-Agent' = 'Medgeek' }
            $bundle = $rel.assets | Where-Object name -like '*.msixbundle' | Select-Object -First 1
            $deps = $rel.assets | Where-Object name -eq 'DesktopAppInstaller_Dependencies.zip' | Select-Object -First 1
            Write-Output ('Version ' + $rel.tag_name)
            Invoke-WebRequest $bundle.browser_download_url -OutFile (Join-Path $dir $bundle.name) -Headers @{ 'User-Agent' = 'Medgeek' }
            $depPaths = @()
            if ($deps) {
              Invoke-WebRequest $deps.browser_download_url -OutFile (Join-Path $dir 'deps.zip') -Headers @{ 'User-Agent' = 'Medgeek' }
              Expand-Archive (Join-Path $dir 'deps.zip') -DestinationPath (Join-Path $dir 'deps') -Force
              $depPaths = Get-ChildItem (Join-Path $dir 'deps') -Recurse -Include *.appx,*.msix | Where-Object FullName -match 'x64' | ForEach-Object FullName
            }
            Add-AppxPackage -Path (Join-Path $dir $bundle.name) -DependencyPath $depPaths -ForceApplicationShutdown
            Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
            Write-Output 'OK'
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var (code, output) = await RunStreamingAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", null, ct);
        _path = null; // nouvelle recherche
        var ok = code == 0 && IsAvailable;
        AppLog.Info($"Installation de winget : {(ok ? "réussie" : "échec")} — {Tail(output)}");
        return (ok, Tail(output));
    }
}
