using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Medgeek.Hardware.Driver;

/// <summary>
/// Appels au Gestionnaire de contrôle des services (advapi32) pour charger / décharger
/// un pilote noyau sous forme de service temporaire, comme le font HWiNFO ou CPU-Z.
/// </summary>
internal static class NativeServiceApi
{
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;
    private const uint SERVICE_KERNEL_DRIVER = 0x00000001;
    private const uint SERVICE_DEMAND_START = 0x00000003;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateService(IntPtr hSCManager, string serviceName, string displayName,
        uint desiredAccess, uint serviceType, uint startType, uint errorControl, string binaryPathName,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string? serviceStartName, string? password);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartService(IntPtr hService, int numServiceArgs, string[]? serviceArgs);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint control, ref SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    /// <summary>Vrai si un service portant ce nom existe.</summary>
    public static bool ServiceExists(string name)
    {
        var scm = OpenManager();
        try
        {
            var svc = OpenService(scm, name, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero) return false;
            CloseServiceHandle(svc);
            return true;
        }
        finally { CloseServiceHandle(scm); }
    }

    /// <summary>Crée (si besoin) puis démarre un service pilote noyau.</summary>
    public static void CreateAndStartKernelService(string name, string displayName, string sysPath)
    {
        var scm = OpenManager();
        try
        {
            var svc = CreateService(scm, name, displayName, SERVICE_ALL_ACCESS, SERVICE_KERNEL_DRIVER,
                SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL, sysPath, null, IntPtr.Zero, null, null, null);
            if (svc == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Création du service « {name} » impossible");
            try { Start(svc, name); }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    /// <summary>Démarre un service existant (sans erreur s'il tourne déjà).</summary>
    public static void StartExisting(string name)
    {
        var scm = OpenManager();
        try
        {
            var svc = OpenService(scm, name, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Ouverture du service « {name} » impossible");
            try { Start(svc, name); }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    /// <summary>Arrête un service ; si <paramref name="delete"/>, le supprime. Ne lève pas d'exception si absent.</summary>
    public static void StopService(string name, bool delete)
    {
        var scm = OpenManager();
        try
        {
            var svc = OpenService(scm, name, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ERROR_SERVICE_DOES_NOT_EXIST) return;
                throw new Win32Exception(err, $"Ouverture du service « {name} » impossible");
            }
            try
            {
                var status = new SERVICE_STATUS();
                if (!ControlService(svc, SERVICE_CONTROL_STOP, ref status))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_NOT_ACTIVE)
                        throw new Win32Exception(err, $"Arrêt du service « {name} » impossible");
                }
                if (delete && !DeleteService(svc))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_MARKED_FOR_DELETE)
                        throw new Win32Exception(err, $"Suppression du service « {name} » impossible");
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private static void Start(IntPtr svc, string name)
    {
        if (!StartService(svc, 0, null))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != ERROR_SERVICE_ALREADY_RUNNING)
                throw new Win32Exception(err, $"Démarrage du pilote « {name} » refusé par Windows");
        }
    }

    private static IntPtr OpenManager()
    {
        var scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Accès au gestionnaire de services refusé (droits administrateur ?)");
        return scm;
    }
}
