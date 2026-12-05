namespace Medgeek.Core;

/// <summary>
/// Emplacements utilisés par Medgeek.
/// - À côté de l'exe (clé USB) : paramètres, données, outils, dossiers clients.
/// - Sur le PC client (C:\ProgramData\Medgeek) : sauvegardes, quarantaine, pilote temporaire,
///   pour que les restaurations restent possibles après le retrait de la clé.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string baseDirectory, string machineDataDirectory)
    {
        BaseDirectory = baseDirectory;
        MachineDataDirectory = machineDataDirectory;
    }

    /// <summary>Dossier de l'exécutable (racine de la clé USB).</summary>
    public string BaseDirectory { get; }

    /// <summary>Dossier de travail sur le PC client.</summary>
    public string MachineDataDirectory { get; }

    public string SettingsFile => Path.Combine(BaseDirectory, "settings.json");
    public string DataDirectory => Path.Combine(BaseDirectory, "data");
    public string ToolsDirectory => Path.Combine(BaseDirectory, "tools");
    public string ClientsDirectory => Path.Combine(BaseDirectory, "Clients");
    public string LogsDirectory => Path.Combine(BaseDirectory, "logs");

    public string DriverWorkDirectory => Path.Combine(MachineDataDirectory, "driver");
    public string BackupsDirectory => Path.Combine(MachineDataDirectory, "Backups");
    public string QuarantineDirectory => Path.Combine(MachineDataDirectory, "Quarantine");

    /// <summary>Emplacements par défaut, calculés depuis l'exe en cours.</summary>
    public static AppPaths Default()
    {
        var exeDir = AppContext.BaseDirectory;
        // En publication "single-file", AppContext.BaseDirectory pointe bien sur le dossier de l'exe.
        var machine = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Medgeek");
        return new AppPaths(exeDir, machine);
    }
}
