using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Medgeek.Core.Logging;
using Medgeek.Core.Utilities;

namespace Medgeek.Utilities;

/// <summary>Résultat de l'analyse d'espace disque.</summary>
public sealed record DiskReport(FolderNode Root, IReadOnlyList<FileEntry> LargestFiles, IReadOnlyList<(string Extension, long Size, int Count)> ByExtension, int Folders, int InaccessibleFolders);

/// <summary>Analyse d'espace disque, doublons et dossiers vides (lecture seule ; la suppression passe par la Corbeille).</summary>
public static class FileTools
{
    private static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    // ------------------------------------------------------------------ Espace disque

    public static DiskReport Analyze(string root, IProgress<string>? progress, CancellationToken ct)
    {
        var top = new PriorityQueue<FileEntry, long>();
        var byExt = new Dictionary<string, (long Size, int Count)>(StringComparer.OrdinalIgnoreCase);
        int folders = 0, denied = 0;
        var node = Walk(root);
        UtilityRules.SortBySize(node);
        Prune(node, 0);
        var largest = new List<FileEntry>();
        while (top.Count > 0) largest.Add(top.Dequeue());
        largest.Reverse();
        var exts = byExt.Select(kv => (kv.Key, kv.Value.Size, kv.Value.Count)).OrderByDescending(e => e.Size).Take(30).ToList();
        return new DiskReport(node, largest, exts, folders, denied);

        FolderNode Walk(string dir)
        {
            ct.ThrowIfCancellationRequested();
            var n = new FolderNode { Path = dir };
            folders++;
            if (folders % 500 == 0) progress?.Report($"{folders:N0} dossiers… {dir}");
            DirectoryInfo info;
            try
            {
                info = new DirectoryInfo(dir);
                foreach (var f in info.EnumerateFiles("*", Shallow))
                {
                    long len;
                    try { len = f.Length; } catch (IOException) { continue; }
                    n.Size += len;
                    n.Files++;
                    var e = UtilityRules.ExtensionLabel(f.Name);
                    var cur = byExt.GetValueOrDefault(e);
                    byExt[e] = (cur.Size + len, cur.Count + 1);
                    if (top.Count < 100) top.Enqueue(new FileEntry(f.FullName, len, f.LastWriteTime), len);
                    else if (len > top.Peek().Size) { top.Dequeue(); top.Enqueue(new FileEntry(f.FullName, len, f.LastWriteTime), len); }
                }
                foreach (var d in info.EnumerateDirectories("*", Shallow))
                {
                    var child = Walk(d.FullName);
                    n.Size += child.Size;
                    n.Files += child.Files;
                    n.Children.Add(child);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                n.Inaccessible = true;
                denied++;
            }
            return n;
        }
    }

    /// <summary>Allège l'arbre : sous 1 Mo, on ne garde pas le détail des sous-dossiers.</summary>
    private static void Prune(FolderNode n, int depth)
    {
        if (depth > 0 && n.Size < 1024 * 1024) { n.Children.Clear(); return; }
        foreach (var c in n.Children) Prune(c, depth + 1);
    }

    // ------------------------------------------------------------------ Doublons

    public static List<DuplicateGroup> FindDuplicates(IEnumerable<string> roots, long minSize, IProgress<string>? progress, CancellationToken ct)
    {
        var files = new List<FileEntry>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (var root in roots.Where(Directory.Exists))
        {
            progress?.Report($"Inventaire de {root}…");
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (f.Length >= minSize && UtilityRules.IsDuplicateCandidate(f.FullName))
                        files.Add(new FileEntry(f.FullName, f.Length, f.LastWriteTime));
                }
                catch (IOException) { /* fichier disparu */ }
                if (files.Count % 2000 == 0 && files.Count > 0) progress?.Report($"{files.Count:N0} fichiers…");
            }
        }
        // Même fichier vu par deux racines : une seule fois
        files = files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var result = new List<DuplicateGroup>();
        var bySize = UtilityRules.GroupBySize(files, minSize);
        int done = 0;
        foreach (var sameSize in bySize)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            progress?.Report($"Comparaison du contenu : groupe {done}/{bySize.Count}…");
            // Empreinte rapide (début + fin), puis complète pour confirmer
            foreach (var quick in UtilityRules.GroupByHash(sameSize, f => Hash(f.Path, partial: true, ct)))
                foreach (var full in UtilityRules.GroupByHash(quick, f => Hash(f.Path, partial: false, ct)))
                    result.Add(new DuplicateGroup(full[0].Size, Hash(full[0].Path, false, ct) ?? "", full));
        }
        return result.OrderByDescending(g => g.Wasted).ToList();
    }

    private static string? Hash(string path, bool partial, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            if (partial)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                sha.AppendData(buffer, 0, read);
                if (stream.Length > buffer.Length * 2)
                {
                    stream.Seek(-buffer.Length, SeekOrigin.End);
                    read = stream.Read(buffer, 0, buffer.Length);
                    sha.AppendData(buffer, 0, read);
                }
            }
            else
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, read);
                }
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ------------------------------------------------------------------ Dossiers vides

    public static List<string> FindEmptyFolders(IEnumerable<string> roots, IProgress<string>? progress, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            progress?.Report($"Recherche dans {root}…");
            IsEmpty(root, isRoot: true);
        }
        return result;

        // Vrai si le dossier ne contient aucun fichier, même dans ses sous-dossiers
        bool IsEmpty(string dir, bool isRoot)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new DirectoryInfo(dir);
                if (!isRoot && (info.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return false;
                var hasFiles = info.EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).Any();
                var subs = info.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).ToList();
                var emptySubs = new List<string>();
                var allEmpty = true;
                foreach (var s in subs)
                {
                    if (IsEmpty(s.FullName, false)) emptySubs.Add(s.FullName);
                    else allEmpty = false;
                }
                var empty = !hasFiles && allEmpty;
                if (empty && !isRoot && UtilityRules.IsEmptyFolderCandidate(dir)) return true;
                // Ce dossier n'est pas proposé lui-même : on remonte ses sous-dossiers vides
                foreach (var e in emptySubs.Where(UtilityRules.IsEmptyFolderCandidate)) result.Add(e);
                return false;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return false; // inaccessible : considéré comme non vide
            }
        }
    }

    // ------------------------------------------------------------------ Corbeille

    /// <summary>Envoie des fichiers ou dossiers à la Corbeille (récupérables). Renvoie les erreurs.</summary>
    public static List<string> Recycle(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        foreach (var path in paths)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            var r = SHFileOperation(ref op);
            if (r != 0 || op.fAnyOperationsAborted) errors.Add($"{path} (code {r})");
            else AppLog.Info($"Corbeille : {path}");
        }
        return errors;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
