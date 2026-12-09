using System.Diagnostics;
using Medgeek.Cleanup;
using Medgeek.Core;
using Medgeek.Core.Adware;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Microsoft.Win32;

namespace Medgeek.Adware;

public sealed record QuarantineResult(QuarantineSession Session, int Done, IReadOnlyList<string> Errors);

/// <summary>
/// Traitement des détections : désinstallation officielle pour les programmes, puis mise en
/// quarantaine RÉVERSIBLE de tout le reste (fichiers déplacés, registre exporté, tâches exportées,
/// services désactivés, raccourcis sauvegardés). Chaque élément est noté avant le suivant.
/// </summary>
public sealed class QuarantineService
{
    private readonly QuarantineStore _store;

    public QuarantineService(string root) => _store = new QuarantineStore(root);

    public string Root => _store.Root;

    public List<QuarantineSession> Sessions() => _store.LoadAll();

    public async Task<QuarantineResult> ApplyAsync(IReadOnlyList<Detection> detections, IProgress<string>? progress, CancellationToken ct)
    {
        var now = DateTime.Now;
        var session = new QuarantineSession
        {
            Id = DebloatRules.SessionId(now), Date = now,
            Machine = Environment.MachineName, User = Environment.UserName,
        };
        var folder = _store.FolderOf(session);
        Directory.CreateDirectory(folder);
        var errors = new List<string>();
        int done = 0, n = 0;

        // Ordre : programmes (leur désinstalleur nettoie souvent le reste), puis services/tâches
        // (qui relanceraient les fichiers), démarrage, registre, raccourcis, et enfin fichiers.
        var ordered = detections.Where(d => d.CanAct).OrderBy(d => d.Kind switch
        {
            DetectionKind.Programme => 0,
            DetectionKind.Service => 1,
            DetectionKind.Tache => 2,
            DetectionKind.Demarrage => 3,
            DetectionKind.ValeurRegistre or DetectionKind.CleRegistre or DetectionKind.Proxy => 4,
            DetectionKind.Raccourci => 5,
            _ => 6,
        }).ToList();

        foreach (var d in ordered)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"{d.Name} — {d.Location}");
            n++;
            try
            {
                var item = await ActAsync(d, folder, n, ct);
                if (item is null) continue; // déjà disparu (retiré par un désinstalleur précédent)
                session.Items.Add(item);
                done++;
                _store.Save(session);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors.Add($"{d.Name} ({d.Location}) : {Friendly(ex)}");
                AppLog.Warn($"Quarantaine — {d.Kind} {d.Location}", ex);
            }
        }

        _store.Save(session);
        AppLog.Info($"Anti-adware : {done} élément(s) traité(s), {errors.Count} erreur(s), séance {session.Id}.");
        return new QuarantineResult(session, done, errors);
    }

    private static string Friendly(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "accès refusé (fichier protégé ou en cours d'utilisation)",
        IOException io when io.HResult == unchecked((int)0x80070020) => "fichier en cours d'utilisation",
        _ => ex.Message,
    };

    private static async Task<QuarantineItem?> ActAsync(Detection d, string folder, int n, CancellationToken ct)
    {
        switch (d.Kind)
        {
            case DetectionKind.Programme:
            {
                var program = ProgramInventory.List().FirstOrDefault(p => p.RegistryKey.Equals(d.Extra, StringComparison.OrdinalIgnoreCase));
                if (program is null) return null;
                var code = await ProgramInventory.UninstallAsync(program, ct);
                return new ProgramRemoval { DetectionName = d.Name, Program = program.Name, ExitCode = code };
            }

            case DetectionKind.Dossier:
            case DetectionKind.Fichier:
                return await Task.Run(() => QuarantinePath(d, d.Location, folder, n), ct);

            case DetectionKind.Demarrage when d.ValueName is null: // raccourci du dossier Démarrage
                return await Task.Run(() => QuarantinePath(d, d.Location, folder, n), ct);

            case DetectionKind.Demarrage:
            case DetectionKind.ValeurRegistre:
            case DetectionKind.Proxy:
                return await Task.Run(() => QuarantineRegistry(d, d.Location, d.ValueName, folder, n), ct);

            case DetectionKind.CleRegistre:
                return await Task.Run(() => QuarantineRegistry(d, d.Location, null, folder, n), ct);

            case DetectionKind.Tache:
            {
                var xml = Path.Combine(folder, $"{n:000}-tache.xml");
                await Task.Run(() => TaskOps.ExportAndDelete(d.Location, xml), ct);
                return new TaskQuarantine { DetectionName = d.Name, TaskPath = d.Location, XmlFile = xml };
            }

            case DetectionKind.Service:
                return await Task.Run(() => DisableService(d), ct);

            case DetectionKind.Raccourci:
            {
                var backup = Path.Combine(folder, $"{n:000}-{Path.GetFileName(d.Location)}");
                File.Copy(d.Location, backup, overwrite: true);
                ShortcutOps.RemoveUrl(d.Location, d.Extra ?? "");
                return new ShortcutQuarantine { DetectionName = d.Name, ShortcutPath = d.Location, BackupFile = backup };
            }

            default:
                return null;
        }
    }

    // ------------------------------------------------------------------ Fichiers

    private static QuarantineItem? QuarantinePath(Detection d, string path, string folder, int n)
    {
        var isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path)) return null;
        if (MaintenanceGuard.IsProtected(path)) throw new InvalidOperationException("emplacement système protégé : non déplacé.");

        StopProcessesUnder(path, isDir);
        var stored = Path.Combine(folder, "fichiers", $"{n:000}", Path.GetFileName(path.TrimEnd('\\')));
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        MoveAny(path, stored, isDir);
        AppLog.Info($"Quarantaine : {path} → {stored}");
        return new FileQuarantine { DetectionName = d.Name, OriginalPath = path, StoredPath = stored, IsDirectory = isDir };
    }

    /// <summary>Ferme les programmes qui tournent depuis cet emplacement (sinon leurs fichiers sont verrouillés).</summary>
    private static void StopProcessesUnder(string path, bool isDir)
    {
        var prefix = isDir ? path.TrimEnd('\\') + "\\" : path;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var exe = p.MainModule?.FileName;
                if (exe is null) continue;
                var match = isDir ? exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) : exe.Equals(path, StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
                AppLog.Info($"Quarantaine : arrêt de {exe} (PID {p.Id})");
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            catch (Exception) { /* processus système ou déjà terminé */ }
            finally { p.Dispose(); }
        }
    }

    /// <summary>Déplacement, y compris d'un disque à l'autre (copie puis suppression).</summary>
    private static void MoveAny(string source, string destination, bool isDir)
    {
        var sameVolume = string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);
        if (isDir)
        {
            if (sameVolume) { Directory.Move(source, destination); return; }
            CopyDirectory(source, destination);
            Directory.Delete(source, recursive: true);
        }
        else File.Move(source, destination, overwrite: false);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var f in Directory.GetFiles(source)) File.Copy(f, Path.Combine(destination, Path.GetFileName(f)));
        foreach (var dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    // ------------------------------------------------------------------ Registre

    private static QuarantineItem? QuarantineRegistry(Detection d, string keyPath, string? valueName, string folder, int n)
    {
        var (hive, sub) = RegistryPaths.Split(keyPath);
        if (hive is null) throw new InvalidOperationException($"clé invalide : {keyPath}");
        using (var probe = hive.OpenSubKey(sub))
        {
            if (probe is null) return null;
            if (valueName is not null && probe.GetValue(valueName) is null) return null;
        }

        var reg = Path.Combine(folder, $"{n:000}-registre.reg");
        var regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
        var export = ProcessRunner.Run(regExe, $"export \"{RegistryPaths.Full(keyPath)}\" \"{reg}\" /y", TimeSpan.FromSeconds(60));
        if (export.ExitCode != 0 || !File.Exists(reg))
            throw new InvalidOperationException("sauvegarde du registre impossible : rien n'a été supprimé.");

        if (valueName is null) hive.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        else
        {
            using var k = hive.OpenSubKey(sub, writable: true);
            k?.DeleteValue(valueName, throwOnMissingValue: false);
        }
        return new RegistryQuarantine { DetectionName = d.Name, KeyPath = RegistryPaths.Full(keyPath), ValueName = valueName, RegFile = reg };
    }

    // ------------------------------------------------------------------ Services

    private static QuarantineItem? DisableService(Detection d)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{d.Location}");
        if (key?.GetValue("Start") is not int start) return null;
        var delayed = key.GetValue("DelayedAutostart") is int dl && dl == 1;
        if (DebloatRules.IsProtectedService(d.Location)) throw new InvalidOperationException("service Windows protégé.");

        var sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
        ProcessRunner.Run(sc, $"stop \"{d.Location}\"", TimeSpan.FromSeconds(30));
        var r = ProcessRunner.Run(sc, $"config \"{d.Location}\" start= disabled", TimeSpan.FromSeconds(30));
        if (r.ExitCode != 0) throw new InvalidOperationException($"sc config : {r.Output.Trim()}");
        return new ServiceQuarantine { DetectionName = d.Name, Service = d.Location, OriginalStart = start, OriginalDelayed = delayed };
    }

    // =====================================================================================
    // Restauration
    // =====================================================================================

    public async Task<(int Restored, List<string> Errors)> RestoreAsync(QuarantineSession session, IProgress<string>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        int restored = 0;
        for (int i = session.Items.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var item = session.Items[i];
            if (item.Restored || !item.Restorable) continue;
            progress?.Report(item.Describe());
            try
            {
                await Task.Run(() => Restore(item), ct);
                item.Restored = true;
                restored++;
                _store.Save(session);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{item.Describe()} : {Friendly(ex)}");
                AppLog.Warn($"Restauration de quarantaine — {item.Describe()}", ex);
            }
        }
        AppLog.Info($"Quarantaine {session.Id} : {restored} élément(s) restauré(s), {errors.Count} erreur(s).");
        return (restored, errors);
    }

    private static void Restore(QuarantineItem item)
    {
        switch (item)
        {
            case FileQuarantine f:
                if (f.IsDirectory ? Directory.Exists(f.OriginalPath) : File.Exists(f.OriginalPath))
                    throw new IOException("un élément du même nom existe déjà à l'emplacement d'origine.");
                Directory.CreateDirectory(Path.GetDirectoryName(f.OriginalPath)!);
                MoveAny(f.StoredPath, f.OriginalPath, f.IsDirectory);
                break;
            case RegistryQuarantine r:
            {
                var regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
                var res = ProcessRunner.Run(regExe, $"import \"{r.RegFile}\"", TimeSpan.FromSeconds(60));
                if (res.ExitCode != 0) throw new InvalidOperationException($"reg import : {(res.Error + res.Output).Trim()}");
                break;
            }
            case TaskQuarantine t:
                TaskOps.Restore(t.TaskPath, t.XmlFile);
                break;
            case ServiceQuarantine s:
            {
                var mode = s.OriginalStart switch { 2 => s.OriginalDelayed ? "delayed-auto" : "auto", 3 => "demand", 4 => "disabled", _ => null };
                if (mode is null) break;
                var sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
                var r = ProcessRunner.Run(sc, $"config \"{s.Service}\" start= {mode}", TimeSpan.FromSeconds(30));
                if (r.ExitCode != 0) throw new InvalidOperationException($"sc config : {r.Output.Trim()}");
                if (s.OriginalStart == 2) ProcessRunner.Run(sc, $"start \"{s.Service}\"", TimeSpan.FromSeconds(30));
                break;
            }
            case ShortcutQuarantine sh:
                File.Copy(sh.BackupFile, sh.ShortcutPath, overwrite: true);
                break;
        }
    }
}

/// <summary>
/// Garde-fou : jamais de déplacement d'un dossier système ou « racine » (Windows, Program Files,
/// AppData, profil…), ni d'un chemin trop court, même si une règle mal écrite le demande.
/// </summary>
internal static class MaintenanceGuard
{
    public static bool IsProtected(string path)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\');
        if (Medgeek.Core.Maintenance.MaintenanceRules.IsProtectedPath(p)) return true;
        if (p.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 3) return true;
        Environment.SpecialFolder[] roots =
        [
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Startup,
            Environment.SpecialFolder.CommonStartup, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
        ];
        var specials = roots.Select(Environment.GetFolderPath).Where(r => r.Length > 0).Append(Path.GetTempPath())
                            .Select(r => r.TrimEnd('\\'));
        // Le chemin est un dossier spécial, ou l'un de ses parents
        if (specials.Any(r => r.Equals(p, StringComparison.OrdinalIgnoreCase) || r.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)))
            return true;
        // Rien sous Windows
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        return p.StartsWith(win, StringComparison.OrdinalIgnoreCase);
    }
}
