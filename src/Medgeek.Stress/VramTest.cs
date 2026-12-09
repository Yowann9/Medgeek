using System.Runtime.InteropServices;
using Medgeek.Core.Logging;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;

namespace Medgeek.Stress;

/// <summary>
/// Test de la mémoire de la carte graphique (VRAM) : la carte remplit jusqu'à 75 % de sa mémoire
/// avec des motifs dépendant de l'adresse et du passage, puis les relit elle-même et compte les
/// cases fausses. Une case fausse = puce mémoire défaillante ou fréquence mémoire instable.
/// </summary>
internal sealed class VramTest : IDisposable
{
    private const int ChunkUints = 64 * 1024 * 1024; // 256 Mo par bloc
    private const int PerThread = 16;
    private const int Groups = ChunkUints / (256 * PerThread); // 16 384 groupes (< 65 535)

    private const string Shader = """
        RWStructuredBuffer<uint> mem : register(u0);
        RWStructuredBuffer<uint> errs : register(u1);
        cbuffer Params : register(b0) { uint count; uint passIndex; uint offset; uint unused; };

        uint H(uint i)
        {
            i ^= passIndex * 0x9E3779B9u;
            i ^= i >> 16; i *= 0x7feb352du;
            i ^= i >> 15; i *= 0x846ca68bu;
            i ^= i >> 16;
            return (passIndex & 1) ? ~i : i;
        }

        [numthreads(256, 1, 1)]
        void fill(uint3 id : SV_DispatchThreadID)
        {
            for (uint k = 0; k < 16; k++)
            {
                uint i = id.x * 16 + k;
                if (i < count) mem[i] = H(i + offset);
            }
        }

        [numthreads(256, 1, 1)]
        void verify(uint3 id : SV_DispatchThreadID)
        {
            uint e = 0;
            for (uint k = 0; k < 16; k++)
            {
                uint i = id.x * 16 + k;
                if (i < count && mem[i] != H(i + offset)) e++;
            }
            if (e > 0) InterlockedAdd(errs[0], e);
        }
        """;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11ComputeShader? _fill, _verify;
    private ID3D11Buffer? _params, _errors, _staging;
    private ID3D11UnorderedAccessView? _errorsView;
    private ID3D11Query? _fence;
    private readonly List<(ID3D11Buffer Buffer, ID3D11UnorderedAccessView View)> _chunks = [];

    public string AdapterName { get; private set; } = "";
    public long TestedBytes => (long)_chunks.Count * ChunkUints * 4;
    public int Passes { get; private set; }

    public void Initialize()
    {
        var (device, context, name, dedicated) = GpuStress.CreateBestDevice();
        _device = device;
        _context = context;
        AdapterName = name;

        var fill = Compiler.Compile(Shader, "fill", "medgeek-vram.hlsl", "cs_5_0", ShaderFlags.OptimizationLevel3);
        var verify = Compiler.Compile(Shader, "verify", "medgeek-vram.hlsl", "cs_5_0", ShaderFlags.OptimizationLevel3);
        _fill = _device.CreateComputeShader(fill.Span);
        _verify = _device.CreateComputeShader(verify.Span);

        _params = _device.CreateBuffer(new BufferDescription { ByteWidth = 16, BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Default });
        _errors = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = 16, BindFlags = BindFlags.UnorderedAccess, Usage = ResourceUsage.Default,
            MiscFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4,
        });
        _errorsView = _device.CreateUnorderedAccessView(_errors);
        _staging = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = 16, Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4,
        });
        _fence = _device.CreateQuery(new QueryDescription(QueryType.Event));

        // Jusqu'à 75 % de la mémoire dédiée (au moins un bloc), sans dépasser ce que le pilote accepte
        var wanted = Math.Max(1, (long)(dedicated * 0.75) / (ChunkUints * 4L));
        for (int i = 0; i < wanted; i++)
        {
            try
            {
                var b = _device.CreateBuffer(new BufferDescription
                {
                    ByteWidth = ChunkUints * 4, BindFlags = BindFlags.UnorderedAccess, Usage = ResourceUsage.Default,
                    MiscFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4,
                });
                _chunks.Add((b, _device.CreateUnorderedAccessView(b)));
            }
            catch (Exception ex)
            {
                AppLog.Info($"VRAM : allocation arrêtée à {_chunks.Count} bloc(s) de 256 Mo ({ex.Message}).");
                break;
            }
        }
        if (_chunks.Count == 0) throw new InvalidOperationException("Impossible de réserver de la mémoire sur la carte graphique.");
        AppLog.Info($"Test VRAM : {AdapterName}, {TestedBytes / (1024 * 1024)} Mo sur {dedicated / (1024 * 1024)} Mo.");
    }

    private void SetParams(int pass, int chunk)
    {
        Span<uint> p = [ChunkUints, (uint)pass, (uint)((long)chunk * ChunkUints % uint.MaxValue), 0];
        _context!.UpdateSubresource(p, _params!);
    }

    private void Wait(CancellationToken ct)
    {
        _context!.End(_fence!);
        _context.Flush();
        var start = DateTime.UtcNow;
        while (!_context.IsDataAvailable(_fence!))
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(10)) throw new TimeoutException("La carte graphique ne répond plus (pilote bloqué ?).");
            Thread.Sleep(1);
        }
        ct.ThrowIfCancellationRequested();
    }

    private uint ReadErrors()
    {
        _context!.CopyResource(_staging!, _errors!);
        var mapped = _context.Map(_staging!, 0, MapMode.Read);
        try { return (uint)Marshal.ReadInt32(mapped.DataPointer); }
        finally { _context.Unmap(_staging!, 0); }
    }

    /// <summary>Passages successifs jusqu'à l'annulation. <paramref name="onErrors"/> reçoit (passage, nombre d'erreurs).</summary>
    public void Run(CancellationToken ct, Action<int, long> onErrors, Func<bool>? active = null)
    {
        var ctx = _context!;
        ctx.CSSetConstantBuffer(0, _params!);
        ctx.CSSetUnorderedAccessView(1, _errorsView!);
        for (int pass = 0; !ct.IsCancellationRequested; pass++)
        {
            ctx.CSSetShader(_fill!);
            for (int c = 0; c < _chunks.Count && !ct.IsCancellationRequested; c++)
            {
                while (active is not null && !active() && !ct.IsCancellationRequested) Thread.Sleep(20);
                SetParams(pass, c);
                ctx.CSSetUnorderedAccessView(0, _chunks[c].View);
                ctx.Dispatch(Groups, 1, 1);
                Wait(ct);
            }

            Span<uint> zero = [0, 0, 0, 0];
            ctx.UpdateSubresource(zero, _errors!);
            ctx.CSSetShader(_verify!);
            for (int c = 0; c < _chunks.Count && !ct.IsCancellationRequested; c++)
            {
                SetParams(pass, c);
                ctx.CSSetUnorderedAccessView(0, _chunks[c].View);
                ctx.Dispatch(Groups, 1, 1);
                Wait(ct);
            }
            if (ct.IsCancellationRequested) break;
            var errors = ReadErrors();
            if (errors > 0) onErrors(pass, errors);
            Passes++;
        }
    }

    public void Dispose()
    {
        try { _context?.ClearState(); } catch { /* périphérique perdu */ }
        foreach (var (b, v) in _chunks) { v.Dispose(); b.Dispose(); }
        _chunks.Clear();
        _fence?.Dispose();
        _errorsView?.Dispose();
        _errors?.Dispose();
        _staging?.Dispose();
        _params?.Dispose();
        _fill?.Dispose();
        _verify?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
