using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Talkie.Discord;

/// <summary>
/// Recognises people by the sound of their voice. Half a second is enough to tell the members of a call apart.
/// Voices are only kept in memory and forgotten when Talkie stops.
/// </summary>
public sealed class VoicePrints : IDisposable
{
    const int Window = 400, Hop = 160, Size = 512, Mels = 80, Longest = 2 * 16000;

    static readonly float[] Povey = [.. Enumerable.Range(0, Window).Select(i => MathF.Pow(.5f - .5f * MathF.Cos(2 * MathF.PI * i / (Window - 1)), .85f))];
    static readonly float[][] Filters = MelFilters();

    readonly InferenceSession _model;
    readonly Dictionary<ulong, (float[] Sum, int Count)> _known = [];

    public VoicePrints(string path)
    {
        using var o = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, EnableCpuMemArena = false };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _model = new InferenceSession(path, o);
    }

    public bool Knows(ulong user) => _known.ContainsKey(user);

    public void Learn(ulong user, float[] print)
    {
        // Recent samples count more, so a changed microphone is picked up.
        var (sum, count) = _known.TryGetValue(user, out var old) ? old : (new float[print.Length], 0);
        var keep = count >= 12 ? .92f : 1f;
        for (var i = 0; i < print.Length; i++) sum[i] = sum[i] * keep + print[i];
        _known[user] = (sum, count + 1);
    }

    /// <summary>Everything learned under one name belongs to another.</summary>
    public void Move(ulong from, ulong to)
    {
        if (!_known.Remove(from, out var f)) return;
        if (_known.TryGetValue(to, out var t)) for (var i = 0; i < f.Sum.Length; i++) f.Sum[i] += t.Sum[i];
        _known[to] = (f.Sum, f.Count + t.Count);
    }

    public float Score(ulong user, float[] print)
    {
        if (!_known.TryGetValue(user, out var k)) return -1;
        float dot = 0, norm = 0;
        for (var i = 0; i < print.Length; i++) { dot += k.Sum[i] * print[i]; norm += k.Sum[i] * k.Sum[i]; }
        return dot / MathF.Sqrt(norm + 1e-12f);
    }

    /// <summary>How alike everything learned about two people sounds.</summary>
    public float Alike(ulong a, ulong b)
    {
        if (!_known.TryGetValue(b, out var other)) return -1;
        var length = MathF.Sqrt(other.Sum.Sum(v => v * v)) + 1e-12f;
        return Score(a, [.. other.Sum.Select(v => v / length)]);
    }

    /// <summary>Unit vector for at least 100 ms of speech at 16 kHz. Uses the newest two seconds.</summary>
    public float[] Print(ReadOnlySpan<short> pcm)
    {
        if (pcm.Length > Longest) pcm = pcm[^Longest..];
        var frames = 1 + (pcm.Length - Window) / Hop;
        var features = new DenseTensor<float>([1, frames, Mels]);
        var spectrum = new Complex[Size];
        var mean = new float[Mels];
        for (var t = 0; t < frames; t++)
        {
            var part = pcm.Slice(t * Hop, Window);
            float offset = 0;
            foreach (var s in part) offset += s;
            offset /= Window;
            Array.Clear(spectrum);
            var before = (part[0] - offset) / 32768f;
            for (var i = 0; i < Window; i++)
            {
                var x = (part[i] - offset) / 32768f;
                spectrum[i] = (x - .97f * before) * Povey[i];
                before = x;
            }
            Fourier.Transform(spectrum, false);
            for (var m = 0; m < Mels; m++)
            {
                var filter = Filters[m];
                double e = 0;
                for (var k = 0; k < filter.Length; k++) if (filter[k] > 0) e += filter[k] * (spectrum[k].Real * spectrum[k].Real + spectrum[k].Imaginary * spectrum[k].Imaginary);
                var v = MathF.Log(MathF.Max((float)e, 1.1920929e-07f));
                features[0, t, m] = v;
                mean[m] += v / frames;
            }
        }
        for (var t = 0; t < frames; t++) for (var m = 0; m < Mels; m++) features[0, t, m] -= mean[m];
        using var result = _model.Run([NamedOnnxValue.CreateFromTensor("x", features)]);
        var print = result[0].AsEnumerable<float>().ToArray();
        var length = MathF.Sqrt(print.Sum(v => v * v)) + 1e-12f;
        for (var i = 0; i < print.Length; i++) print[i] /= length;
        return print;
    }

    static float[][] MelFilters()
    {
        static double Mel(double f) => 1127 * Math.Log(1 + f / 700);
        double low = Mel(20), step = (Mel(8000) - low) / (Mels + 1);
        return [.. Enumerable.Range(0, Mels).Select(m =>
        {
            var row = new float[Size / 2];
            for (var k = 0; k < row.Length; k++)
            {
                var at = (Mel(k * 16000.0 / Size) - low) / step - m;
                row[k] = (float)Math.Max(0, Math.Min(at, 2 - at));
            }
            return row;
        })];
    }

    public void Dispose() => _model.Dispose();
}
