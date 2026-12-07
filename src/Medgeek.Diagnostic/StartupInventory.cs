using Medgeek.Core.Logging;
using Microsoft.Win32;

namespace Medgeek.Diagnostic;

/// <summary>Programme lancé au démarrage de Windows.</summary>
/// <param name="Name">Nom de l'entrée.</param>
/// <param name="Command">Commande lancée.</param>
/// <param name="Location">Où elle est déclarée (clé de registre ou dossier Démarrage).</param>
/// <param name="Enabled">Faux si désactivée dans le Gestionnaire des tâches.</param>
/// <param name="ApprovedHive">Ruche où est stocké l'état activé/désactivé (HKLM ou HKCU).</param>
/// <param name="ApprovedKey">Clé StartupApproved correspondante.</param>
/// <param name="ApprovedValue">Nom de la valeur dans cette clé.</param>
public sealed record StartupEntry(string Name, string Command, string Location, bool Enabled,
    string ApprovedHive = "", string ApprovedKey = "", string ApprovedValue = "");

/// <summary>
/// Liste les programmes au démarrage, comme l'onglet « Démarrage » du Gestionnaire des tâches :
/// clés Run (machine, utilisateur, 32 bits) et dossiers Démarrage, avec l'état activé/désactivé
/// lu dans StartupApproved (que le Gestionnaire des tâches utilise lui-même).
/// </summary>
public static class StartupInventory
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run", $@"{Approved}\Run");
        ReadRun(list, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run (32 bits)", $@"{Approved}\Run32");
        ReadRun(list, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU\\Run", $@"{Approved}\Run");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "Démarrage (tous)");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Démarrage (utilisateur)");
        return list;
    }

    private static void ReadRun(List<StartupEntry> list, RegistryKey hive, string path, string label, string approvedPath)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;
            using var approved = hive.OpenSubKey(approvedPath);
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = key.GetValue(name)?.ToString() ?? "";
                list.Add(new StartupEntry(name, cmd, label, IsEnabled(approved, name), HiveName(hive), approvedPath, name));
            }
        }
        catch (Exception ex) { AppLog.Warn($"Lecture du démarrage ({label})", ex); }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, RegistryKey hive, string label)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            using var approved = hive.OpenSubKey($@"{Approved}\StartupFolder");
            foreach (var file in Directory.GetFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), file, label, IsEnabled(approved, name),
                    HiveName(hive), $@"{Approved}\StartupFolder", name));
            }
        }
        catch (Exception ex) { AppLog.Warn($"Lecture du démarrage ({label})", ex); }
    }

    /// <summary>
    /// StartupApproved : 12 octets ; le premier vaut 2 ou 6 si activé, 3 ou 7 si désactivé.
    /// Absence de valeur = activé.
    /// </summary>
    private static string HiveName(RegistryKey hive) => hive == Registry.LocalMachine ? "HKLM" : "HKCU";

    /// <summary>
    /// Active ou désactive une entrée exactement comme le Gestionnaire des tâches (valeur StartupApproved).
    /// L'entrée elle-même n'est jamais supprimée : réversible à tout moment.
    /// </summary>
    public static void SetEnabled(StartupEntry entry, bool enabled)
    {
        var hive = entry.ApprovedHive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
        using var key = hive.CreateSubKey(entry.ApprovedKey, writable: true);
        key.SetValue(entry.ApprovedValue,
            Medgeek.Core.Maintenance.MaintenanceRules.StartupApprovedValue(enabled, DateTime.UtcNow),
            RegistryValueKind.Binary);
        AppLog.Info($"Démarrage : « {entry.Name} » {(enabled ? "activé" : "désactivé")} ({entry.Location}).");
    }

    internal static bool IsEnabled(RegistryKey? approved, string name) =>
        Medgeek.Core.Diagnostics.DiagnosticRules.IsStartupEnabled(approved?.GetValue(name) as byte[]);
}

/// <summary>Tâche planifiée jugée suspecte.</summary>
public sealed record SuspiciousTask(string Path, string Command);

/// <summary>Recherche des tâches planifiées qui lancent des scripts ou des fichiers depuis des dossiers temporaires.</summary>
public static class ScheduledTasks
{
    public static List<SuspiciousTask> FindSuspicious()
    {
        var result = new List<SuspiciousTask>();
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null) return result;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        Walk(service.GetFolder("\\"), result);
        return result;
    }

    private static void Walk(dynamic folder, List<SuspiciousTask> result)
    {
        string path = folder.Path;
        // Les tâches de Microsoft sont nombreuses et légitimes
        if (path.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;

        foreach (dynamic task in folder.GetTasks(1)) // 1 = inclure les tâches cachées
        {
            try
            {
                foreach (dynamic action in task.Definition.Actions)
                {
                    if ((int)action.Type != 0) continue; // 0 = lancer un programme
                    string command = $"{action.Path} {action.Arguments}".Trim();
                    if (Medgeek.Core.Diagnostics.DiagnosticRules.IsSuspiciousCommand(command)) result.Add(new SuspiciousTask((string)task.Path, command));
                }
            }
            catch (Exception ex) { AppLog.Warn("Lecture d'une tâche planifiée", ex); }
        }
        foreach (dynamic sub in folder.GetFolders(0)) Walk(sub, result);
    }
}
