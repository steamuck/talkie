using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;

namespace Talkie.Voices;

/// <summary>Numbers of a network, read from a safetensors file.</summary>
sealed class Weights
{
    readonly Dictionary<string, (int[] Shape, float[] Values)> _all = [];

    public Weights(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var head = (int)BinaryPrimitives.ReadInt64LittleEndian(bytes);
        var data = bytes.AsSpan(8 + head);
        using var json = JsonDocument.Parse(bytes.AsMemory(8, head));
        foreach (var entry in json.RootElement.EnumerateObject())
        {
            if (entry.Name == "__metadata__") continue;
            int[] shape = [.. entry.Value.GetProperty("shape").EnumerateArray().Select(v => v.GetInt32())];
            var at = entry.Value.GetProperty("data_offsets");
            var part = data[at[0].GetInt32()..at[1].GetInt32()];
            var values = new float[shape.Aggregate(1, (a, b) => a * b)];
            if (entry.Value.GetProperty("dtype").GetString() == "F16")
            {
                var half = MemoryMarshal.Cast<byte, Half>(part);
                for (var i = 0; i < values.Length; i++) values[i] = (float)half[i];
            }
            else MemoryMarshal.Cast<byte, float>(part).CopyTo(values);
            _all[entry.Name] = (shape, values);
        }
    }

    public float[] this[string name] => _all[name].Values;
    public bool Has(string name) => _all.ContainsKey(name);
    public int[] Shape(string name) => _all[name].Shape;
}

/// <summary>Memory the garbage collector leaves in peace, on the borders of vectors.</summary>
sealed unsafe class Room : IDisposable
{
    public float* At { get; private set; }
    public int Length { get; private set; }

    public Room(int length = 0) { if (length > 0) Need(length); }
    public Room(float[] values) : this(values.Length) => values.CopyTo(new Span<float>(At, values.Length));

    /// <summary>What was in it is lost when it has to grow.</summary>
    public float* Need(int length)
    {
        if (length <= Length) return At;
        NativeMemory.AlignedFree(At);
        At = (float*)NativeMemory.AlignedAlloc((nuint)(length + 16) * 4, 64);
        new Span<float>(At, Length = length).Clear();
        return At;
    }

    public void Dispose()
    {
        NativeMemory.AlignedFree(At);
        At = null;
        Length = 0;
        GC.SuppressFinalize(this);
    }

    ~Room() => Dispose();
}

/// <summary>Every output is a sum over all inputs. The numbers lie in strips of sixteen outputs, ready for the processor.</summary>
sealed unsafe class Dense
{
    const int Strip = 16;
    readonly Room _weights, _bias;
    readonly int _strips;
    public int Ins { get; }
    public int Outs { get; }

    /// <param name="weights">Outputs times inputs.</param>
    public Dense(int ins, int outs, Func<int, int, float> weights, float[]? bias)
    {
        (Ins, Outs, _strips) = (ins, outs, (outs + Strip - 1) / Strip);
        _weights = new(_strips * Strip * ins);
        _bias = new(_strips * Strip);
        for (var o = 0; o < outs; o++)
        {
            for (var i = 0; i < ins; i++) _weights.At[(o / Strip * ins + i) * Strip + o % Strip] = weights(o, i);
            if (bias != null) _bias.At[o] = bias[o];
        }
    }

    public Dense(float[] weights, int ins, int outs, float[]? bias) : this(ins, outs, (o, i) => weights[o * ins + i], bias) { }

    /// <summary>Room for one row of the result: whole strips are written.</summary>
    public int Width => _strips * Strip;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Run(float* x, int stepX, int rows, float* y, int stepY)
    {
        var ins = Ins;
        // Few enough inputs stay close to the processor while all strips pass by.
        for (var r = 0; r < rows; r += 6)
        {
            var some = Math.Min(6, rows - r);
            var x0 = x + (long)r * stepX;
            var y0 = y + (long)r * stepY;
            for (var s = 0; s < _strips; s++) Strips(x0, stepX, some, ins, _weights.At + (long)s * ins * Strip, _bias.At + s * Strip, y0 + s * Strip, stepY);
        }
    }

    /// <summary>One strip of sixteen outputs for any number of rows.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Strips(float* x, int stepX, int rows, int ins, float* w, float* bias, float* y, int stepY)
    {
        var r = 0;
        for (; r + 6 <= rows; r += 6) Six(x + (long)r * stepX, stepX, ins, w, bias, y + (long)r * stepY, stepY);
        for (; r < rows; r++) One(x + (long)r * stepX, ins, w, bias, y + (long)r * stepY);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Six(float* x, int step, int ins, float* w, float* bias, float* y, int stepY)
    {
        Vector256<float> l = Avx.LoadVector256(bias), h = Avx.LoadVector256(bias + 8);
        Vector256<float> a0 = l, a1 = h, b0 = l, b1 = h, c0 = l, c1 = h, d0 = l, d1 = h, e0 = l, e1 = h, f0 = l, f1 = h;
        float* xb = x + step, xc = xb + step, xd = xc + step, xe = xd + step, xf = xe + step;
        for (var i = 0; i < ins; i++, w += Strip)
        {
            Vector256<float> w0 = Avx.LoadAlignedVector256(w), w1 = Avx.LoadAlignedVector256(w + 8);
            var v = Avx.BroadcastScalarToVector256(x + i);
            a0 = Fma.MultiplyAdd(v, w0, a0); a1 = Fma.MultiplyAdd(v, w1, a1);
            v = Avx.BroadcastScalarToVector256(xb + i);
            b0 = Fma.MultiplyAdd(v, w0, b0); b1 = Fma.MultiplyAdd(v, w1, b1);
            v = Avx.BroadcastScalarToVector256(xc + i);
            c0 = Fma.MultiplyAdd(v, w0, c0); c1 = Fma.MultiplyAdd(v, w1, c1);
            v = Avx.BroadcastScalarToVector256(xd + i);
            d0 = Fma.MultiplyAdd(v, w0, d0); d1 = Fma.MultiplyAdd(v, w1, d1);
            v = Avx.BroadcastScalarToVector256(xe + i);
            e0 = Fma.MultiplyAdd(v, w0, e0); e1 = Fma.MultiplyAdd(v, w1, e1);
            v = Avx.BroadcastScalarToVector256(xf + i);
            f0 = Fma.MultiplyAdd(v, w0, f0); f1 = Fma.MultiplyAdd(v, w1, f1);
        }
        Avx.Store(y, a0); Avx.Store(y + 8, a1); y += stepY;
        Avx.Store(y, b0); Avx.Store(y + 8, b1); y += stepY;
        Avx.Store(y, c0); Avx.Store(y + 8, c1); y += stepY;
        Avx.Store(y, d0); Avx.Store(y + 8, d1); y += stepY;
        Avx.Store(y, e0); Avx.Store(y + 8, e1); y += stepY;
        Avx.Store(y, f0); Avx.Store(y + 8, f1);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void One(float* x, int ins, float* w, float* bias, float* y)
    {
        Vector256<float> a0 = Avx.LoadVector256(bias), a1 = Avx.LoadVector256(bias + 8);
        for (var i = 0; i < ins; i++, w += Strip)
        {
            var v = Avx.BroadcastScalarToVector256(x + i);
            a0 = Fma.MultiplyAdd(v, Avx.LoadAlignedVector256(w), a0);
            a1 = Fma.MultiplyAdd(v, Avx.LoadAlignedVector256(w + 8), a1);
        }
        Avx.Store(y, a0);
        Avx.Store(y + 8, a1);
    }
}

/// <summary>
/// The loops in which nearly all the time goes. The channels of one point lie side by side and their number is a multiple
/// of eight, so everything runs over whole vectors.
/// </summary>
static unsafe class Loops
{
    const MethodImplOptions Fast = MethodImplOptions.AggressiveOptimization;

    /// <summary>Mean, and one over the spread, of everything.</summary>
    [MethodImpl(Fast)]
    public static (float Mean, float Scale) Spread(float* x, int count, float eps)
    {
        Vector256<float> s0 = default, s1 = default, q0 = default, q1 = default;
        double sum = 0, squares = 0;
        var i = 0;
        // Long sums lose digits, so they are taken in pieces.
        while (i < count)
        {
            var end = Math.Min(count, i + 8192);
            for (; i + 16 <= end; i += 16)
            {
                Vector256<float> a = Avx.LoadVector256(x + i), b = Avx.LoadVector256(x + i + 8);
                s0 = Avx.Add(s0, a); s1 = Avx.Add(s1, b);
                q0 = Fma.MultiplyAdd(a, a, q0); q1 = Fma.MultiplyAdd(b, b, q1);
            }
            for (; i < end; i++) { sum += x[i]; squares += x[i] * x[i]; }
            sum += Vector256.Sum(s0) + Vector256.Sum(s1);
            squares += Vector256.Sum(q0) + Vector256.Sum(q1);
            s0 = s1 = q0 = q1 = default;
        }
        var mean = sum / count;
        return ((float)mean, (float)(1 / Math.Sqrt(Math.Max(0, squares / count - mean * mean) + eps)));
    }

    /// <summary>The same after every channel was multiplied by a factor of its own.</summary>
    [MethodImpl(Fast)]
    public static (float Mean, float Scale) Spread(float* x, float* factor, int rows, int channels, float eps)
    {
        double sum = 0, squares = 0;
        for (var r = 0; r < rows; r++, x += channels)
        {
            Vector256<float> s = default, q = default;
            for (var c = 0; c < channels; c += 8)
            {
                var v = Avx.Multiply(Avx.LoadVector256(x + c), Avx.LoadVector256(factor + c));
                s = Avx.Add(s, v);
                q = Fma.MultiplyAdd(v, v, q);
            }
            sum += Vector256.Sum(s);
            squares += Vector256.Sum(q);
        }
        var mean = sum / ((double)rows * channels);
        return ((float)mean, (float)(1 / Math.Sqrt(Math.Max(0, squares / ((double)rows * channels) - mean * mean) + eps)));
    }

    /// <summary>x = x * a + b, a pair for every channel.</summary>
    [MethodImpl(Fast)]
    public static void Shift(float* x, int rows, int channels, float* a, float* b)
    {
        for (var r = 0; r < rows; r++, x += channels)
            for (var c = 0; c < channels; c += 8) Avx.Store(x + c, Fma.MultiplyAdd(Avx.LoadVector256(x + c), Avx.LoadVector256(a + c), Avx.LoadVector256(b + c)));
    }

    /// <summary>x = x * a + b + more for one point.</summary>
    [MethodImpl(Fast)]
    public static void Lead(float* x, int channels, float* a, float* b, float* more)
    {
        for (var c = 0; c < channels; c += 8) Avx.Store(x + c, Fma.MultiplyAdd(Avx.LoadVector256(x + c), Avx.LoadVector256(a + c), Avx.Add(Avx.LoadVector256(b + c), Avx.LoadVector256(more + c))));
    }

    /// <summary>x = x * a + b, and negative values are weakened afterwards.</summary>
    [MethodImpl(Fast)]
    public static void ShiftBend(float* x, int rows, int channels, float* a, float* b, float slope)
    {
        var s = Vector256.Create(slope);
        for (var r = 0; r < rows; r++, x += channels)
            for (var c = 0; c < channels; c += 8)
            {
                var v = Fma.MultiplyAdd(Avx.LoadVector256(x + c), Avx.LoadVector256(a + c), Avx.LoadVector256(b + c));
                Avx.Store(x + c, Avx.BlendVariable(v, Avx.Multiply(v, s), v));
            }
    }

    [MethodImpl(Fast)]
    public static void Bend(float* x, int count, float slope)
    {
        var s = Vector256.Create(slope);
        for (var i = 0; i < count; i += 8)
        {
            var v = Avx.LoadVector256(x + i);
            Avx.Store(x + i, Avx.BlendVariable(v, Avx.Multiply(v, s), v));
        }
    }

    [MethodImpl(Fast)]
    public static void Sigmoid(float* x, int count)
    {
        var one = Vector256<float>.One;
        for (var i = 0; i < count; i += 8)
        {
            var e = Vector256.Exp(Avx.Subtract(Vector256<float>.Zero, Avx.LoadVector256(x + i)));
            Avx.Store(x + i, Avx.Divide(one, Avx.Add(one, e)));
        }
    }

    /// <summary>Mean, and one over the spread, from what was added up on the way.</summary>
    static (float Mean, float Scale) Spread(double sum, double squares, double count, float eps)
    {
        var mean = sum / count;
        return ((float)mean, (float)(1 / Math.Sqrt(Math.Max(0, squares / count - mean * mean) + eps)));
    }

    /// <summary>Five neighbours in a row, every channel for itself. Beyond the ends there is nothing. Tells how the result is spread.</summary>
    [MethodImpl(Fast)]
    public static (float Mean, float Scale) Five(float* x, int rows, int stride, int channels, float* w, float* bias, float* y, float* nothing, float eps)
    {
        var outs = (rows + stride - 1) / stride;
        float* w1 = w + channels, w2 = w1 + channels, w3 = w2 + channels, w4 = w3 + channels;
        double sum = 0, squares = 0;
        for (var r = 0; r < outs; r++, y += channels)
        {
            var at = r * stride;
            float* a = at >= 2 ? x + (at - 2) * channels : nothing, b = at >= 1 ? x + (at - 1) * channels : nothing, m = x + at * channels, d = at + 1 < rows ? x + (at + 1) * channels : nothing, e = at + 2 < rows ? x + (at + 2) * channels : nothing;
            Vector256<float> s = default, q = default;
            for (var c = 0; c < channels; c += 8)
            {
                var v = Fma.MultiplyAdd(Avx.LoadVector256(a + c), Avx.LoadVector256(w + c), Avx.LoadVector256(bias + c));
                v = Fma.MultiplyAdd(Avx.LoadVector256(b + c), Avx.LoadVector256(w1 + c), v);
                v = Fma.MultiplyAdd(Avx.LoadVector256(m + c), Avx.LoadVector256(w2 + c), v);
                v = Fma.MultiplyAdd(Avx.LoadVector256(d + c), Avx.LoadVector256(w3 + c), v);
                v = Fma.MultiplyAdd(Avx.LoadVector256(e + c), Avx.LoadVector256(w4 + c), v);
                Avx.Store(y + c, v);
                s = Avx.Add(s, v);
                q = Fma.MultiplyAdd(v, v, q);
            }
            sum += Vector256.Sum(s);
            squares += Vector256.Sum(q);
        }
        return Spread(sum, squares, (double)outs * channels, eps);
    }

    /// <summary>x = x * a + b, and how the result is spread once every channel is multiplied by its factor.</summary>
    [MethodImpl(Fast)]
    public static (float Mean, float Scale) Shift(float* x, int rows, int channels, float* a, float* b, float* factor, float eps)
    {
        double sum = 0, squares = 0;
        for (var r = 0; r < rows; r++, x += channels)
        {
            Vector256<float> s = default, q = default;
            for (var c = 0; c < channels; c += 8)
            {
                var v = Fma.MultiplyAdd(Avx.LoadVector256(x + c), Avx.LoadVector256(a + c), Avx.LoadVector256(b + c));
                Avx.Store(x + c, v);
                v = Avx.Multiply(v, Avx.LoadVector256(factor + c));
                s = Avx.Add(s, v);
                q = Fma.MultiplyAdd(v, v, q);
            }
            sum += Vector256.Sum(s);
            squares += Vector256.Sum(q);
        }
        return Spread(sum, squares, (double)rows * channels, eps);
    }

    /// <summary>
    /// y[r] = (x[r] * a + b) * sigmoid(gate[r'] * ga + gb) + more[r'] * ma + mb, where r' is the row at the same place of a
    /// coarser or finer scale. <paramref name="room"/> holds two rows.
    /// </summary>
    [MethodImpl(Fast)]
    public static void Blend(float* x, int rows, int channels, float* a, float* b, float* gate, float* ga, float* gb, float* more, float* ma, float* mb, int others, float* y, float* room)
    {
        var one = Vector256<float>.One;
        var ready = -1;
        float* g = room, m = room + channels;
        for (var r = 0; r < rows; r++, x += channels, y += channels)
        {
            var o = (int)((long)r * others / rows);
            if (o != ready)
            {
                ready = o;
                float* gr = gate + o * channels, mr = more + o * channels;
                for (var c = 0; c < channels; c += 8)
                {
                    var e = Vector256.Exp(Fma.MultiplyAddNegated(Avx.LoadVector256(gr + c), Avx.LoadVector256(ga + c), Avx.Subtract(Vector256<float>.Zero, Avx.LoadVector256(gb + c))));
                    Avx.Store(g + c, Avx.Divide(one, Avx.Add(one, e)));
                    Avx.Store(m + c, Fma.MultiplyAdd(Avx.LoadVector256(mr + c), Avx.LoadVector256(ma + c), Avx.LoadVector256(mb + c)));
                }
            }
            for (var c = 0; c < channels; c += 8)
            {
                var v = Fma.MultiplyAdd(Avx.LoadVector256(x + c), Avx.LoadVector256(a + c), Avx.LoadVector256(b + c));
                Avx.Store(y + c, Fma.MultiplyAdd(v, Avx.LoadVector256(g + c), Avx.LoadVector256(m + c)));
            }
        }
    }

    /// <summary>Adds to y the means of x over as many pieces as y has rows.</summary>
    [MethodImpl(Fast)]
    public static void AddMeans(float* x, int rows, int channels, float* y, int pieces)
    {
        for (var p = 0; p < pieces; p++, y += channels)
        {
            int from = p * rows / pieces, to = ((p + 1) * rows + pieces - 1) / pieces, r = from;
            var f = Vector256.Create(1f / (to - from));
            for (; r + 4 <= to; r += 4)
            {
                float* x0 = x + r * channels, x1 = x0 + channels, x2 = x1 + channels, x3 = x2 + channels;
                for (var c = 0; c < channels; c += 8)
                {
                    var v = Avx.Add(Avx.Add(Avx.LoadVector256(x0 + c), Avx.LoadVector256(x1 + c)), Avx.Add(Avx.LoadVector256(x2 + c), Avx.LoadVector256(x3 + c)));
                    Avx.Store(y + c, Fma.MultiplyAdd(v, f, Avx.LoadVector256(y + c)));
                }
            }
            for (; r < to; r++)
                for (var c = 0; c < channels; c += 8) Avx.Store(y + c, Fma.MultiplyAdd(Avx.LoadVector256(x + r * channels + c), f, Avx.LoadVector256(y + c)));
        }
    }

    /// <summary>y += x.</summary>
    [MethodImpl(Fast)]
    public static void Add(float* x, float* y, int count)
    {
        for (var i = 0; i < count; i += 8) Avx.Store(y + i, Avx.Add(Avx.LoadVector256(x + i), Avx.LoadVector256(y + i)));
    }

    [MethodImpl(Fast)]
    public static float Dot(float* a, float* b, int count)
    {
        Vector256<float> s0 = default, s1 = default;
        var i = 0;
        for (; i + 16 <= count; i += 16)
        {
            s0 = Fma.MultiplyAdd(Avx.LoadVector256(a + i), Avx.LoadVector256(b + i), s0);
            s1 = Fma.MultiplyAdd(Avx.LoadVector256(a + i + 8), Avx.LoadVector256(b + i + 8), s1);
        }
        var sum = Vector256.Sum(Avx.Add(s0, s1));
        for (; i < count; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>The channels of one point: weakened where negative, evened out, then factor and offset.</summary>
    [MethodImpl(Fast)]
    public static void Level(float* x, int points, int step, int channels, float slope, float* a, float* b, bool bend)
    {
        var s = Vector256.Create(slope);
        var part = 1f / channels;
        for (var p = 0; p < points; p++, x += step)
        {
            Vector256<float> sum = default, squares = default;
            for (var c = 0; c < channels; c += 8)
            {
                var v = Avx.LoadVector256(x + c);
                if (bend) { v = Avx.BlendVariable(v, Avx.Multiply(v, s), v); Avx.Store(x + c, v); }
                sum = Avx.Add(sum, v);
                squares = Fma.MultiplyAdd(v, v, squares);
            }
            var mean = Vector256.Sum(sum) * part;
            var scale = 1 / MathF.Sqrt(MathF.Max(0, Vector256.Sum(squares) * part - mean * mean) + 1e-5f);
            Vector256<float> k = Vector256.Create(scale), m = Vector256.Create(-mean * scale);
            for (var c = 0; c < channels; c += 8)
                Avx.Store(x + c, Fma.MultiplyAdd(Fma.MultiplyAdd(Avx.LoadVector256(x + c), k, m), Avx.LoadVector256(a + c), Avx.LoadVector256(b + c)));
        }
    }

    /// <summary>The same for groups of only four channels, four groups side by side.</summary>
    [MethodImpl(Fast)]
    public static void LevelFours(float* x, int points, int step, float* slopes, float* a, float* b)
    {
        for (var p = 0; p < points; p++, x += step)
            for (var g = 0; g < 16; g += 4)
            {
                var v = Sse.LoadVector128(x + g);
                v = Sse41.BlendVariable(v, Sse.Multiply(v, Vector128.Create(slopes[g / 4])), v);
                var mean = Vector128.Sum(v) * .25f;
                v = Sse.Subtract(v, Vector128.Create(mean));
                var scale = 1 / MathF.Sqrt(Vector128.Sum(Sse.Multiply(v, v)) * .25f + 1e-5f);
                Sse.Store(x + g, Fma.MultiplyAdd(Sse.Multiply(v, Vector128.Create(scale)), Sse.LoadVector128(a + g), Sse.LoadVector128(b + g)));
            }
    }

    /// <summary>Turns a row into shares that add up to one.</summary>
    [MethodImpl(Fast)]
    public static void Share(float* x, int count)
    {
        var most = float.MinValue;
        for (var i = 0; i < count; i++) most = Math.Max(most, x[i]);
        var sum = 0f;
        var top = Vector256.Create(most);
        var n = 0;
        Vector256<float> all = default;
        for (; n + 8 <= count; n += 8)
        {
            var v = Vector256.Exp(Avx.Subtract(Avx.LoadVector256(x + n), top));
            all = Avx.Add(all, v);
            Avx.Store(x + n, v);
        }
        for (; n < count; n++) sum += x[n] = MathF.Exp(x[n] - most);
        var f = 1 / (sum + Vector256.Sum(all));
        for (var i = 0; i < count; i++) x[i] *= f;
    }

    /// <summary>Adds to every row of marks how well its question (four numbers) fits the keys, which lie in four rows.</summary>
    [MethodImpl(Fast)]
    public static void Match(float* asked, int step, int count, float* keys, int row, float* marks)
    {
        float* k1 = keys + row, k2 = k1 + row, k3 = k2 + row;
        for (var r = 0; r < count; r++, asked += step, marks += row)
        {
            Vector256<float> a = Vector256.Create(asked[0]), b = Vector256.Create(asked[1]), c = Vector256.Create(asked[2]), d = Vector256.Create(asked[3]);
            for (var i = 0; i < row; i += 8)
            {
                var v = Fma.MultiplyAdd(a, Avx.LoadVector256(keys + i), Avx.LoadVector256(marks + i));
                v = Fma.MultiplyAdd(b, Avx.LoadVector256(k1 + i), v);
                v = Fma.MultiplyAdd(c, Avx.LoadVector256(k2 + i), v);
                Avx.Store(marks + i, Fma.MultiplyAdd(d, Avx.LoadVector256(k3 + i), v));
            }
        }
    }

    /// <summary>Sixteen channels of all points, then the next sixteen, and so on.</summary>
    [MethodImpl(Fast)]
    public static void IntoStrips(float* x, int points, int channels, float* y)
    {
        for (var s = 0; s < channels; s += 16)
            for (var p = 0; p < points; p++, y += 16)
            {
                var at = x + p * channels + s;
                Avx.StoreAligned(y, Avx.LoadVector256(at));
                Avx.StoreAligned(y + 8, Avx.LoadVector256(at + 8));
            }
    }
}
