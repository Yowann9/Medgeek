using System.ComponentModel;
using System.Runtime.InteropServices;
using Medgeek.Core;
using Medgeek.Core.Logging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Medgeek.Hardware.Driver;

/// <summary>État du pilote de capteurs.</summary>
public enum DriverState
{
    /// <summary>Pas encore tenté.</summary>
    NotLoaded,
    /// <summary>PawnIO était déjà installé et actif sur ce PC : on l'utilise sans y toucher.</summary>
    AlreadyRunning,
    /// <summary>PawnIO était installé mais arrêté : on l'a démarré (et on l'arrêtera en sortant).</summary>
    StartedExisting,
    /// <summary>Chargé par Medgeek comme service temporaire (supprimé en sortant).</summary>
    LoadedTemporary,
    /// <summary>Fichier PawnIO.sys absent du dossier tools.</summary>
    MissingFile,
    /// <summary>Windows a refusé de charger le pilote (Intégrité de la mémoire, liste de blocage, politique…).</summary>
    Blocked,
    /// <summary>Autre échec.</summary>
    Failed,
}

/// <summary>
/// Charge le pilote PawnIO (signé, open source, GPL avec exception IOCTL) le temps de la session,
/// exactement comme les logiciels du commerce chargent leur propre pilote :
///  1. le fichier PawnIO.sys est copié depuis la clé (tools\) vers C:\ProgramData\Medgeek\driver ;
///  2. un service noyau temporaire est créé et démarré ;
///  3. à la fermeture, le service est arrêté et supprimé, et le fichier effacé.
/// Rien ne reste sur le PC du client (important : l'anti-triche FACEIT bloque PawnIO).
/// </summary>
public sealed class PawnIoDriverManager
{
    /// <summary>Nom du service installé par l'installeur officiel de PawnIO.</summary>
    public const string OfficialServiceName = "PawnIO";
    /// <summary>Nom du service temporaire créé par Medgeek.</summary>
    public const string TemporaryServiceName = "MedgeekPawnIO";
    public const string DriverFileName = "PawnIO.sys";

    private const int ERROR_INVALID_IMAGE_HASH = 577;
    private const int ERROR_DRIVER_BLOCKED = 1275;

    private readonly AppPaths _paths;
    private string? _copiedDriverPath;

    public PawnIoDriverManager(AppPaths paths)
    {
        _paths = paths;
    }

    public DriverState State { get; private set; } = DriverState.NotLoaded;

    /// <summary>Message lisible décrivant l'état (pour l'interface).</summary>
    public string StatusMessage { get; private set; } = "Pilote de capteurs non chargé.";

    /// <summary>Chemin attendu du pilote sur la clé.</summary>
    public string SourceDriverPath => Path.Combine(_paths.ToolsDirectory, DriverFileName);

    /// <summary>Vrai si les capteurs bas niveau (CPU, carte mère, RAM) sont accessibles.</summary>
    public bool IsAvailable => State is DriverState.AlreadyRunning or DriverState.StartedExisting or DriverState.LoadedTemporary;

    /// <summary>Tente de rendre PawnIO disponible. Ne lève jamais d'exception.</summary>
    public DriverState EnsureLoaded()
    {
        // Déjà opérationnel pour cette session : rien à faire
        if (IsAvailable && IsDeviceReachable()) return State;

        try
        {
            // 0. Nettoyage d'un éventuel service temporaire laissé par un plantage précédent
            CleanupStaleTemporaryService();

            // 1. Déjà actif (installé par l'utilisateur ou un autre logiciel) ?
            if (IsDeviceReachable())
                return Set(DriverState.AlreadyRunning, "PawnIO était déjà actif sur ce PC : utilisé tel quel.");

            // 2. Installé mais arrêté ?
            if (NativeServiceApi.ServiceExists(OfficialServiceName))
            {
                NativeServiceApi.StartExisting(OfficialServiceName);
                if (IsDeviceReachable())
                    return Set(DriverState.StartedExisting, "PawnIO (déjà installé) démarré pour la session.");
            }

            // 3. Chargement temporaire depuis la clé
            if (!File.Exists(SourceDriverPath))
                return Set(DriverState.MissingFile,
                    $"Fichier {DriverFileName} absent du dossier « tools » : températures CPU, ventilateurs et tensions indisponibles. " +
                    "Voir Paramètres → Pilote de capteurs.");

            Directory.CreateDirectory(_paths.DriverWorkDirectory);
            var target = Path.Combine(_paths.DriverWorkDirectory, DriverFileName);
            File.Copy(SourceDriverPath, target, overwrite: true);
            _copiedDriverPath = target;

            NativeServiceApi.CreateAndStartKernelService(TemporaryServiceName, "Medgeek - pilote capteurs (temporaire)", target);

            if (!IsDeviceReachable())
                return Set(DriverState.Failed, "Le pilote a démarré mais ne répond pas.");

            AppLog.Info("PawnIO chargé en service temporaire.");
            return Set(DriverState.LoadedTemporary, "Pilote de capteurs chargé pour la session (sera retiré à la fermeture).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is ERROR_INVALID_IMAGE_HASH or ERROR_DRIVER_BLOCKED)
        {
            AppLog.Warn("Chargement de PawnIO bloqué par Windows", ex);
            TryRemoveTemporary();
            return Set(DriverState.Blocked,
                "Windows bloque le pilote de capteurs (Intégrité de la mémoire, liste de blocage ou politique d'entreprise). " +
                "Les capteurs GPU, disques et batterie restent disponibles.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Chargement de PawnIO impossible", ex);
            TryRemoveTemporary();
            return Set(DriverState.Failed, $"Chargement du pilote de capteurs impossible : {ex.Message}");
        }
    }

    /// <summary>
    /// Remet le PC dans son état d'origine. À appeler APRÈS avoir fermé la bibliothèque de capteurs.
    /// </summary>
    public void Unload()
    {
        try
        {
            switch (State)
            {
                case DriverState.LoadedTemporary:
                    TryRemoveTemporary();
                    AppLog.Info("PawnIO temporaire retiré.");
                    break;
                case DriverState.StartedExisting:
                    NativeServiceApi.StopService(OfficialServiceName, delete: false);
                    AppLog.Info("PawnIO (installé) remis à l'arrêt.");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Déchargement de PawnIO incomplet", ex);
        }
        finally
        {
            State = DriverState.NotLoaded;
        }
    }

    /// <summary>
    /// Copie PawnIO.sys depuis une installation officielle présente sur CE PC vers le dossier tools de la clé.
    /// Pratique : installer PawnIO une fois sur le PC de l'atelier, puis importer.
    /// </summary>
    /// <returns>Chemin copié, ou null si aucune installation trouvée.</returns>
    public string? ImportFromInstalledService()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{OfficialServiceName}");
        var imagePath = key?.GetValue("ImagePath") as string;
        var resolved = ResolveImagePath(imagePath);
        if (resolved is null || !File.Exists(resolved)) return null;

        Directory.CreateDirectory(_paths.ToolsDirectory);
        File.Copy(resolved, SourceDriverPath, overwrite: true);
        return SourceDriverPath;
    }

    /// <summary>Convertit un ImagePath de service ("\??\C:\…", "System32\drivers\…") en chemin réel.</summary>
    internal static string? ResolveImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        var p = Environment.ExpandEnvironmentVariables(imagePath.Trim().Trim('"'));
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), p[12..]);
        else if (p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), p);
        return p;
    }

    private DriverState Set(DriverState state, string message)
    {
        State = state;
        StatusMessage = message;
        return state;
    }

    private void CleanupStaleTemporaryService()
    {
        try
        {
            if (NativeServiceApi.ServiceExists(TemporaryServiceName))
            {
                AppLog.Warn("Service PawnIO temporaire d'une session précédente trouvé : nettoyage.");
                NativeServiceApi.StopService(TemporaryServiceName, delete: true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Nettoyage du service temporaire impossible", ex);
        }
    }

    private void TryRemoveTemporary()
    {
        try { NativeServiceApi.StopService(TemporaryServiceName, delete: true); }
        catch (Exception ex) { AppLog.Warn("Suppression du service temporaire impossible", ex); }

        var file = _copiedDriverPath ?? Path.Combine(_paths.DriverWorkDirectory, DriverFileName);
        // Le fichier peut rester verrouillé quelques instants après l'arrêt du pilote
        for (int i = 0; i < 10 && File.Exists(file); i++)
        {
            try { File.Delete(file); }
            catch { Thread.Sleep(200); }
        }
    }

    // --- Détection du périphérique \\.\PawnIO ---

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    /// <summary>Vrai si le service temporaire de Medgeek existe encore (contrôle après fermeture).</summary>
    public static bool TemporaryServiceExists()
    {
        try { return NativeServiceApi.ServiceExists(TemporaryServiceName); }
        catch { return false; }
    }

    /// <summary>Vrai si le périphérique exposé par le pilote PawnIO répond.</summary>
    public static bool IsDeviceReachable()
    {
        using var handle = CreateFile(@"\\.\PawnIO", GENERIC_READ | GENERIC_WRITE, 0x3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return !handle.IsInvalid;
    }
}
