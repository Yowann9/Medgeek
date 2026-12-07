using Medgeek.Core.Logging;
using Medgeek.Core.Maintenance;

namespace Medgeek.Cleanup;

/// <summary>Résultat d'une analyse ou d'un nettoyage.</summary>
public sealed record SweepResult(long Bytes, int Files, int Skipped);

/// <summary>
/// Parcours et suppression de fichiers en toute sécurité :
/// ne suit jamais les jonctions / liens symboliques (qui pourraient mener ailleurs sur le disque),
/// ignore les fichiers verrouillés, refuse les chemins protégés.
/// </summary>
public static class FileSweeper
{
    /// <summary>Fichiers d'un dossier (récursif), éventuellement plus vieux qu'une durée.</summary>
    public static IEnumerable<FileInfo> Enumerate(string root, string pattern = "*", TimeSpan? olderThan = null, bool recursive = true)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || MaintenanceRules.IsProtectedPath(root))
            yield break;

        var limit = olderThan is { } age ? DateTime.Now - age : DateTime.MaxValue;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            FileInfo[] files = [];
            DirectoryInfo[] subs = [];
            try
            {
                files = dir.GetFiles(pattern);
                if (recursive) subs = dir.GetDirectories();
            }
            catch { /* accès refusé : on ignore ce dossier */ }

            foreach (var f in files)
            {
                if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (f.LastWriteTime > limit) continue;
                yield return f;
            }
            foreach (var s in subs)
            {
                // Jonction ou lien : on ne le suit jamais
                if (s.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                stack.Push(s);
            }
        }
    }

    public static SweepResult Measure(IEnumerable<FileInfo> files)
    {
        long bytes = 0;
        int count = 0;
        foreach (var f in files)
        {
            try { bytes += f.Length; count++; } catch { /* fichier disparu entre-temps */ }
        }
        return new SweepResult(bytes, count, 0);
    }

    /// <summary>Supprime les fichiers ; ceux qui sont verrouillés sont simplement ignorés.</summary>
    public static SweepResult Delete(IEnumerable<FileInfo> files, CancellationToken ct)
    {
        long bytes = 0;
        int deleted = 0, skipped = 0;
        foreach (var f in files.ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var size = f.Length;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                bytes += size;
                deleted++;
            }
            catch
            {
                skipped++;
            }
        }
        return new SweepResult(bytes, deleted, skipped);
    }

    /// <summary>Supprime les sous-dossiers devenus vides (sans toucher la racine).</summary>
    public static void RemoveEmptyFolders(string root)
    {
        if (!Directory.Exists(root) || MaintenanceRules.IsProtectedPath(root)) return;
        try
        {
            foreach (var dir in new DirectoryInfo(root).GetDirectories())
            {
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                RemoveEmptyFolders(dir.FullName);
                try
                {
                    if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete();
                }
                catch { /* utilisé ou protégé */ }
            }
        }
        catch (Exception ex) { AppLog.Warn($"Nettoyage des dossiers vides : {root}", ex); }
    }

    /// <summary>Dossiers des profils utilisateurs réels (C:\Users\xxx).</summary>
    public static IEnumerable<string> UserProfiles()
    {
        var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Users");
        string[] skip = ["Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount"];
        if (!Directory.Exists(users)) yield break;
        foreach (var d in new DirectoryInfo(users).GetDirectories())
        {
            if (skip.Contains(d.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (Directory.Exists(Path.Combine(d.FullName, "AppData"))) yield return d.FullName;
        }
    }
}
