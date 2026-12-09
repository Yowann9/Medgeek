using System.Diagnostics;
using System.Numerics;

namespace Medgeek.Stress;

/// <summary>
/// Test processeur du benchmark : simulation physique de 2 millions de particules attirées par
/// 16 masses en mouvement, répartie sur tous les cœurs, en calcul vectoriel. Une « image » =
/// une étape de simulation complète (tous les cœurs se synchronisent à chaque étape, comme un
/// moteur de jeu). Mesure : étapes par seconde.
/// </summary>
internal sealed class CpuBench
{
    public const int Particles = 2_000_000;
    private const int Attractors = 160;

    private readonly float[] _px = new float[Particles], _py = new float[Particles], _pz = new float[Particles];
    private readonly float[] _vx = new float[Particles], _vy = new float[Particles], _vz = new float[Particles];

    public CpuBench()
    {
        var rnd = new Random(58);
        for (int i = 0; i < Particles; i++)
        {
            _px[i] = (float)(rnd.NextDouble() * 200 - 100);
            _py[i] = (float)(rnd.NextDouble() * 200 - 100);
            _pz[i] = (float)(rnd.NextDouble() * 200 - 100);
        }
    }

    private void Step(float t, int start, int end)
    {
        Span<float> ax = stackalloc float[Attractors], ay = stackalloc float[Attractors], az = stackalloc float[Attractors];
        for (int k = 0; k < Attractors; k++)
        {
            ax[k] = MathF.Sin(t * 0.7f + k * 1.3f) * 60;
            ay[k] = MathF.Cos(t * 0.5f + k * 2.1f) * 60;
            az[k] = MathF.Sin(t * 0.3f + k * 0.7f) * 60;
        }
        var n = Vector<float>.Count;
        var dt = new Vector<float>(0.016f);
        var damp = new Vector<float>(0.995f);
        var soft = new Vector<float>(4.0f);
        var g = new Vector<float>(40.0f);
        var lim = new Vector<float>(100.0f);
        int i = start;
        for (; i + n <= end; i += n)
        {
            var x = new Vector<float>(_px, i); var y = new Vector<float>(_py, i); var z = new Vector<float>(_pz, i);
            var vx = new Vector<float>(_vx, i); var vy = new Vector<float>(_vy, i); var vz = new Vector<float>(_vz, i);
            for (int k = 0; k < Attractors; k++)
            {
                var dx = new Vector<float>(ax[k]) - x;
                var dy = new Vector<float>(ay[k]) - y;
                var dz = new Vector<float>(az[k]) - z;
                var d2 = dx * dx + dy * dy + dz * dz + soft;
                var inv = g / (d2 * Vector.SquareRoot(d2));
                vx += dx * inv * dt; vy += dy * inv * dt; vz += dz * inv * dt;
            }
            vx *= damp; vy *= damp; vz *= damp;
            x += vx * dt; y += vy * dt; z += vz * dt;
            // Rebond sur les parois du cube
            x = Vector.Min(Vector.Max(x, -lim), lim);
            y = Vector.Min(Vector.Max(y, -lim), lim);
            z = Vector.Min(Vector.Max(z, -lim), lim);
            x.CopyTo(_px, i); y.CopyTo(_py, i); z.CopyTo(_pz, i);
            vx.CopyTo(_vx, i); vy.CopyTo(_vy, i); vz.CopyTo(_vz, i);
        }
    }

    /// <summary>Échauffement puis mesure ; renvoie (étapes, secondes).</summary>
    public (int Frames, double Seconds) Run(TimeSpan warmup, TimeSpan duration, CancellationToken ct, Action<double, double>? onProgress)
    {
        var threads = Environment.ProcessorCount;
        var chunk = (Particles / threads + Vector<float>.Count - 1) / Vector<float>.Count * Vector<float>.Count;
        var options = new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct };
        var clock = Stopwatch.StartNew();

        void OneStep()
        {
            var t = (float)clock.Elapsed.TotalSeconds;
            Parallel.For(0, threads, options, w =>
            {
                var start = w * chunk;
                var end = Math.Min(Particles, start + chunk);
                if (start < end) Step(t, start, end);
            });
        }

        while (clock.Elapsed < warmup) { ct.ThrowIfCancellationRequested(); OneStep(); }

        int frames = 0, windowFrames = 0;
        var measure = Stopwatch.StartNew();
        var window = Stopwatch.StartNew();
        while (measure.Elapsed < duration)
        {
            ct.ThrowIfCancellationRequested();
            OneStep();
            frames++;
            windowFrames++;
            if (window.Elapsed > TimeSpan.FromMilliseconds(500))
            {
                onProgress?.Invoke(measure.Elapsed.TotalSeconds, windowFrames / window.Elapsed.TotalSeconds);
                window.Restart();
                windowFrames = 0;
            }
        }
        return (frames, measure.Elapsed.TotalSeconds);
    }
}
