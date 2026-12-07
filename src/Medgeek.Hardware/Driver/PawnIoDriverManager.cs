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
    /// <summary>Installé en silence par Medgeek pour la session (désinstallé en sortant).</summary>
    InstalledForSession,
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
    /// <summary>Installeur officiel de PawnIO, livré dans tools\ par la compilation.</summary>
    public const string SetupFileName = "PawnIO_setup.exe";
    /// <summary>Marqueur sur le PC client : « c'est Medgeek qui a installé PawnIO ».</summary>
    private const string MarkerFileName = "pawnio-installe-par-medgeek.txt";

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
    public bool IsAvailable => State is DriverState.AlreadyRunning or DriverState.StartedExisting
                                       or DriverState.LoadedTemporary or DriverState.InstalledForSession;

    /// <summary>Chemin attendu de l'installeur officiel sur la clé.</summary>
    public string SetupPath => Path.Combine(_paths.ToolsDirectory, SetupFileName);

    private string MarkerPath => Path.Combine(_paths.MachineDataDirectory, MarkerFileName);

    /// <summary>Vrai si PawnIO a été installé par Medgeek (cette session ou une session interrompue).</summary>
    private bool InstalledByMedgeek => File.Exists(MarkerPath);

    private string PendingUninstallPath => Path.Combine(_paths.MachineDataDirectory, "pawnio-desinstallation-en-cours.txt");

    /// <summary>
    /// Si Medgeek vient d'être fermé puis relancé aussitôt, la désinstallation programmée peut encore
    /// tourner : on l'attend (90 s max) pour qu'elle ne retire pas le pilote de la nouvelle session.
    /// </summary>
    private void WaitForPendingUninstall()
    {
        if (!File.Exists(PendingUninstallPath)) return;
        if (DateTime.Now - File.GetLastWriteTime(PendingUninstallPath) > TimeSpan.FromMinutes(5))
        {
            TryDelete(PendingUninstallPath); // témoin périmé (PC éteint entre-temps…)
            return;
        }
        AppLog.Info("Désinstallation de PawnIO de la session précédente en cours : attente…");
        var limit = DateTime.Now.AddSeconds(90);
        while (File.Exists(PendingUninstallPath) && DateTime.Now < limit) Thread.Sleep(500);
        TryDelete(PendingUninstallPath);
    }

    /// <summary>Tente de rendre PawnIO disponible. Ne lève jamais d'exception.</summary>
    public DriverState EnsureLoaded()
    {
        // Déjà opérationnel pour cette session : rien à faire
        if (IsAvailable && IsDeviceReachable()) return State;

        try
        {
            WaitForPendingUninstall();
            AppLog.Info($"Au démarrage : PawnIO actif = {IsDeviceReachable()}, installé = {IsRegisteredAsInstalled()}, " +
                        $"installé par Medgeek = {InstalledByMedgeek}.");

            // 0. Nettoyage d'un éventuel service temporaire laissé par un plantage précédent
            CleanupStaleTemporaryService();

            // Désinstallation de la session précédente bien terminée : on efface le marqueur
            if (InstalledByMedgeek && !IsDeviceReachable() && !IsRegisteredAsInstalled())
                TryDelete(MarkerPath);

            // 1. Déjà actif ?
            if (IsDeviceReachable())
            {
                // Reste d'une session Medgeek interrompue : on le retirera à la fermeture
                if (InstalledByMedgeek)
                    return Set(DriverState.InstalledForSession, "Pilote de capteurs actif (sera retiré à la fermeture).");
                return Set(DriverState.AlreadyRunning, "PawnIO était déjà installé sur ce PC : utilisé tel quel.");
            }

            // 2. Installé mais arrêté ?
            if (NativeServiceApi.ServiceExists(OfficialServiceName))
            {
                NativeServiceApi.StartExisting(OfficialServiceName);
                if (IsDeviceReachable())
                    return Set(DriverState.StartedExisting, "PawnIO (déjà installé) démarré pour la session.");
            }

            // 3. Installation silencieuse pour la session avec l'installeur officiel (méthode principale)
            if (File.Exists(SetupPath))
            {
                Directory.CreateDirectory(_paths.MachineDataDirectory);
                File.WriteAllText(MarkerPath, $"Installé par Medgeek le {DateTime.Now:dd/MM/yyyy HH:mm}"); // avant : en cas de plantage
                var code = RunSetup("-install -silent", TimeSpan.FromSeconds(90));
                if (IsDeviceReachable())
                {
                    AppLog.Info($"PawnIO installé pour la session (code {code}).");
                    return Set(DriverState.InstalledForSession, "Pilote de capteurs installé pour la session (retiré automatiquement à la fermeture).");
                }
                AppLog.Warn($"Installation silencieuse de PawnIO sans effet (code {code}).");
                if (!NativeServiceApi.ServiceExists(OfficialServiceName)) TryDelete(MarkerPath);
                if (code is 577 or 1275)
                    return Set(DriverState.Blocked, BlockedMessage);
            }

            // 4. Secours : chargement direct du .sys comme service temporaire
            if (!File.Exists(SourceDriverPath))
                return Set(DriverState.MissingFile,
                    $"Pilote de capteurs introuvable ({SetupFileName} absent du dossier « tools ») : températures CPU, ventilateurs et tensions indisponibles.");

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
            return Set(DriverState.Blocked, BlockedMessage);
        }
        catch (Exception ex)
        {
            AppLog.Error("Chargement de PawnIO impossible", ex);
            TryRemoveTemporary();
            return Set(DriverState.Failed, $"Chargement du pilote de capteurs impossible : {ex.Message}");
        }
    }

    private const string BlockedMessage =
        "Windows bloque le pilote de capteurs (Intégrité de la mémoire, liste de blocage ou politique d'entreprise). " +
        "Les capteurs GPU, disques et batterie restent disponibles.";

    /// <summary>
    /// Remet le PC dans son état d'origine. À appeler APRÈS avoir fermé la bibliothèque de capteurs.
    /// </summary>
    public void Unload()
    {
        try
        {
            // Installé par Medgeek (cette session ou une précédente) : désinstallation silencieuse,
            // lancée APRÈS la fermeture de Medgeek pour que plus aucun accès au pilote ne le retienne
            if (InstalledByMedgeek)
            {
                ScheduleUninstallAfterExit();
                return;
            }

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

    /// <summary>Lance l'installeur officiel (fourni dans tools\) et renvoie son code de sortie.</summary>
    private int RunSetup(string arguments, TimeSpan timeout)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(SetupPath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(); } catch { /* déjà terminé */ }
            return -1;
        }
        return p.ExitCode;
    }

    /// <summary>
    /// Programme la désinstallation de PawnIO dès que Medgeek sera fermé (petit processus PowerShell
    /// caché qui attend la fin de Medgeek). Constaté sur PC réel : désinstallé pendant que Medgeek
    /// tourne encore, le pilote reste chargé jusqu'au redémarrage.
    /// </summary>
    private void ScheduleUninstallAfterExit()
    {
        try
        {
            string? uninstaller = null;
            string cleanup = "";
            if (File.Exists(SetupPath))
            {
                // Copie sur le PC : la clé USB peut être retirée juste après la fermeture
                Directory.CreateDirectory(_paths.DriverWorkDirectory);
                var copy = Path.Combine(_paths.DriverWorkDirectory, SetupFileName);
                File.Copy(SetupPath, copy, overwrite: true);
                uninstaller = copy;
                cleanup = $"; Remove-Item -LiteralPath '{Ps(copy)}' -Force -ErrorAction SilentlyContinue";
            }
            else
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                if (key?.GetValue("InstallLocation") is string location && File.Exists(Path.Combine(location, "uninstall.exe")))
                    uninstaller = Path.Combine(location, "uninstall.exe");
            }
            if (uninstaller is null)
            {
                AppLog.Warn("Désinstalleur de PawnIO introuvable : PawnIO reste installé.");
                return;
            }

            // Témoin « désinstallation en cours » : une nouvelle instance l'attend avant de réinstaller
            Directory.CreateDirectory(_paths.MachineDataDirectory);
            File.WriteAllText(PendingUninstallPath, DateTime.Now.ToString("O"));
            var script =
                $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1; " +
                $"Start-Process -FilePath '{Ps(uninstaller)}' -ArgumentList '-uninstall','-silent' -Wait -WindowStyle Hidden{cleanup}; " +
                $"Remove-Item -LiteralPath '{Ps(PendingUninstallPath)}' -Force -ErrorAction SilentlyContinue";
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{script}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            System.Diagnostics.Process.Start(psi);
            AppLog.Info("Désinstallation de PawnIO programmée après la fermeture de Medgeek.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Programmation de la désinstallation de PawnIO impossible", ex);
        }
    }

    private static string Ps(string path) => path.Replace("'", "''");

    /// <summary>
    /// Désinstallation silencieuse : par l'installeur de la clé s'il est là, sinon par le
    /// désinstalleur enregistré par PawnIO (cas d'une clé retirée avant la fermeture).
    /// </summary>
    private void UninstallSilently()
    {
        int code;
        if (File.Exists(SetupPath))
        {
            code = RunSetup("-uninstall -silent", TimeSpan.FromSeconds(90));
        }
        else
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            var location = key?.GetValue("InstallLocation") as string;
            var uninstaller = location is null ? null : Path.Combine(location, "uninstall.exe");
            if (uninstaller is null || !File.Exists(uninstaller))
            {
                AppLog.Warn("Désinstalleur de PawnIO introuvable : PawnIO reste installé.");
                return;
            }
            var psi = new System.Diagnostics.ProcessStartInfo(uninstaller, "-uninstall -silent") { UseShellExecute = false, CreateNoWindow = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.WaitForExit(90_000);
            code = p.HasExited ? p.ExitCode : -1;
        }

        // PawnIO est un pilote Plug-and-Play : Windows peut garder une trace de son service
        // (non chargé) après désinstallation. Ce qui compte : pilote déchargé et logiciel désinstallé.
        var gone = WaitUntil(() => !IsDeviceReachable() && !IsRegisteredAsInstalled(), TimeSpan.FromSeconds(15));
        AppLog.Info($"Désinstallation de PawnIO : code {code}, pilote déchargé : {!IsDeviceReachable()}, " +
                    $"logiciel désinstallé : {!IsRegisteredAsInstalled()}, entrée de service restante : {NativeServiceApi.ServiceExists(OfficialServiceName)}.");
        if (gone) TryDelete(MarkerPath);
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.Now + timeout;
        while (DateTime.Now < end)
        {
            if (condition()) return true;
            Thread.Sleep(500);
        }
        return condition();
    }

    /// <summary>PawnIO apparaît-il dans « Programmes installés » ?</summary>
    public static bool IsRegisteredAsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
        return key is not null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* sans importance */ }
    }

    /// <summary>Vrai si le service PawnIO (installation officielle) existe (contrôle après fermeture).</summary>
    public static bool OfficialServiceExists()
    {
        try { return NativeServiceApi.ServiceExists(OfficialServiceName); }
        catch { return false; }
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
