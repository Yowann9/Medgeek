using System.Diagnostics;
using System.Runtime.InteropServices;
using Medgeek.Core.Logging;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Medgeek.Stress;

/// <summary>Réglages d'un test graphique.</summary>
/// <param name="GridSide">Nombre de cubes = GridSide² (charge géométrique).</param>
/// <param name="Lights">Lumières calculées pour chaque pixel (charge de calcul).</param>
/// <param name="Detail">Boucle de détail supplémentaire par pixel (0 = aucune).</param>
/// <param name="BlurPasses">Passes de flou plein écran (charge de bande passante mémoire).</param>
internal sealed record SceneSettings(string Name, int GridSide, int Lights, int Detail, int BlurPasses);

/// <summary>
/// Benchmark 3D Direct3D 11 : une scène de milliers de cubes animés, éclairés par de nombreuses
/// lumières, rendue hors écran en 2560 × 1440 (HDR, tampon de profondeur, post-traitement), sans
/// synchronisation verticale. Mesure : images entièrement rendues par seconde.
/// Tout est généré par les shaders (pas de fichiers de ressources).
/// </summary>
internal sealed class GraphicsBench : IDisposable
{
    public const int Width = 2560, Height = 1440;
    public const int PreviewWidth = 640, PreviewHeight = 360;

    private const string SceneShader = """
        cbuffer Frame : register(b0)
        {
            float3 camPos; float time;
            float3 target; float aspect;
            float gridSide; float lights; float detail; float pad0;
        };

        struct VSOut
        {
            float4 pos : SV_Position;
            float3 wpos : POSITION0;
            float3 nrm : NORMAL0;
            float3 col : COLOR0;
        };

        static const float3 Corners[36] =
        {
            float3(-1,-1,-1), float3( 1,-1,-1), float3( 1, 1,-1), float3(-1,-1,-1), float3( 1, 1,-1), float3(-1, 1,-1),
            float3(-1,-1, 1), float3( 1, 1, 1), float3( 1,-1, 1), float3(-1,-1, 1), float3(-1, 1, 1), float3( 1, 1, 1),
            float3(-1,-1,-1), float3(-1, 1, 1), float3(-1,-1, 1), float3(-1,-1,-1), float3(-1, 1,-1), float3(-1, 1, 1),
            float3( 1,-1,-1), float3( 1,-1, 1), float3( 1, 1, 1), float3( 1,-1,-1), float3( 1, 1, 1), float3( 1, 1,-1),
            float3(-1, 1,-1), float3( 1, 1,-1), float3( 1, 1, 1), float3(-1, 1,-1), float3( 1, 1, 1), float3(-1, 1, 1),
            float3(-1,-1,-1), float3( 1,-1, 1), float3( 1,-1,-1), float3(-1,-1,-1), float3(-1,-1, 1), float3( 1,-1, 1)
        };
        static const float3 Normals[6] =
        {
            float3(0,0,-1), float3(0,0,1), float3(-1,0,0), float3(1,0,0), float3(0,1,0), float3(0,-1,0)
        };

        VSOut vs(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            uint side = (uint)gridSide;
            float gx = (float)(iid % side) - side * 0.5;
            float gz = (float)(iid / side) - side * 0.5;
            float fx = gx * 2.6, fz = gz * 2.6;
            float h = sin(fx * 0.11 + time * 1.3) * cos(fz * 0.09 + time * 0.9) * 7.0;
            float a = time * 0.8 + iid * 0.37;
            float s = sin(a), c = cos(a);
            float3 p = Corners[vid] * 0.85;
            float3 n = Normals[vid / 6];
            float3 rp = float3(c * p.x + s * p.z, p.y, -s * p.x + c * p.z);
            float3 rn = float3(c * n.x + s * n.z, n.y, -s * n.x + c * n.z);
            float3 wp = rp + float3(fx, h, fz);

            // Caméra : regard vers la cible, perspective 60°
            float3 f = normalize(target - camPos);
            float3 r = normalize(cross(float3(0, 1, 0), f));
            float3 u = cross(f, r);
            float3 v = wp - camPos;
            float3 vc = float3(dot(v, r), dot(v, u), dot(v, f));
            const float t = 1.7320508, zn = 0.5, zf = 1500.0;

            VSOut o;
            o.pos = float4(vc.x * t / aspect, vc.y * t, vc.z * (zf / (zf - zn)) - zn * zf / (zf - zn), vc.z);
            o.wpos = wp;
            o.nrm = rn;
            o.col = 0.55 + 0.45 * cos(float3(0.0, 2.1, 4.2) + iid * 0.013 + h * 0.15);
            return o;
        }

        float hash(float3 p) { return frac(sin(dot(p, float3(12.9898, 78.233, 37.719))) * 43758.5453); }

        float4 ps(VSOut i) : SV_Target
        {
            float3 n = normalize(i.nrm);
            float3 V = normalize(camPos - i.wpos);
            float3 col = i.col * 0.04;
            uint count = (uint)lights;
            [loop]
            for (uint k = 0; k < count; k++)
            {
                float fk = (float)k;
                float3 lp = float3(sin(time * 0.5 + fk * 1.7) * 140, 14 + sin(fk) * 8, cos(time * 0.4 + fk * 2.3) * 140);
                float3 lc = 0.5 + 0.5 * cos(float3(0, 2, 4) + fk);
                float3 L = lp - i.wpos;
                float d2 = dot(L, L);
                L *= rsqrt(d2);
                float diff = saturate(dot(n, L));
                float3 H = normalize(L + V);
                float spec = pow(saturate(dot(n, H)), 48);
                col += (i.col * diff + spec) * lc * (900.0 / (d2 + 1.0));
            }
            // Détail procédural (bruit) : charge de calcul supplémentaire par pixel
            uint iters = (uint)detail;
            float noise = 0, amp = 0.5;
            float3 q = i.wpos * 0.7;
            [loop]
            for (uint d = 0; d < iters; d++)
            {
                noise += hash(floor(q)) * amp;
                q *= 2.03; amp *= 0.5;
            }
            col *= 0.85 + 0.3 * noise;
            float dist = length(camPos - i.wpos);
            col = lerp(col, float3(0.015, 0.025, 0.05), saturate(dist / 900.0));
            return float4(col, 1);
        }
        """;

    private const string PostShader = """
        Texture2D<float4> src : register(t0);
        cbuffer Post : register(b0)
        {
            float srcW; float srcH; float dstW; float dstH;
            float horizontal; float bgr; float pad0; float pad1;
        };

        float4 vs(uint id : SV_VertexID) : SV_Position
        {
            float2 uv = float2((id << 1) & 2, id & 2);
            return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        // Flou séparable 13 échantillons (lumière diffuse autour des zones vives)
        float4 blur(float4 pos : SV_Position) : SV_Target
        {
            int2 c = int2(pos.xy);
            int2 dir = horizontal > 0.5 ? int2(1, 0) : int2(0, 1);
            float3 acc = 0;
            float wsum = 0;
            [unroll]
            for (int k = -6; k <= 6; k++)
            {
                float w = exp(-k * k / 18.0);
                int2 p = clamp(c + dir * k * 2, int2(0, 0), int2((int)srcW - 1, (int)srcH - 1));
                acc += src.Load(int3(p, 0)).rgb * w;
                wsum += w;
            }
            return float4(acc / wsum, 1);
        }

        // Tons HDR → écran, avec mise à l'échelle (aperçu)
        float4 tonemap(float4 pos : SV_Position) : SV_Target
        {
            int2 c = int2(pos.xy * float2(srcW / dstW, srcH / dstH));
            float3 x = src.Load(int3(c, 0)).rgb;
            x = x / (1.0 + x);
            x = pow(saturate(x), 1.0 / 2.2);
            return bgr > 0.5 ? float4(x.b, x.g, x.r, 1) : float4(x, 1);
        }
        """;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _ctx;
    private ID3D11VertexShader? _sceneVs, _postVs;
    private ID3D11PixelShader? _scenePs, _blurPs, _tonePs;
    private ID3D11Buffer? _frameCb, _postCb;
    private ID3D11RasterizerState? _raster;
    private ID3D11Texture2D? _hdrA, _hdrB, _depth, _ldr, _preview, _staging;
    private ID3D11RenderTargetView? _hdrARtv, _hdrBRtv, _ldrRtv, _previewRtv;
    private ID3D11ShaderResourceView? _hdrASrv, _hdrBSrv;
    private ID3D11DepthStencilView? _dsv;
    private readonly Queue<ID3D11Query> _inFlight = new();
    private readonly Stack<ID3D11Query> _freeQueries = new();

    public string AdapterName { get; private set; } = "";

    public void Initialize()
    {
        var (device, context, name, _) = GpuStress.CreateBestDevice();
        _device = device;
        _ctx = context;
        AdapterName = name;

        var sceneVs = Compiler.Compile(SceneShader, "vs", "medgeek-scene.hlsl", "vs_5_0", ShaderFlags.OptimizationLevel3);
        var scenePs = Compiler.Compile(SceneShader, "ps", "medgeek-scene.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3);
        var postVs = Compiler.Compile(PostShader, "vs", "medgeek-post.hlsl", "vs_5_0", ShaderFlags.OptimizationLevel3);
        var blurPs = Compiler.Compile(PostShader, "blur", "medgeek-post.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3);
        var tonePs = Compiler.Compile(PostShader, "tonemap", "medgeek-post.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3);
        _sceneVs = _device.CreateVertexShader(sceneVs.Span);
        _scenePs = _device.CreatePixelShader(scenePs.Span);
        _postVs = _device.CreateVertexShader(postVs.Span);
        _blurPs = _device.CreatePixelShader(blurPs.Span);
        _tonePs = _device.CreatePixelShader(tonePs.Span);

        _frameCb = _device.CreateBuffer(new BufferDescription { ByteWidth = 48, BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Default });
        _postCb = _device.CreateBuffer(new BufferDescription { ByteWidth = 32, BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Default });
        _raster = _device.CreateRasterizerState(RasterizerDescription.CullNone);

        _hdrA = Texture(Width, Height, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource);
        _hdrB = Texture(Width, Height, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource);
        _ldr = Texture(Width, Height, Format.R8G8B8A8_UNorm, BindFlags.RenderTarget);
        _preview = Texture(PreviewWidth, PreviewHeight, Format.R8G8B8A8_UNorm, BindFlags.RenderTarget);
        _depth = Texture(Width, Height, Format.D32_Float, BindFlags.DepthStencil);
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = PreviewWidth, Height = PreviewHeight, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        _hdrARtv = _device.CreateRenderTargetView(_hdrA);
        _hdrBRtv = _device.CreateRenderTargetView(_hdrB);
        _ldrRtv = _device.CreateRenderTargetView(_ldr);
        _previewRtv = _device.CreateRenderTargetView(_preview);
        _hdrASrv = _device.CreateShaderResourceView(_hdrA);
        _hdrBSrv = _device.CreateShaderResourceView(_hdrB);
        _dsv = _device.CreateDepthStencilView(_depth);
        AppLog.Info($"Benchmark graphique : {AdapterName}");
    }

    private ID3D11Texture2D Texture(int w, int h, Format format, BindFlags bind) => _device!.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = format,
        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = bind,
    });

    private void SetFrame(SceneSettings s, float time)
    {
        // Caméra : tour lent de la scène, en surplomb
        var radius = MathF.Min(s.GridSide * 1.6f + 40, 420f); // caméra dans la scène : le reste est quand même traité (charge géométrique)
        Span<float> cb =
        [
            MathF.Sin(time * 0.15f) * radius, 45 + 15 * MathF.Sin(time * 0.2f), MathF.Cos(time * 0.15f) * radius, time,
            0, 0, 0, (float)Width / Height,
            s.GridSide, s.Lights, s.Detail, 0,
        ];
        _ctx!.UpdateSubresource(cb, _frameCb!);
    }

    private void SetPost(float srcW, float srcH, float dstW, float dstH, bool horizontal, bool bgr)
    {
        Span<float> cb = [srcW, srcH, dstW, dstH, horizontal ? 1 : 0, bgr ? 1 : 0, 0, 0];
        _ctx!.UpdateSubresource(cb, _postCb!);
    }

    private void RenderFrame(SceneSettings s, float time)
    {
        var ctx = _ctx!;
        // 1. Scène HDR
        SetFrame(s, time);
        ctx.OMSetRenderTargets(_hdrARtv!, _dsv);
        ctx.ClearRenderTargetView(_hdrARtv!, new Color4(0.015f, 0.025f, 0.05f, 1));
        ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1.0f, 0);
        ctx.RSSetViewport(0, 0, Width, Height);
        ctx.RSSetState(_raster);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_sceneVs);
        ctx.PSSetShader(_scenePs);
        ctx.VSSetConstantBuffer(0, _frameCb);
        ctx.PSSetConstantBuffer(0, _frameCb);
        ctx.DrawInstanced(36, (uint)(s.GridSide * s.GridSide), 0, 0);

        // 2. Flou plein écran (aller-retour entre les deux textures HDR)
        ctx.VSSetShader(_postVs);
        ctx.PSSetConstantBuffer(0, _postCb);
        var src = _hdrASrv!;
        for (int p = 0; p < s.BlurPasses; p++)
        {
            var toB = p % 2 == 0;
            SetPost(Width, Height, Width, Height, toB, false);
            ctx.OMSetRenderTargets(toB ? _hdrBRtv! : _hdrARtv!, null);
            ctx.PSSetShader(_blurPs);
            ctx.PSSetShaderResource(0, toB ? _hdrASrv! : _hdrBSrv!);
            ctx.Draw(3, 0);
            src = toB ? _hdrBSrv! : _hdrASrv!;
        }

        // 3. Tons → image finale 1440p
        SetPost(Width, Height, Width, Height, false, false);
        ctx.OMSetRenderTargets(_ldrRtv!, null);
        ctx.PSSetShader(_tonePs);
        ctx.PSSetShaderResource(0, src);
        ctx.Draw(3, 0);
        _lastSrc = src;
    }

    private ID3D11ShaderResourceView? _lastSrc;

    /// <summary>Copie réduite de la dernière image (BGRA 640 × 360) pour l'aperçu en direct.</summary>
    private byte[] Preview()
    {
        var ctx = _ctx!;
        SetPost(Width, Height, PreviewWidth, PreviewHeight, false, true);
        ctx.OMSetRenderTargets(_previewRtv!, null);
        ctx.RSSetViewport(0, 0, PreviewWidth, PreviewHeight);
        ctx.VSSetShader(_postVs);
        ctx.PSSetShader(_tonePs);
        ctx.PSSetShaderResource(0, _lastSrc!);
        ctx.Draw(3, 0);
        ctx.CopyResource(_staging!, _preview!);
        var mapped = ctx.Map(_staging!, 0, MapMode.Read);
        var bytes = new byte[PreviewWidth * PreviewHeight * 4];
        try
        {
            for (int y = 0; y < PreviewHeight; y++)
                Marshal.Copy(mapped.DataPointer + (nint)(y * (long)mapped.RowPitch), bytes, y * PreviewWidth * 4, PreviewWidth * 4);
        }
        finally { ctx.Unmap(_staging!, 0); }
        return bytes;
    }

    /// <summary>Au plus 2 images en cours sur la carte : mesure honnête sans file d'attente infinie.</summary>
    private void Fence()
    {
        var ctx = _ctx!;
        var q = _freeQueries.Count > 0 ? _freeQueries.Pop() : _device!.CreateQuery(new QueryDescription(QueryType.Event));
        ctx.End(q);
        _inFlight.Enqueue(q);
        ctx.Flush();
        while (_inFlight.Count > 2) WaitOldest();
    }

    private void WaitOldest()
    {
        var q = _inFlight.Dequeue();
        var sw = Stopwatch.StartNew();
        while (!_ctx!.IsDataAvailable(q))
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("La carte graphique ne répond plus (pilote bloqué ?).");
            Thread.Sleep(0);
        }
        _freeQueries.Push(q);
    }

    /// <summary>
    /// Échauffement puis mesure. <paramref name="onPreview"/> reçoit ~4 images par seconde ;
    /// <paramref name="onProgress"/> (secondes écoulées, i/s courant).
    /// </summary>
    public (int Frames, double Seconds) Run(SceneSettings s, TimeSpan warmup, TimeSpan duration, CancellationToken ct,
        Action<byte[]>? onPreview, Action<double, double>? onProgress)
    {
        var clock = Stopwatch.StartNew();
        var lastPreview = TimeSpan.Zero;
        // Échauffement : la carte monte en fréquence, les caches se remplissent
        while (clock.Elapsed < warmup)
        {
            ct.ThrowIfCancellationRequested();
            RenderFrame(s, (float)clock.Elapsed.TotalSeconds);
            Fence();
        }
        while (_inFlight.Count > 0) WaitOldest();

        int frames = 0;
        var measure = Stopwatch.StartNew();
        var window = Stopwatch.StartNew();
        int windowFrames = 0;
        while (measure.Elapsed < duration)
        {
            ct.ThrowIfCancellationRequested();
            RenderFrame(s, (float)clock.Elapsed.TotalSeconds);
            Fence();
            frames++;
            windowFrames++;
            if (onPreview is not null && clock.Elapsed - lastPreview > TimeSpan.FromMilliseconds(250))
            {
                lastPreview = clock.Elapsed;
                onPreview(Preview());
            }
            if (window.Elapsed > TimeSpan.FromMilliseconds(500))
            {
                onProgress?.Invoke(measure.Elapsed.TotalSeconds, windowFrames / window.Elapsed.TotalSeconds);
                window.Restart();
                windowFrames = 0;
            }
        }
        while (_inFlight.Count > 0) WaitOldest();
        return (frames, measure.Elapsed.TotalSeconds);
    }

    public void Dispose()
    {
        try { _ctx?.ClearState(); } catch { /* périphérique perdu */ }
        foreach (var q in _inFlight.Concat(_freeQueries)) q.Dispose();
        foreach (IDisposable? d in new IDisposable?[]
                 {
                     _hdrARtv, _hdrBRtv, _ldrRtv, _previewRtv, _hdrASrv, _hdrBSrv, _dsv, _hdrA, _hdrB, _depth, _ldr, _preview, _staging,
                     _frameCb, _postCb, _raster, _sceneVs, _postVs, _scenePs, _blurPs, _tonePs, _ctx, _device,
                 })
            d?.Dispose();
    }
}
