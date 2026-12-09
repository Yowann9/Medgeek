using System.Diagnostics;
using Medgeek.Core.Logging;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Medgeek.Stress;

/// <summary>
/// Charge GPU : un calcul (compute shader Direct3D 11) très lourd relancé en boucle sur la carte
/// graphique la mieux dotée en mémoire. Chaque lot est court (≈ 50 ms) pour ne jamais déclencher
/// la réinitialisation du pilote par Windows, et l'arrêt est immédiat entre deux lots.
/// </summary>
internal sealed class GpuStress : IDisposable
{
    private const int Elements = 1 << 20; // 1 048 576 × float4 = 16 Mo
    private const int ThreadsPerGroup = 256;

    private const string Shader = """
        RWStructuredBuffer<float4> data : register(u0);
        cbuffer Params : register(b0) { uint iterations; uint3 pad; };

        [numthreads(256, 1, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            float4 v = data[id.x];
            float4 k = float4(0.9999, 1.0001, 0.99995, 1.00005);
            [loop]
            for (uint i = 0; i < iterations; i++)
            {
                v = mad(v, k, float4(1e-4, -1e-4, 2e-4, -2e-4));
                v = sin(v) * 0.5 + v * 0.5;
                v = mad(v, v, -v * 0.999);
            }
            data[id.x] = v;
        }
        """;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11Buffer? _buffer;
    private ID3D11Buffer? _params;
    private ID3D11UnorderedAccessView? _uav;
    private ID3D11ComputeShader? _shader;
    private ID3D11Query? _fence;

    public string AdapterName { get; private set; } = "";

    /// <summary>
    /// Crée un périphérique Direct3D 11 sur la carte graphique qui a le plus de mémoire dédiée
    /// (la carte dédiée d'un portable, pas le circuit intégré).
    /// </summary>
    internal static (ID3D11Device Device, ID3D11DeviceContext Context, string Name, ulong DedicatedBytes) CreateBestDevice()
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? best = null;
        ulong bestMemory = 0;
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            var desc = adapter.Description1;
            var isSoftware = (desc.Flags & AdapterFlags.Software) != 0;
            if (!isSoftware && (ulong)desc.DedicatedVideoMemory >= bestMemory)
            {
                best?.Dispose();
                best = adapter;
                bestMemory = (ulong)desc.DedicatedVideoMemory;
            }
            else adapter.Dispose();
        }
        if (best is null) throw new InvalidOperationException("Aucune carte graphique Direct3D 11 trouvée.");
        var name = best.Description1.Description;
        D3D11.D3D11CreateDevice(best, DriverType.Unknown, DeviceCreationFlags.None,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        best.Dispose();
        return (device, context, name, bestMemory);
    }

    /// <summary>Prépare la carte graphique. Lève une exception si Direct3D 11 n'est pas disponible.</summary>
    public void Initialize()
    {
        var (device, context, name, _) = CreateBestDevice();
        AdapterName = name;
        _device = device;
        _context = context;

        var bytecode = Compiler.Compile(Shader, "main", "medgeek-stress.hlsl", "cs_5_0", ShaderFlags.OptimizationLevel3);
        _shader = _device.CreateComputeShader(bytecode.Span);

        var initial = new float[Elements * 4];
        var rnd = new Random(58);
        for (int i = 0; i < initial.Length; i++) initial[i] = (float)rnd.NextDouble();
        _buffer = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = Elements * 16,
            BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
            Usage = ResourceUsage.Default,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = 16,
        });
        _context.UpdateSubresource(initial.AsSpan(), _buffer);
        _uav = _device.CreateUnorderedAccessView(_buffer);
        _params = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = 16,
            BindFlags = BindFlags.ConstantBuffer,
            Usage = ResourceUsage.Default,
        });
        _fence = _device.CreateQuery(new QueryDescription(QueryType.Event));

        _context.CSSetShader(_shader);
        _context.CSSetUnorderedAccessView(0, _uav);
        _context.CSSetConstantBuffer(0, _params);
        AppLog.Info($"Stress GPU : {AdapterName}");
    }

    private void SetIterations(uint iterations)
    {
        Span<uint> p = [iterations, 0, 0, 0];
        _context!.UpdateSubresource(p, _params!);
    }

    /// <summary>Un lot de calcul ; renvoie sa durée.</summary>
    private TimeSpan RunBatch(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        _context!.Dispatch(Elements / ThreadsPerGroup, 1, 1);
        _context.End(_fence!);
        _context.Flush();
        while (!_context.IsDataAvailable(_fence!))
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5))
                throw new TimeoutException("La carte graphique ne répond plus (pilote bloqué ?).");
            Thread.Sleep(0);
        }
        ct.ThrowIfCancellationRequested();
        return sw.Elapsed;
    }

    /// <summary>Boucle de charge jusqu'à l'annulation. <paramref name="active"/> : faux = repos (charge variable).</summary>
    public void Run(CancellationToken ct, Func<bool>? active = null)
    {
        uint iterations = 64;
        SetIterations(iterations);
        // Calibrage : lots de 40 à 80 ms (très loin du délai de 2 s de Windows)
        while (!ct.IsCancellationRequested)
        {
            if (active is not null && !active()) { Thread.Sleep(20); continue; }
            var t = RunBatch(ct);
            if (t < TimeSpan.FromMilliseconds(40) && iterations < 1 << 16) { iterations *= 2; SetIterations(iterations); }
            else if (t > TimeSpan.FromMilliseconds(80) && iterations > 8) { iterations /= 2; SetIterations(iterations); }
            Batches++;
        }
    }

    public long Batches { get; private set; }

    public void Dispose()
    {
        try { _context?.ClearState(); } catch { /* périphérique perdu */ }
        _fence?.Dispose();
        _uav?.Dispose();
        _buffer?.Dispose();
        _params?.Dispose();
        _shader?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
