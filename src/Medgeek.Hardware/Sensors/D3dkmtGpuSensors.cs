using System.Runtime.InteropServices;
using Medgeek.Core.Logging;
using Medgeek.Core.Sensors;

namespace Medgeek.Hardware.Sensors;

/// <summary>
/// Capteurs GPU lus directement auprès de Windows (API D3DKMT du noyau graphique, WDDM 2.4+),
/// comme le fait le Gestionnaire des tâches : température, ventilateur, puissance, fréquences.
/// Fonctionne pour toute carte dont le pilote expose ces données (dont les GPU récents que
/// LibreHardwareMonitor ne reconnaît pas encore), sans aucun pilote supplémentaire.
/// </summary>
internal sealed class D3dkmtGpuSensors
{
    private const int KMTQAITYPE_ADAPTERREGISTRYINFO = 8;
    private const int KMTQAITYPE_NODEPERFDATA = 61;
    private const int KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint hAdapter;
        public LUID AdapterLuid;
        public uint NumOfSources;
        public int bPrecisePresentRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public int Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;       // Hz
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;                  // dixièmes de % du TDP
        public uint Temperature;            // dixièmes de °C
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_NODE_PERFDATA
    {
        public uint NodeOrdinal;
        public uint PhysicalAdapterIndex;
        public ulong Frequency;             // Hz
        public ulong MaxFrequency;
        public ulong MaxFrequencyOC;
        public uint Voltage;
        public uint VoltageMax;
        public uint VoltageMaxOC;
        public ulong MaxTransitionLatency;
        public ulong Reserved;              // présent dans les en-têtes récents
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 args);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO args);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER args);

    private sealed class Adapter
    {
        public required uint Handle;
        public required string Name;
        public int NodePerfSize = Marshal.SizeOf<D3DKMT_NODE_PERFDATA>();
        public readonly Dictionary<string, (double Min, double Max)> Extremes = [];
    }

    private List<Adapter>? _adapters;
    private bool _disabled;

    /// <summary>Ajoute les lectures GPU de Windows pour les cartes sans température côté LHM.</summary>
    /// <param name="gpusWithTemperature">Noms des GPU pour lesquels LHM fournit déjà une température.</param>
    public void Collect(ICollection<string> gpusWithTemperature, List<SensorReading> into)
    {
        if (_disabled) return;
        try
        {
            _adapters ??= OpenAdapters();
            foreach (var a in _adapters)
            {
                if (gpusWithTemperature.Contains(a.Name)) continue;
                ReadAdapter(a, into);
            }
        }
        catch (Exception ex)
        {
            _disabled = true; // API absente ou refusée : on n'insiste pas
            AppLog.Warn("Capteurs GPU Windows (D3DKMT) indisponibles", ex);
        }
    }

    private void ReadAdapter(Adapter a, List<SensorReading> into)
    {
        var perf = new D3DKMT_ADAPTER_PERFDATA();
        if (!Query(a.Handle, KMTQAITYPE_ADAPTERPERFDATA, ref perf)) return;

        if (perf.Temperature > 0)
            Add(a, into, "GPU Temperature", SensorKind.Temperature, perf.Temperature / 10.0);
        if (perf.FanRPM > 0)
            Add(a, into, "GPU Fan", SensorKind.Fan, perf.FanRPM);
        if (perf.Power > 0)
            Add(a, into, "GPU Power (% TDP)", SensorKind.Level, perf.Power / 10.0);
        if (perf.MemoryFrequency > 0)
            Add(a, into, "GPU Memory", SensorKind.Clock, perf.MemoryFrequency / 1_000_000.0);

        // Fréquence du moteur 3D (nœud 0)
        var node = new D3DKMT_NODE_PERFDATA { NodeOrdinal = 0, PhysicalAdapterIndex = 0 };
        if (QueryNode(a, ref node) && node.Frequency > 0)
            Add(a, into, "GPU Core", SensorKind.Clock, node.Frequency / 1_000_000.0);
    }

    private static void Add(Adapter a, List<SensorReading> into, string name, SensorKind kind, double value)
    {
        var (min, max) = a.Extremes.TryGetValue(name, out var e) ? (Math.Min(e.Min, value), Math.Max(e.Max, value)) : (value, value);
        a.Extremes[name] = (min, max);
        into.Add(new SensorReading($"/d3dkmt/{a.Handle}/{name}", a.Name, HardwareCategory.Gpu, name, kind, value, min, max));
    }

    private static List<Adapter> OpenAdapters()
    {
        var list = new List<Adapter>();
        var args = new D3DKMT_ENUMADAPTERS2();
        if (D3DKMTEnumAdapters2(ref args) != 0 || args.NumAdapters == 0) return list;

        int size = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
        var buffer = Marshal.AllocHGlobal(size * (int)args.NumAdapters);
        try
        {
            args.pAdapters = buffer;
            if (D3DKMTEnumAdapters2(ref args) != 0) return list;
            for (int i = 0; i < args.NumAdapters; i++)
            {
                var info = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(buffer + i * size);
                var name = ReadAdapterName(info.hAdapter);
                // Le rendu logiciel de Microsoft n'a pas de capteurs
                if (string.IsNullOrWhiteSpace(name) || name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                {
                    Close(info.hAdapter);
                    continue;
                }
                list.Add(new Adapter { Handle = info.hAdapter, Name = name });
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        AppLog.Info($"Capteurs GPU Windows : {list.Count} carte(s) — {string.Join(", ", list.Select(a => a.Name))}");
        return list;
    }

    private static string ReadAdapterName(uint handle)
    {
        // D3DKMT_ADAPTERREGISTRYINFO : 4 chaînes de 260 caractères ; la première est le nom de la carte
        const int chars = 260 * 4;
        var buf = Marshal.AllocHGlobal(chars * 2);
        try
        {
            var q = new D3DKMT_QUERYADAPTERINFO
            {
                hAdapter = handle, Type = KMTQAITYPE_ADAPTERREGISTRYINFO,
                pPrivateDriverData = buf, PrivateDriverDataSize = chars * 2,
            };
            return D3DKMTQueryAdapterInfo(ref q) == 0 ? (Marshal.PtrToStringUni(buf) ?? "").Trim() : "";
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool Query<T>(uint handle, int type, ref T data) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(data, buf, false);
            var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = handle, Type = type, pPrivateDriverData = buf, PrivateDriverDataSize = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return false;
            data = Marshal.PtrToStructure<T>(buf);
            return true;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Les anciennes versions de Windows n'ont pas le champ Reserved : on réessaie sans.</summary>
    private static bool QueryNode(Adapter a, ref D3DKMT_NODE_PERFDATA node)
    {
        var buf = Marshal.AllocHGlobal(Marshal.SizeOf<D3DKMT_NODE_PERFDATA>());
        try
        {
            foreach (var size in new[] { a.NodePerfSize, a.NodePerfSize - 8 })
            {
                Marshal.StructureToPtr(node, buf, false);
                var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = a.Handle, Type = KMTQAITYPE_NODEPERFDATA, pPrivateDriverData = buf, PrivateDriverDataSize = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref q) == 0)
                {
                    a.NodePerfSize = size;
                    node = Marshal.PtrToStructure<D3DKMT_NODE_PERFDATA>(buf);
                    return true;
                }
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void Close(uint handle)
    {
        var c = new D3DKMT_CLOSEADAPTER { hAdapter = handle };
        try { D3DKMTCloseAdapter(ref c); } catch { /* sans importance */ }
    }

    public void Dispose()
    {
        if (_adapters is null) return;
        foreach (var a in _adapters) Close(a.Handle);
        _adapters = null;
    }
}
