using System.Buffers.Binary;
using System.Numerics;

namespace Talkie.Engine;

/// <summary>Turns 16 kHz speech into the pictures of sound (log mel energies, one row every 10 ms) that speech models read.</summary>
sealed class Spectrum
{
    const int Rate = 16000, Size = 512, Length = 400, Shift = 160;
    static readonly Complex32[] Turns = [.. Enumerable.Range(0, Size / 2).Select(i => Complex32.Turn(-2 * Math.PI * i / Size))];

    readonly record struct Complex32(float R, float I)
    {
        public static Complex32 Turn(double a) => new((float)Math.Cos(a), (float)Math.Sin(a));
    }

    /// <summary>First spectral line and weights of every band.</summary>
    readonly (int From, float[] Weights)[] _bands;
    readonly float[] _window = new float[Length];
    readonly bool _nemo;

    /// <summary>The recipe of the Kaldi toolkit with 80 bands.</summary>
    public static Spectrum Kaldi() => new(false, 80);
    /// <summary>The recipe of NVIDIA NeMo with 128 bands, each brought to the same average and spread.</summary>
    public static Spectrum Nemo() => new(true, 128);

    public int Bands => _bands.Length;

    Spectrum(bool nemo, int bands)
    {
        _nemo = nemo;
        for (var i = 0; i < Length; i++)
        {
            var hann = .5 - .5 * Math.Cos(2 * Math.PI * i / (Length - 1));
            _window[i] = (float)(nemo ? hann : Math.Pow(hann, .85));
        }
        Func<double, double> mel = nemo ? Slaney : f => 1127 * Math.Log(1 + f / 700);
        double low = mel(nemo ? 0 : 20), high = mel(nemo ? 8000 : 7600), step = (high - low) / (bands + 1);
        _bands = new (int, float[])[bands];
        for (var b = 0; b < bands; b++)
        {
            double left = low + b * step, centre = left + step, right = centre + step;
            // NeMo draws its triangles over the frequency in Hz and gives all of them the same area.
            double l = nemo ? Hertz(left) : left, c = nemo ? Hertz(centre) : centre, r = nemo ? Hertz(right) : right;
            var weights = new List<float>();
            var from = -1;
            for (var i = 0; i < Size / 2 + (nemo ? 1 : 0); i++)
            {
                var f = (double)i * Rate / Size;
                var x = nemo ? f : mel(f);
                if (x <= l || x >= r) { if (from >= 0) break; continue; }
                if (from < 0) from = i;
                var w = x <= c ? (x - l) / (c - l) : (r - x) / (r - c);
                weights.Add((float)(nemo ? w * 2 / (r - l) : w));
            }
            _bands[b] = (Math.Max(0, from), [.. weights]);
        }
    }

    static double Slaney(double f) => f < 1000 ? f * 3 / 200 : 15 + Math.Log(f / 1000) / Math.Log(6.4) * 27;
    static double Hertz(double m) => m < 15 ? m * 200 / 3 : 1000 * Math.Exp(Math.Log(6.4) * (m - 15) / 27);

    /// <summary>Rows of <see cref="Bands"/> values, one after the other.</summary>
    public float[] Compute(ReadOnlySpan<float> x, out int rows)
    {
        rows = _nemo ? x.Length / Shift + 1 : (x.Length + Shift / 2) / Shift;
        var result = new float[rows * Bands];
        var frame = new float[Length];
        var (re, im) = (new float[Size], new float[Size]);
        for (var t = 0; t < rows; t++)
        {
            var start = t * Shift - Length / 2 + (_nemo ? 0 : Shift / 2);
            for (var i = 0; i < Length; i++)
            {
                var at = start + i;
                if (_nemo) frame[i] = at < 0 || at >= x.Length ? 0 : x[at] - (at > 0 ? .97f * x[at - 1] : 0);
                else
                {
                    // Beyond its ends the recording is continued by its mirror image.
                    while (at < 0 || at >= x.Length) at = at < 0 ? -at - 1 : 2 * x.Length - 1 - at;
                    frame[i] = x[at];
                }
            }
            if (!_nemo)
            {
                var mean = 0f;
                foreach (var v in frame) mean += v;
                mean /= Length;
                for (var i = 0; i < Length; i++) frame[i] -= mean;
                for (var i = Length - 1; i > 0; i--) frame[i] -= .97f * frame[i - 1];
                frame[0] -= .97f * frame[0];
            }
            Array.Clear(re);
            Array.Clear(im);
            var offset = _nemo ? (Size - Length) / 2 : 0;
            for (var i = 0; i < Length; i++) re[i + offset] = frame[i] * _window[i];
            Transform(re, im);
            for (var b = 0; b < _bands.Length; b++)
            {
                var (from, weights) = _bands[b];
                var sum = 0f;
                for (var i = 0; i < weights.Length; i++) sum += weights[i] * (re[from + i] * re[from + i] + im[from + i] * im[from + i]);
                result[t * Bands + b] = MathF.Log(_nemo ? sum + 1f / (1 << 24) : MathF.Max(sum, 1.1920929e-7f));
            }
        }
        if (_nemo) Level(result, rows);
        return result;
    }

    void Level(float[] m, int rows)
    {
        for (var b = 0; b < Bands; b++)
        {
            double sum = 0, square = 0;
            for (var t = 0; t < rows; t++) sum += m[t * Bands + b];
            var mean = sum / rows;
            for (var t = 0; t < rows; t++) { var d = m[t * Bands + b] - mean; square += d * d; }
            var spread = Math.Sqrt(square / Math.Max(1, rows - 1)) + 1e-5;
            for (var t = 0; t < rows; t++) m[t * Bands + b] = (float)((m[t * Bands + b] - mean) / spread);
        }
    }

    /// <summary>Fast Fourier transform in place.</summary>
    static void Transform(float[] re, float[] im)
    {
        var shift = 32 - BitOperations.Log2(Size);
        for (var i = 0; i < Size; i++)
        {
            var j = (int)(Reverse((uint)i) >> shift);
            if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var half = 1; half < Size; half *= 2)
            for (var k = 0; k < half; k++)
            {
                var w = Turns[k * (Size / 2 / half)];
                for (var i = k; i < Size; i += half * 2)
                {
                    var j = i + half;
                    var (r, m) = (re[j] * w.R - im[j] * w.I, re[j] * w.I + im[j] * w.R);
                    (re[j], im[j]) = (re[i] - r, im[i] - m);
                    (re[i], im[i]) = (re[i] + r, im[i] + m);
                }
            }
    }

    static uint Reverse(uint x)
    {
        x = (x >> 1 & 0x55555555) | (x & 0x55555555) << 1;
        x = (x >> 2 & 0x33333333) | (x & 0x33333333) << 2;
        x = (x >> 4 & 0x0F0F0F0F) | (x & 0x0F0F0F0F) << 4;
        return BinaryPrimitives.ReverseEndianness(x);
    }
}
