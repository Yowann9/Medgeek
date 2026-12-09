using System.Runtime.InteropServices;
using System.Text;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;

namespace Medgeek.Adware;

/// <summary>Tâches planifiées : liste, export XML, suppression et recréation (Planificateur de tâches, COM).</summary>
internal static class TaskOps
{
    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Planificateur de tâches indisponible.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    /// <summary>(chemin, commande) des tâches hors \Microsoft\.</summary>
    public static List<(string Path, string Command)> ListNonMicrosoft()
    {
        var result = new List<(string, string)>();
        Walk(Connect().GetFolder("\\"), result);
        return result;
    }

    private static void Walk(dynamic folder, List<(string, string)> result)
    {
        string path = folder.Path;
        if (path.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;
        foreach (dynamic task in folder.GetTasks(1))
        {
            try
            {
                var commands = new List<string>();
                foreach (dynamic action in task.Definition.Actions)
                    if ((int)action.Type == 0) commands.Add($"{action.Path} {action.Arguments}".Trim());
                result.Add(((string)task.Path, string.Join(" ; ", commands)));
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { AppLog.Warn("Lecture d'une tâche planifiée", ex); }
        }
        foreach (dynamic sub in folder.GetFolders(0)) Walk(sub, result);
    }

    private static string FolderOf(string taskPath)
    {
        var cut = taskPath.LastIndexOf('\\');
        return cut <= 0 ? "\\" : taskPath[..cut];
    }

    private static string NameOf(string taskPath) => taskPath[(taskPath.LastIndexOf('\\') + 1)..];

    /// <summary>Exporte la définition XML de la tâche (UTF-16, comme schtasks l'attend) puis la supprime.</summary>
    public static void ExportAndDelete(string taskPath, string xmlFile)
    {
        dynamic service = Connect();
        dynamic folder = service.GetFolder(FolderOf(taskPath));
        string name = NameOf(taskPath);
        dynamic task = folder.GetTask(name);
        try { task.Stop(0); } catch (COMException) { /* pas en cours */ }
        string xml = task.Xml;
        Directory.CreateDirectory(Path.GetDirectoryName(xmlFile)!);
        File.WriteAllText(xmlFile, xml, Encoding.Unicode);
        if (new FileInfo(xmlFile).Length == 0) throw new IOException("Export de la tâche vide : suppression annulée.");
        folder.DeleteTask(name, 0);
    }

    /// <summary>Recrée la tâche à l'identique depuis son XML.</summary>
    public static void Restore(string taskPath, string xmlFile)
    {
        var schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        var r = ProcessRunner.Run(schtasks, $"/Create /TN \"{taskPath}\" /XML \"{xmlFile}\" /F", TimeSpan.FromSeconds(60));
        if (r.ExitCode != 0) throw new InvalidOperationException($"schtasks : {(r.Error + r.Output).Trim()}");
    }
}
