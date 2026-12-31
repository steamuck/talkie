using System.Runtime.Intrinsics.X86;

namespace Talkie.Voices;

/// <summary>What is known about one of the two voices to be told apart.</summary>
enum Whose
{
    /// <summary>Its sound is known.</summary>
    Known,
    /// <summary>Nobody knows it yet.</summary>
    Unknown,
    /// <summary>Everybody else.</summary>
    Others,
}

/// <param name="Print">The sound of the voice, when it is known.</param>
/// <param name="Signs">For every 10 ms whether somebody says that this person is talking; null when nobody does.</param>
readonly record struct Guide(Whose Whose, float[]? Print = null, bool[]? Signs = null);

/// <summary>
/// Takes two voices that talk at the same time apart. The network grew out of TIGER (Tsinghua University, Apache 2.0) and
/// was taught to follow the sound of a voice and the signs of a call.
/// </summary>
sealed unsafe class Splitter : ISplitter
{
    public const int Hop = 160, Size = 640;
    const int Lines = Size / 2 + 1, Levels = 5, Heads = 4;

    /// <summary>The processor has what the loops need.</summary>
    public static bool Works => Avx2.IsSupported && Fma.IsSupported;

    readonly int _n, _c, _bands;
    readonly int[] _widths, _from;
    readonly Dense[] _into, _past, _values, _gates, _noises;
    readonly float[][] _intoScale, _intoOffset;
    readonly Room _mark;
    readonly float[] _maskSlopes;
    readonly Path _across, _along;
    readonly Room _joinFactor, _joinOffset;
    readonly float _joinSlope;
    readonly Dense _voice1, _voice2;
    readonly float[] _kinds, _signs, _signOffset;
    readonly Waves _waves = new();
    readonly Crew _crew;
    readonly Desk[] _desks;
    readonly Room _picture = new(), _points = new(), _x = new(), _y = new(), _turned = new(), _lead = new(), _masks = new(), _pastA = new(), _pastB = new();

    readonly int _times, _few;
    /// <summary>Fewer rounds through the network: a little less exact, but much quicker.</summary>
    public bool Few { get; set; }
    public int Times => Few ? _few : _times;

    public Splitter(string path, int threads, ThreadPriority priority = ThreadPriority.BelowNormal)
    {
        var w = new Weights(path);
        _n = w["separator.concat_block.0.bias"].Length;
        _c = w["separator.freq_path.0.proj_1x1.conv.bias"].Length;
        var times = w.Has("times") ? w["times"] : [4];
        (_times, _few) = ((int)times[0], (int)times[^1]);
        List<int> widths = [];
        for (var i = 0; w.Has($"BN.{i}.0.bias"); i++) widths.Add(w[$"BN.{i}.0.bias"].Length / 2);
        _widths = [.. widths];
        _bands = widths.Count;
        _from = new int[_bands];
        for (var i = 1; i < _bands; i++) _from[i] = _from[i - 1] + _widths[i - 1];
        _into = [.. Enumerable.Range(0, _bands).Select(i => new Dense(w[$"BN.{i}.1.weight"], 2 * _widths[i], _n, w[$"BN.{i}.1.bias"]))];
        _intoScale = [.. Enumerable.Range(0, _bands).Select(i => w[$"BN.{i}.0.weight"])];
        _intoOffset = [.. Enumerable.Range(0, _bands).Select(i => w[$"BN.{i}.0.bias"])];
        _past = [.. Enumerable.Range(0, _bands).Select(i => new Dense(w[$"past.{i}.weight"], 4 * _widths[i], _n, null))];
        _mark = new(w["mark"]);
        // One half of the channels gives the values of both masks, the other how far their gates are open.
        Dense Half(int i, int half)
        {
            float[] all = w[$"mask.{i}.1.weight"], bias = w[$"mask.{i}.1.bias"];
            int outs = 4 * _widths[i], ins = _n / 2;
            return new(ins, outs, (o, k) => all[(half * outs + o) * ins + k], bias[(half * outs)..((half + 1) * outs)]);
        }
        _values = [.. Enumerable.Range(0, _bands).Select(i => Half(i, 0))];
        _gates = [.. Enumerable.Range(0, _bands).Select(i => Half(i, 1))];
        _maskSlopes = [.. Enumerable.Range(0, _bands).Select(i => w[$"mask.{i}.0.weight"][0])];
        _noises = [.. Enumerable.Range(0, _bands).Select(i => new Dense(w[$"noise.{i}.weight"], _n, 2 * _widths[i], w[$"noise.{i}.bias"]))];
        _across = new(w, "separator.freq_path.", _n, _c);
        _along = new(w, "separator.frame_path.", _n, _c);
        _joinFactor = new(w["separator.concat_block.0.weight"]);
        _joinOffset = new(w["separator.concat_block.0.bias"]);
        _joinSlope = w["separator.concat_block.1.weight"][0];
        _voice1 = new(w["voice.0.weight"], w.Shape("voice.0.weight")[1], w.Shape("voice.0.weight")[0], w["voice.0.bias"]);
        _voice2 = new(w["voice.2.weight"], w.Shape("voice.2.weight")[1], w.Shape("voice.2.weight")[0], w["voice.2.bias"]);
        (_kinds, _signs, _signOffset) = (w["kind"], w["sign.weight"], w["sign.bias"]);
        _crew = new(threads, priority);
        _desks = [.. Enumerable.Range(0, _crew.Size).Select(_ => new Desk())];
    }

    /// <summary>
    /// Both voices of a piece of sound. Its length is a multiple of 160 samples less 160, so that the network sees a
    /// multiple of 16 moments; other lengths work, but the network sees some silence at the end.
    /// </summary>
    /// <param name="known">
    /// How many samples were taken apart before: so far <paramref name="a"/> and <paramref name="b"/> already hold both
    /// voices, and the network goes on from there.
    /// </param>
    public void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known) => Run(mix, first, second, a, b, known, 0);

    /// <param name="times">Rounds through the network; 0 = as many as it was taught with, or <see cref="Few"/> of them.</param>
    public void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known, int times)
    {
        int moments = mix.Length / Hop + 1, t = (moments + 15) / 16 * 16, n = _n, bands = _bands;
        var picture = _picture.Need(t * Lines * 2);
        new Span<float>(picture, t * Lines * 2).Clear();
        _waves.Into(mix, picture, moments, _crew);
        // Moments whose whole window lies in what is known.
        var told = known < Size / 2 ? 0 : (known - Size / 2) / Hop + 1;
        float* pastA = _pastA.Need((told + 2) * 2 * Lines), pastB = _pastB.Need((told + 2) * 2 * Lines);
        if (told > 0) { _waves.Into(a[..known], pastA, told, _crew); _waves.Into(b[..known], pastB, told, _crew); }
        Lead(first, second, t);

        // Every band becomes one point of n channels for every moment.
        var points = _points.Need(t * bands * n);
        _crew.Run(bands, (i, hand) =>
        {
            int w = _widths[i], from = _from[i];
            var part = _desks[hand].A.Need(t * 2 * w);
            double sum = 0, squares = 0;
            for (var m = 0; m < t; m++)
                for (var k = 0; k < 2 * w; k++)
                {
                    var v = part[m * 2 * w + k] = picture[(m * 2 + k / w) * Lines + from + k % w];
                    sum += v;
                    squares += (double)v * v;
                }
            double count = t * 2.0 * w, mean = sum / count, scale = 1 / Math.Sqrt(squares / count - mean * mean + 1.1920929e-07);
            for (var k = 0; k < 2 * w; k++)
            {
                float f = (float)(_intoScale[i][k] * scale), o = (float)(_intoOffset[i][k] - mean * _intoScale[i][k] * scale);
                for (var m = 0; m < t; m++) part[m * 2 * w + k] = part[m * 2 * w + k] * f + o;
            }
            _into[i].Run(part, 2 * w, t, points + i * n, bands * n);
            if (told == 0) return;
            float* past = _desks[hand].B.Need(told * 4 * w), more = _desks[hand].C.Need(told * n);
            for (var m = 0; m < told; m++)
                for (var k = 0; k < 4 * w; k++) past[m * 4 * w + k] = (float)scale * (k < 2 * w ? pastA : pastB)[(m * 2 + k / w % 2) * Lines + from + k % w];
            _past[i].Run(past, 4 * w, told, more, n);
            for (var m = 0; m < told; m++) { Loops.Add(more + m * n, points + ((long)m * bands + i) * n, n); Loops.Add(_mark.At + i * n, points + ((long)m * bands + i) * n, n); }
        });

        float* x = _x.Need(t * bands * n), y = _y.Need(t * bands * n), turned = _turned.Need(t * bands * n), lead = _lead.At;
        for (var time = 0; time < (times > 0 ? times : Times); time++)
        {
            var again = time > 0;
            // Across the bands of every moment, then along the time of every band.
            _across.Run(_crew, _desks, t, bands, (m, place) =>
            {
                float* p = points + (long)m * bands * n, at = (float*)place;
                if (!again) Buffer.MemoryCopy(p, at, bands * n * 4L, bands * n * 4L);
                else
                {
                    for (var i = 0; i < bands; i++) Buffer.MemoryCopy(turned + ((long)i * t + m) * n, at + i * n, n * 4L, n * 4L);
                    Loops.Add(p, at, bands * n);
                    Loops.ShiftBend(at, bands, n, _joinFactor.At, _joinOffset.At, _joinSlope);
                }
                var signs = lead + 2 * bands * n + m * n;
                for (var i = 0; i < bands; i++) Loops.Lead(at + i * n, n, lead + i * n, lead + (bands + i) * n, signs);
            }, x, y);
            _along.Run(_crew, _desks, bands, t, (i, place) =>
            {
                for (var m = 0; m < t; m++) Buffer.MemoryCopy(x + ((long)m * bands + i) * n, (float*)place + m * n, n * 4L, n * 4L);
            }, turned, y);
        }
        Masks(turned, picture, t, moments, a, b);
    }

    /// <summary>What the channels are told about the two voices: a factor and an offset for every band, and an offset for every moment.</summary>
    void Lead(Guide first, Guide second, int t)
    {
        int n = _n, half = n / 2, all = _kinds.Length / 3;
        var lead = _lead.Need((2 * _bands + t) * n);
        var desk = _desks[0];
        for (var j = 0; j < 2; j++)
        {
            var guide = j == 0 ? first : second;
            var told = desk.A.Need(_voice2.Width);
            if (guide.Whose == Whose.Known)
            {
                var hidden = desk.B.Need(_voice1.Width);
                fixed (float* print = guide.Print) _voice1.Run(print, _voice1.Ins, 1, hidden, _voice1.Width);
                for (var i = 0; i < _voice1.Outs; i++) hidden[i] = Gelu(hidden[i]);
                _voice2.Run(hidden, _voice1.Outs, 1, told, _voice2.Width);
            }
            else _kinds.AsSpan((int)guide.Whose * all, all).CopyTo(new(told, all));
            // Place, factor or offset, channel, band.
            var part = told + j * 2 * half * _bands;
            for (var c = 0; c < half; c++)
                for (var i = 0; i < _bands; i++)
                {
                    lead[i * n + j * half + c] = 1 + part[c * _bands + i];
                    lead[(_bands + i) * n + j * half + c] = part[(half + c) * _bands + i];
                }
            for (var m = 0; m < t; m++)
                for (var c = 0; c < half; c++)
                {
                    var o = j * half + c;
                    var v = _signOffset[o];
                    if (guide.Signs is { } signs) v += _signs[o * 2 + 1] + (m < signs.Length && signs[m] ? _signs[o * 2] : 0);
                    lead[(2 * _bands + m) * n + o] = v;
                }
        }
    }

    public static float Gelu(float x) => .5f * x * (1 + Erf(x / MathF.Sqrt(2)));

    /// <summary>Within 1.5e-7 (Numerical Recipes, erfc Chebyshev).</summary>
    static float Erf(float x)
    {
        double z = Math.Abs(x), t = 1 / (1 + .5 * z);
        var r = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (.37409196 + t * (.09678418 + t * (-.18628806 + t * (.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-.82215223 + t * .17087277)))))))));
        return (float)(x >= 0 ? 1 - r : r - 1);
    }

    /// <summary>The share of each voice in every spectral line, and back to sound.</summary>
    void Masks(float* x, float* picture, int t, int moments, Span<float> a, Span<float> b)
    {
        int n = _n, half = n / 2;
        var voices = _masks.Need(2 * t * Lines * 2);
        _crew.Run(_bands, (i, hand) =>
        {
            int w = _widths[i], from = _from[i];
            var desk = _desks[hand];
            var p = desk.A.Need(t * n);
            Buffer.MemoryCopy(x + (long)i * t * n, p, t * n * 4L, t * n * 4L);
            Loops.Bend(p, t * n, _maskSlopes[i]);
            int wide = _values[i].Width, wideNoise = _noises[i].Width;
            float* values = desk.B.Need(t * wide), gates = desk.C.Need(t * wide), noise = desk.D.Need(t * wideNoise);
            _values[i].Run(p, n, t, values, wide);
            _gates[i].Run(p + half, n, t, gates, wide);
            _noises[i].Run(p, n, t, noise, wideNoise);
            Loops.Sigmoid(gates, t * wide);
            Loops.Sigmoid(noise, t * wideNoise);
            for (var m = 0; m < moments; m++)
            {
                float* v = values + m * wide, g = gates + m * wide, z = noise + m * wideNoise, re = picture + m * 2 * Lines + from, im = re + Lines;
                for (var f = 0; f < w; f++)
                {
                    // Together both voices are the whole sound; what is noise is then taken off each.
                    float r0 = v[f] * g[f], r1 = v[w + f] * g[w + f], i0 = v[2 * w + f] * g[2 * w + f], i1 = v[3 * w + f] * g[3 * w + f];
                    float dr = (r0 + r1 - 1) / 2, di = (i0 + i1) / 2;
                    for (var j = 0; j < 2; j++)
                    {
                        var keep = 1 - z[j * w + f];
                        float mr = ((j == 0 ? r0 : r1) - dr) * keep, mi = ((j == 0 ? i0 : i1) - di) * keep;
                        var o = voices + ((long)j * t + m) * 2 * Lines + from + f;
                        o[0] = re[f] * mr - im[f] * mi;
                        o[Lines] = re[f] * mi + im[f] * mr;
                    }
                }
            }
        });
        _waves.Back(voices, moments, a, _crew);
        _waves.Back(voices + (long)t * 2 * Lines, moments, b, _crew);
    }

    public void Dispose()
    {
        _crew.Dispose();
        foreach (var r in (Room[])[_picture, _points, _x, _y, _turned, _lead, _masks, _pastA, _pastB]) r.Dispose();
        foreach (var d in _desks) d.Dispose();
    }

    /// <summary>Scratch paper of one thread.</summary>
    sealed class Desk : IDisposable
    {
        public readonly Room A = new(), B = new(), C = new(), D = new(), Line = new(), Marks = new();
        public void Dispose() { foreach (var r in (Room[])[A, B, C, D, Line, Marks]) r.Dispose(); }
    }

    /// <summary>A factor and an offset for every channel, after everything was brought to the same average and spread.</summary>
    sealed class Norm(Weights w, string name, string factor = "weight", string offset = "bias")
    {
        readonly Room _g = new(w[name + "." + factor]), _b = new(w[name + "." + offset]);
        public float* Factor => _g.At;
        public float* Offset => _b.At;

        /// <summary>The factor and offset that do all of it at once, the weight before it included.</summary>
        public void Ready((float Mean, float Scale) s, float* weight, int channels, float* a, float* b)
        {
            for (var c = 0; c < channels; c++)
            {
                var g = _g.At[c] * s.Scale;
                b[c] = _b.At[c] - s.Mean * g;
                a[c] = weight == null ? g : g * weight[c];
            }
        }
    }

    /// <summary>Five neighbours, every channel for itself.</summary>
    sealed class Near
    {
        readonly Room _w, _b;
        readonly Norm? _norm;

        public Near(Weights w, string name, string? norm, int channels)
        {
            float[] v = w[name + ".weight"], turned = new float[v.Length];
            var k = v.Length / channels;
            for (var c = 0; c < channels; c++) for (var i = 0; i < k; i++) turned[i * channels + c] = v[c * k + i];
            _w = new(turned);
            _b = w.Has(name + ".bias") ? new(w[name + ".bias"]) : new(new float[channels]);
            _norm = norm == null ? null : new(w, norm);
        }

        public float* Weight => _w.At;
        public Norm Norm => _norm!;
        public (float Mean, float Scale) Run(float* x, int rows, int stride, int channels, float* y, float* nothing) => Loops.Five(x, rows, stride, channels, _w.At, _b.At, y, nothing, 1e-8f);
    }

    /// <summary>One direction of the picture: lines are read at several scales, then compared with each other.</summary>
    sealed class Path
    {
        readonly int _n, _c;
        readonly Dense _open, _close, _mix1, _mix2, _ask, _tell, _join;
        readonly Norm _openNorm, _mix1Norm, _mix2Norm;
        readonly float _openSlope, _joinSlope;
        readonly Near[] _down, _local, _global, _gate, _local5, _global5, _gate5;
        readonly Near _mixNear;
        readonly float[] _askSlopes, _tellSlopes;
        readonly Room _slopes, _askFactor, _askOffset, _tellFactor, _tellOffset, _shares = new();
        readonly Norm _joinNorm, _last;

        public Path(Weights w, string name, int n, int c)
        {
            (_n, _c) = (n, c);
            var u = name + "0.";
            Dense Full(string at, int ins, int outs) => new(w[at + ".weight"], ins, outs, w.Has(at + ".bias") ? w[at + ".bias"] : null);
            _open = Full(u + "proj_1x1.conv", n, c);
            _openNorm = new(w, u + "proj_1x1.norm");
            _openSlope = w[u + "proj_1x1.act.weight"][0];
            _close = Full(u + "res_conv", c, n);
            _mix1 = Full(u + "globalatt.fc1.conv", c, c);
            _mix1Norm = new(w, u + "globalatt.fc1.norm");
            _mixNear = new(w, u + "globalatt.dwconv", null, c);
            _mix2 = Full(u + "globalatt.fc2.conv", c, c);
            _mix2Norm = new(w, u + "globalatt.fc2.norm");
            Near[] All(int count, string at) => [.. Enumerable.Range(0, count).Select(i => new Near(w, u + string.Format(at, i) + ".conv", u + string.Format(at, i) + ".norm", c))];
            _down = All(Levels, "spp_dw.{0}");
            _local = All(Levels - 1, "loc_glo_fus.{0}.local_embedding");
            _global = All(Levels - 1, "loc_glo_fus.{0}.global_embedding");
            _gate = All(Levels - 1, "loc_glo_fus.{0}.global_act");
            _local5 = All(Levels - 1, "last_layer.{0}.local_embedding");
            _global5 = All(Levels - 1, "last_layer.{0}.global_embedding");
            _gate5 = All(Levels - 1, "last_layer.{0}.global_act");

            var a = name + "1.";
            string[] sets = ["Queries", "Keys"];
            // Questions and keys of all heads in one go, then the values.
            int small = w[a + "Queries.0.conv.bias"].Length, large = n / Heads;
            _ask = new(n, 2 * Heads * small, (o, i) => w[$"{a}{sets[o / (Heads * small)]}.{o / small % Heads}.conv.weight"][o % small * n + i], [.. sets.SelectMany(s => Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}{s}.{h}.conv.bias"]))]);
            _tell = new(n, n, (o, i) => w[$"{a}Values.{o / large}.conv.weight"][o % large * n + i], [.. Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}Values.{h}.conv.bias"])]);
            _askSlopes = [.. sets.SelectMany(s => Enumerable.Range(0, Heads).Select(h => w[$"{a}{s}.{h}.act.weight"][0]))];
            _slopes = new(_askSlopes);
            _tellSlopes = [.. Enumerable.Range(0, Heads).Select(h => w[$"{a}Values.{h}.act.weight"][0])];
            _askFactor = new([.. sets.SelectMany(s => Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}{s}.{h}.norm.gamma"]))]);
            _askOffset = new([.. sets.SelectMany(s => Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}{s}.{h}.norm.beta"]))]);
            _tellFactor = new([.. Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}Values.{h}.norm.gamma"])]);
            _tellOffset = new([.. Enumerable.Range(0, Heads).SelectMany(h => w[$"{a}Values.{h}.norm.beta"])]);
            _join = Full(a + "attn_concat_proj.conv", n, n);
            _joinSlope = w[a + "attn_concat_proj.act.weight"][0];
            _joinNorm = new(w, a + "attn_concat_proj.norm", "gamma", "beta");
            _last = new(w, name + "2", "gamma", "beta");
        }

        /// <param name="lines">Lines that are read one by one, all of them on several threads.</param>
        /// <param name="length">Points of a line.</param>
        /// <param name="bring">Puts one line of the input into the given place.</param>
        public void Run(Crew crew, Desk[] desks, int lines, int length, Action<int, nint> bring, float* x, float* y)
        {
            int n = _n, row = (length + 15) / 16 * 16, table = Heads * length * row;
            var used = new bool[desks.Length];
            var places = new nint[desks.Length];
            for (var i = 0; i < desks.Length; i++) places[i] = (nint)desks[i].Marks.Need(table);
            crew.Run(lines, (l, hand) =>
            {
                var at = x + (long)l * length * n;
                bring(l, (nint)at);
                var o = y + (long)l * length * n;
                Read(at, length, desks[hand], o);
                if (!used[hand]) { used[hand] = true; new Span<float>((float*)places[hand], table).Clear(); }
                Compare(o, length, row, desks[hand], (float*)places[hand]);
            });
            // The marks of all threads together tell how much every point takes from every other.
            var shares = _shares.Need(table);
            new Span<float>(shares, table).Clear();
            for (var i = 0; i < desks.Length; i++) if (used[i]) Loops.Add((float*)places[i], shares, table);
            var f = 1 / MathF.Sqrt(_ask.Outs / 2 / Heads * (float)lines);
            crew.Run(Heads * length, (r, _) =>
            {
                var at = shares + (long)r * row;
                for (var q = 0; q < length; q++) at[q] *= f;
                Loops.Share(at, length);
            });
            crew.Run(lines, (l, hand) => Take(shares, row, length, desks[hand], y + (long)l * length * n, x + (long)l * length * n));
        }

        /// <summary>One line at five scales, from fine to coarse and back.</summary>
        void Read(float* x, int length, Desk desk, float* y)
        {
            int c = _c, n = _n;
            int* rows = stackalloc int[Levels];
            rows[0] = length;
            var all = length;
            for (var i = 1; i < Levels; i++) all += rows[i] = (rows[i - 1] + 1) / 2;
            var room = desk.Line.Need((2 * all + 5 * length + 2 * rows[Levels - 1] + 16) * c);
            // Factors and offsets of what is waiting to be evened out: the line itself, its gate and what is added.
            float* a = room, b = a + c, ga = b + c, gb = ga + c, ma = gb + c, mb = ma + c, two = mb + c, nothing = two + 2 * c, at = nothing + c;
            new Span<float>(nothing, c).Clear();
            float* open = at; at += length * c;
            float** o = stackalloc float*[Levels];
            float** f = stackalloc float*[Levels];
            for (var i = 0; i < Levels; i++) { o[i] = at; at += rows[i] * c; }
            for (var i = 0; i < Levels - 1; i++) { f[i] = at; at += rows[i] * c; }
            float* part = at, gate = part + length * c, more = gate + length * c, e = more + length * c, g = e + length * c, h = g + rows[Levels - 1] * c;
            var spreads = stackalloc (float, float)[Levels];

            _open.Run(x, n, length, open, c);
            _openNorm.Ready(Loops.Spread(open, length * c, 1e-8f), null, c, a, b);
            Loops.ShiftBend(open, length, c, a, b, _openSlope);
            for (var i = 0; i < Levels; i++)
            {
                _down[i].Norm.Ready(_down[i].Run(i == 0 ? open : o[i - 1], i == 0 ? length : rows[i - 1], i == 0 ? 1 : 2, c, o[i], nothing), null, c, a, b);
                if (i < Levels - 1) spreads[i] = Loops.Shift(o[i], rows[i], c, a, b, _local[i].Weight, 1e-8f);
                else Loops.Shift(o[i], rows[i], c, a, b);
            }

            // Everything at a glance.
            var few = rows[Levels - 1];
            new Span<float>(g, few * c).Clear();
            for (var i = 0; i < Levels; i++) Loops.AddMeans(o[i], rows[i], c, g, few);
            _mix1.Run(g, c, few, h, c);
            _mix1Norm.Ready(Loops.Spread(h, few * c, 1e-8f), null, c, a, b);
            Loops.Shift(h, few, c, a, b);
            _mixNear.Run(h, few, 1, c, g, nothing);
            Loops.Bend(g, few * c, 0);
            _mix2.Run(g, c, few, h, c);
            _mix2Norm.Ready(Loops.Spread(h, few * c, 1e-8f), null, c, a, b);
            Loops.Shift(h, few, c, a, b);

            for (var i = 0; i < Levels - 1; i++)
            {
                _local[i].Norm.Ready(spreads[i], _local[i].Weight, c, a, b);
                _gate[i].Norm.Ready(Loops.Spread(h, _gate[i].Weight, few, c, 1e-8f), _gate[i].Weight, c, ga, gb);
                _global[i].Norm.Ready(Loops.Spread(h, _global[i].Weight, few, c, 1e-8f), _global[i].Weight, c, ma, mb);
                Loops.Blend(o[i], rows[i], c, a, b, h, ga, gb, h, ma, mb, few, f[i], two);
            }
            var last = f[Levels - 3];
            var count = rows[Levels - 3];
            for (var i = Levels - 2; i >= 0; i--)
            {
                _gate5[i].Norm.Ready(_gate5[i].Run(last, count, 1, c, gate, nothing), null, c, ga, gb);
                _global5[i].Norm.Ready(_global5[i].Run(last, count, 1, c, more, nothing), null, c, ma, mb);
                _local5[i].Norm.Ready(_local5[i].Run(f[i], rows[i], 1, c, part, nothing), null, c, a, b);
                Loops.Blend(part, rows[i], c, a, b, gate, ga, gb, more, ma, mb, count, e, two);
                last = e;
                count = rows[i];
            }
            _close.Run(e, c, length, y, n);
            Loops.Add(x, y, length * n);
        }

        /// <summary>Adds up how well the points of this line fit each other.</summary>
        void Compare(float* x, int length, int row, Desk desk, float* marks)
        {
            int wide = _ask.Width, half = _ask.Outs / 2, small = half / Heads;
            float* p = desk.A.Need(length * wide), keys = desk.B.Need(half * row);
            _ask.Run(x, _n, length, p, wide);
            Loops.LevelFours(p, length, wide, _slopes.At, _askFactor.At, _askOffset.At);
            Loops.LevelFours(p + half, length, wide, _slopes.At + Heads, _askFactor.At + half, _askOffset.At + half);
            for (var k = 0; k < half; k++)
            {
                var o = keys + k * row;
                for (var i = 0; i < length; i++) o[i] = p[i * wide + half + k];
                for (var i = length; i < row; i++) o[i] = 0;
            }
            for (var head = 0; head < Heads; head++) Loops.Match(p + head * small, wide, length, keys + head * small * row, row, marks + (long)head * length * row);
        }

        /// <summary>Every point takes from the others what it needs.</summary>
        void Take(float* shares, int row, int length, Desk desk, float* y, float* x)
        {
            int n = _n, large = n / Heads;
            float* values = desk.A.Need(length * n), strips = desk.B.Need(length * n), taken = desk.C.Need(length * n), zeros = desk.D.Need(16);
            new Span<float>(zeros, 16).Clear();
            _tell.Run(y, n, length, values, n);
            for (var h = 0; h < Heads; h++) Loops.Level(values + h * large, length, n, large, _tellSlopes[h], _tellFactor.At + h * large, _tellOffset.At + h * large, true);
            Loops.IntoStrips(values, length, n, strips);
            for (var s = 0; s < n / 16; s++) Dense.Strips(shares + (long)(s * 16 / large) * length * row, row, length, length, strips + s * length * 16, zeros, taken + s * 16, n);
            _join.Run(taken, n, length, values, n);
            Loops.Level(values, length, n, n, _joinSlope, _joinNorm.Factor, _joinNorm.Offset, true);
            Loops.Add(y, values, length * n);
            Loops.Level(values, length, n, n, 0, _last.Factor, _last.Offset, false);
            Loops.Add(values, x, length * n);
        }
    }
}
