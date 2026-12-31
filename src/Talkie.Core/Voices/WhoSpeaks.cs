using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Talkie.Voices;

/// <summary>
/// Listens all the time and tells, every 20 ms, how many people talk: nobody, one or several. It remembers what came
/// before and knows nothing of what follows, so its answer is about the sound of <see cref="Late"/> steps ago.
/// </summary>
sealed unsafe class WhoSpeaks : IEars
{
    public const int Step = 320, Late = 8;
    const int Window = 400, Hop = 160, Size = 512, Mels = 80;

    static readonly float[] Shape = [.. Enumerable.Range(0, Window).Select(i => (float)Math.Pow(.5 - .5 * Math.Cos(2 * Math.PI * i / (Window - 1)), .85))];
    static readonly Dense Cosines = Turn(false), Sines = Turn(true);
    static readonly Dense Bands = new(Size / 2 + 1, Mels, MelWeight, null);

    readonly Dense _into, _count1, _count2;
    readonly Layer[] _layers;
    readonly Room _countFactor, _countOffset, _memory, _features = new(Mels * 2), _x = new(4096), _y = new(4096), _work = new(8192);
    readonly float[] _before = new float[Window - Hop + Step];

    public WhoSpeaks(string path)
    {
        var w = new Weights(path);
        Dense Full(string name) => new(w[name + ".weight"], w.Shape(name + ".weight")[1], w.Shape(name + ".weight")[0], w[name + ".bias"]);
        _into = Full("into");
        List<Layer> layers = [];
        for (var i = 0; w.Has($"rnn.weight_ih_l{i}"); i++) layers.Add(new(w, "rnn", i));
        _layers = [.. layers];
        (_count1, _count2, _countFactor, _countOffset) = (Full("count.1"), Full("count.3"), new(w["count.0.weight"]), new(w["count.0.bias"]));
        _memory = new(_layers.Sum(l => 2 * l.Width));
    }

    /// <summary>Has learned the same, but remembers nothing yet.</summary>
    public WhoSpeaks(WhoSpeaks other)
    {
        (_into, _layers, _count1, _count2, _countFactor, _countOffset) = (other._into, other._layers, other._count1, other._count2, other._countFactor, other._countOffset);
        _memory = new(_layers.Sum(l => 2 * l.Width));
    }

    /// <summary>The next 20 ms, 320 samples between -1 and 1.</summary>
    public (float None, float More) Hear(ReadOnlySpan<float> sound)
    {
        sound.CopyTo(_before.AsSpan(Window - Hop));
        Picture();
        float* x = _x.At, y = _y.At, memory = _memory.At, work = _work.At;
        _into.Run(_features.At, 2 * Mels, 1, x, _into.Width);
        foreach (var l in _layers)
        {
            l.Run(x, memory, work);
            Buffer.MemoryCopy(memory, x, l.Width * 4L, l.Width * 4L);
            memory += 2 * l.Width;
        }
        var width = _layers[^1].Width;
        Buffer.MemoryCopy(x, y, width * 4L, width * 4L);
        Loops.Level(y, 1, width, width, 0, _countFactor.At, _countOffset.At, false);
        _count1.Run(y, width, 1, work, _count1.Width);
        for (var i = 0; i < _count1.Outs; i++) work[i] = Splitter.Gelu(work[i]);
        _count2.Run(work, _count1.Outs, 1, y, _count2.Width);
        // Nobody, one, several.
        float most = Math.Max(y[0], Math.Max(y[1], y[2])), a = MathF.Exp(y[0] - most), b = MathF.Exp(y[1] - most), c = MathF.Exp(y[2] - most), all = a + b + c;
        return (a / all, c / all);
    }

    /// <summary>Two spectra, ten milliseconds apart.</summary>
    void Picture()
    {
        var work = _work.At;
        float* even = work, odd = even + Size / 2 + 8, re = odd + Size / 2 + 8, im = re + Cosines.Width, power = im + Sines.Width, mel = power + Size / 2 + 8;
        for (var part = 0; part < 2; part++)
        {
            var at = _before.AsSpan(part * Hop, Window);
            var mean = 0f;
            foreach (var v in at) mean += v;
            mean /= Window;
            // Folded, so that half the work remains: sample i and its mirror 512 - i.
            for (var i = 0; i <= Size / 2; i++) even[i] = odd[i] = 0;
            var before = 0f;
            for (var i = 0; i < Window; i++)
            {
                var v = at[i] - mean;
                var s = (i == 0 ? v * .03f : v - .97f * before) * Shape[i];
                before = v;
                if (i <= Size / 2) { even[i] += s; if (i > 0 && i < Size / 2) odd[i] += s; }
                else { even[Size - i] += s; odd[Size - i] -= s; }
            }
            Cosines.Run(even, Size / 2 + 1, 1, re, Cosines.Width);
            Sines.Run(odd, Size / 2 + 1, 1, im, Sines.Width);
            for (var i = 0; i <= Size / 2; i++) power[i] = re[i] * re[i] + im[i] * im[i];
            Bands.Run(power, Size / 2 + 1, 1, mel, Bands.Width);
            for (var i = 0; i < Mels; i++) _features.At[part * Mels + i] = (MathF.Log(MathF.Max(mel[i], 1.1920929e-07f)) + 8) / 5;
        }
        _before.AsSpan(Step).CopyTo(_before);
    }

    /// <summary>After a long silence what was before no longer matters.</summary>
    public void Forget()
    {
        new Span<float>(_memory.At, _memory.Length).Clear();
        Array.Clear(_before);
    }

    static Dense Turn(bool sine) => new(Size / 2 + 1, Size / 2 + 1, (k, i) => (float)(sine ? -Math.Sin(2 * Math.PI * k * i / Size) : Math.Cos(2 * Math.PI * k * i / Size)), null);

    static float MelWeight(int band, int line)
    {
        static double Mel(double f) => 1127 * Math.Log(1 + f / 700);
        if (line == Size / 2) return 0;
        double low = Mel(20), step = (Mel(8000) - low) / (Mels + 1), at = (Mel(line * 16000.0 / Size) - low) / step - band;
        return (float)Math.Max(0, Math.Min(at, 2 - at));
    }

    public void Dispose()
    {
        foreach (var r in (Room[])[_memory, _features, _x, _y, _work]) r.Dispose();
    }

    /// <summary>A layer that remembers: long short-term memory.</summary>
    sealed class Layer
    {
        readonly Dense _all;
        public int Width { get; }
        public int Ins => _all.Ins - Width;

        public Layer(Weights w, string name, int index)
        {
            float[] x = w[$"{name}.weight_ih_l{index}"], h = w[$"{name}.weight_hh_l{index}"], bx = w[$"{name}.bias_ih_l{index}"], bh = w[$"{name}.bias_hh_l{index}"];
            Width = bx.Length / 4;
            var ins = x.Length / bx.Length;
            _all = new(ins + Width, bx.Length, (o, i) => i < ins ? x[o * ins + i] : h[o * Width + i - ins], [.. bx.Zip(bh, (a, b) => a + b)]);
        }

        /// <param name="memory">What was said last, then what is remembered. Both are renewed.</param>
        /// <param name="work">Room for the input, the memory and the four gates.</param>
        public void Run(float* x, float* memory, float* work)
        {
            int n = Width, ins = Ins;
            var gates = work + (ins + n + 15) / 16 * 16;
            Buffer.MemoryCopy(x, work, ins * 4L, ins * 4L);
            Buffer.MemoryCopy(memory, work + ins, n * 4L, n * 4L);
            _all.Run(work, ins + n, 1, gates, _all.Width);
            Loops.Sigmoid(gates, 2 * n);
            Loops.Sigmoid(gates + 3 * n, n);
            float* keep = gates + n, now = gates + 2 * n, say = gates + 3 * n, cell = memory + n;
            for (var i = 0; i < n; i += 8)
            {
                var c = Fma.MultiplyAdd(Avx.LoadVector256(keep + i), Avx.LoadVector256(cell + i), Avx.Multiply(Avx.LoadVector256(gates + i), Tanh(Avx.LoadVector256(now + i))));
                Avx.Store(cell + i, c);
                Avx.Store(memory + i, Avx.Multiply(Avx.LoadVector256(say + i), Tanh(c)));
            }
        }

        static Vector256<float> Tanh(Vector256<float> x)
        {
            var e = Vector256.Exp(Avx.Multiply(Vector256.Create(-2f), Avx.And(x, Vector256.Create(0x7FFFFFFF).AsSingle())));
            var t = Avx.Divide(Avx.Subtract(Vector256<float>.One, e), Avx.Add(Vector256<float>.One, e));
            return Avx.Or(t, Avx.And(x, Vector256.Create(unchecked((int)0x80000000)).AsSingle()));
        }
    }
}
