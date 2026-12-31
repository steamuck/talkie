using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Talkie.Voices;

/// <summary>
/// Recognises people by the sound of their voice. Half a second is enough to tell the members of a call apart.
/// Voices are only kept in memory and forgotten when Talkie stops.
/// </summary>
public sealed class VoicePrints : IDisposable
{
    const int Window = 400, Hop = 160, Size = 512, Mels = 80, Longest = 2 * 16000;

    static readonly float[] Povey = [.. Enumerable.Range(0, Window).Select(i => MathF.Pow(.5f - .5f * MathF.Cos(2 * MathF.PI * i / (Window - 1)), .85f))];
    static readonly float[][] Filters = MelFilters();
    static readonly Complex[] Roots = [.. Enumerable.Range(0, Size / 2).Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Size))];

    readonly InferenceSession _model;
    readonly bool _borrowed;
    /// <summary>About thirty seconds of somebody's speech count, the newest ones most, so a changed microphone is picked up.</summary>
    const float Memory = 18;
    readonly Dictionary<ulong, Heard> _known = [], _believed = [];

    /// <summary>Compares what was heard.</summary>
    public Likeness Likeness { get; }

    /// <summary>Knows nobody yet, but listens with the same ears.</summary>
    public VoicePrints(VoicePrints other) => (_model, Likeness, _borrowed) = (other._model, other.Likeness, true);

    public VoicePrints(string path)
    {
        using var o = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, EnableCpuMemArena = false };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _model = new InferenceSession(path, o);
        Likeness = new(Path.Combine(Path.GetDirectoryName(path)!, "likeness.bin"));
    }

    public bool Knows(ulong user) => _known.ContainsKey(user) || _believed.ContainsKey(user);

    /// <summary>What this speech says about its speaker. Uses the newest two seconds.</summary>
    /// <param name="found">It had to be taken out of other voices.</param>
    public Heard Hear(ReadOnlySpan<short> pcm, bool found = false) => Likeness.Take(Print(pcm), Math.Min(pcm.Length, Longest) / 16000f, found ? 1 : 0);

    /// <summary>This certainly was that person.</summary>
    public void Learn(ulong user, Heard heard)
    {
        if (_known.TryGetValue(user, out var k)) k.Add(heard); else _known[user] = k = new(heard);
        if (k.Worth > Memory) k.Scale(Memory / k.Worth);
    }

    /// <summary>That was somebody else.</summary>
    public void Unlearn(ulong user, Heard heard)
    {
        if (!_known.TryGetValue(user, out var k)) return;
        if (k.Worth <= heard.Worth * 1.1f) _known.Remove(user); else k.Add(heard, -1);
    }

    /// <summary>What seems to have been said by this person besides what is certain. Replaces what was believed before.</summary>
    public void Believe(ulong user, Heard? heard) { if (heard is { Worth: > .01f }) _believed[user] = heard; else _believed.Remove(user); }

    public void Forget(ulong user) { _known.Remove(user); _believed.Remove(user); }

    /// <summary>What is certain about a voice.</summary>
    public Heard? Certain(ulong user) => _known.GetValueOrDefault(user);

    /// <summary>All that is known about a voice; a copy.</summary>
    public Heard? Of(ulong user)
    {
        var (sure, likely) = (_known.GetValueOrDefault(user), _believed.GetValueOrDefault(user));
        return sure == null ? likely == null ? null : new(likely) : likely == null ? new(sure) : new Heard(sure).Add(likely);
    }

    /// <summary>How somebody sounds, as a unit vector.</summary>
    public float[]? Sound(ulong user)
    {
        if (Of(user) is not { } h) return null;
        var length = MathF.Sqrt(h.Raw.Sum(v => v * v)) + 1e-12f;
        return [.. h.Raw.Select(v => v / length)];
    }

    /// <summary>Everything learned under one name belongs to another.</summary>
    public void Move(ulong from, ulong to)
    {
        if (_known.Remove(from, out var sure)) Learn(to, sure);
        if (_believed.Remove(from, out var likely)) Believe(to, _believed.GetValueOrDefault(to)?.Add(likely) ?? likely);
    }

    /// <summary>One voice rather than two? See <see cref="Talkie.Voices.Likeness.Same"/>. Zero if nothing is known of this one.</summary>
    public float Same(ulong user, Heard heard) => Of(user) is { } own ? Likeness.Same(own, heard) : 0;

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
            Transform(spectrum);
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

    /// <summary>Fourier transform, in place.</summary>
    static void Transform(Complex[] x)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            var bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (var length = 2; length <= Size; length <<= 1)
        {
            int half = length >> 1, step = Size / length;
            for (var i = 0; i < Size; i += length)
                for (var k = 0; k < half; k++)
                {
                    var t = x[i + k + half] * Roots[k * step];
                    x[i + k + half] = x[i + k] - t;
                    x[i + k] += t;
                }
        }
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

    public void Dispose() { if (!_borrowed) _model.Dispose(); }
}
