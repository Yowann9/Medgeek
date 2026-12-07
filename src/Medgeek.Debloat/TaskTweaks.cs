using System.Runtime.InteropServices;
using Medgeek.Core.Debloat;

namespace Medgeek.Debloat;

/// <summary>Activation / désactivation des tâches planifiées via le Planificateur de tâches (COM).</summary>
internal static class TaskTweaks
{
    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
                   ?? throw new InvalidOperationException("Planificateur de tâches indisponible.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    /// <summary>La tâche, ou null si elle n'existe pas sur ce PC (supprimée par une version de Windows…).</summary>
    private static dynamic? Find(string taskPath)
    {
        var cut = taskPath.LastIndexOf('\\');
        var folderPath = cut <= 0 ? "\\" : taskPath[..cut];
        var name = taskPath[(cut + 1)..];
        try
        {
            dynamic service = Connect();
            dynamic folder = service.GetFolder(folderPath);
            return folder.GetTask(name);
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static bool? IsApplied(ScheduledTaskAction a)
    {
        var task = Find(a.TaskPath);
        if (task is null) return null;
        return (bool)task.Enabled == a.Enabled;
    }

    public static TaskUndo Apply(ScheduledTaskAction a, string tweakId)
    {
        var task = Find(a.TaskPath) ?? throw new InvalidOperationException($"Tâche {a.TaskPath} introuvable.");
        bool original = task.Enabled;
        task.Enabled = a.Enabled;
        return new TaskUndo { TweakId = tweakId, TaskPath = a.TaskPath, OriginalEnabled = original };
    }

    public static void Restore(TaskUndo u)
    {
        var task = Find(u.TaskPath);
        if (task is null) return; // supprimée depuis : rien à rétablir
        task.Enabled = u.OriginalEnabled;
    }
}
