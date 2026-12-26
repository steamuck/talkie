using System.Numerics;

namespace Talkie.Discord;

/// <summary>
/// Takes Discord's mixed stereo output apart into one voice per person. Discord says who is speaking, and every person
/// was given a slightly different place between left and right. Two people at once are then two unknowns in two
/// channels, which has an exact solution; with three or more, each frequency goes to those who dominate around it.
/// </summary>
public sealed class VoiceSplitter
{

    const int Size = 512, Hop = Size / 2, Bins = Size / 2 + 1;
    // 400 ms are kept because Discord reports a speaker slightly after the first sound.
    const int History = 25, Hold = 16, Settled = 10, Known = 15;
    const double Inseparable = .06;

    sealed class Voice(ulong user, double angle)
    {
        public readonly ulong User = user;
        /// <summary>Direction of the voice in the left/right plane: 45° is the middle.</summary>
        public double Angle = angle;
        public bool Active;
        public long Since = long.MaxValue, Until = long.MinValue, Fed = -1;
        public readonly float[] Tail = new float[Hop];
        public double Ll, Rr, Lr;
        public int Heard;
    }

    readonly Lock _gate = new();
    readonly List<Voice> _voices = [];
    readonly VoiceHandler _output;
    readonly float[] _window = [.. Enumerable.Range(0, Size).Select(i => MathF.Sqrt(.5f - .5f * MathF.Cos(2 * MathF.PI * i / Size)))];
    readonly float[] _left = new float[Size], _right = new float[Size];
    readonly Complex[][] _l = [.. Enumerable.Range(0, History).Select(_ => new Complex[Bins])], _r = [.. Enumerable.Range(0, History).Select(_ => new Complex[Bins])];
    readonly Voice[][] _present = [.. Enumerable.Range(0, History).Select(_ => Array.Empty<Voice>())];
    readonly Complex[] _work = new Complex[Size];
    readonly short[] _pcm = new short[Hop];
    int _fill;
    long _hop = -1;

    public VoiceSplitter(VoiceHandler output) => _output = output;

    /// <summary>False once the voices turned out to come from the same direction, so simultaneous speech stays mixed.</summary>
    public bool Separates { get; private set; } = true;

    public void Place(ulong user, double left, double right)
    {
        var angle = Math.Atan2(right, left);
        lock (_gate)
        {
            if (_voices.Find(v => v.User == user) is { } known) { (known.Angle, known.Heard, known.Ll, known.Rr, known.Lr) = (angle, 0, 0, 0, 0); return; }
            _voices.Add(new Voice(user, angle));
        }
    }

    public void Remove(ulong user) { lock (_gate) _voices.RemoveAll(v => v.User == user); }

    public void Speaking(ulong user, bool active)
    {
        lock (_gate)
        {
            if (_voices.Find(v => v.User == user) is not { } v || v.Active == active) return;
            v.Active = active;
            if (active) { if (v.Until < _hop || _voices.Exists(w => w != v && w.Active)) v.Since = _hop; }
            else v.Until = _hop + Hold;
        }
    }

    /// <summary>16 kHz, left and right interleaved.</summary>
    public void Push(ReadOnlySpan<short> stereo)
    {
        lock (_gate)
            for (var i = 0; i + 1 < stereo.Length; i += 2)
            {
                _left[Hop + _fill] = stereo[i] / 32768f;
                _right[Hop + _fill] = stereo[i + 1] / 32768f;
                if (++_fill < Hop) continue;
                _fill = 0;
                Step();
                _left.AsSpan(Hop).CopyTo(_left);
                _right.AsSpan(Hop).CopyTo(_right);
            }
    }

    void Step()
    {
        var n = ++_hop;
        var slot = (int)(n % History);
        // Both real channels fit into one complex transform.
        for (var i = 0; i < Size; i++) _work[i] = new Complex(_left[i] * _window[i], _right[i] * _window[i]);
        Fourier.Transform(_work, false);
        for (var k = 0; k < Bins; k++)
        {
            Complex a = _work[k], b = Complex.Conjugate(_work[(Size - k) % Size]);
            _l[slot][k] = (a + b) / 2;
            _r[slot][k] = (a - b) / new Complex(0, 2);
        }
        var speaking = _voices.Where(v => v.Active || v.Until >= n).ToArray();
        _present[slot] = speaking;
        Learn(speaking, slot, n);
        foreach (var v in speaking)
            if (HasFloor(v, speaking)) for (var k = Math.Max(v.Fed + 1, Math.Max(0, n - History + 1)); k <= n; k++) Emit(v, k);
    }

    /// <summary>
    /// Voices from the same direction cannot be taken apart, so only one of them is passed on: whoever started first.
    /// The next one gets the kept history as well and does not lose the first words.
    /// </summary>
    static bool HasFloor(Voice v, Voice[] speaking)
    {
        foreach (var w in speaking)
            if (w != v && w.Active && Math.Abs(Math.Sin(w.Angle - v.Angle)) <= Inseparable && (!v.Active || w.Since < v.Since)) return false;
        return true;
    }

    /// <summary>While somebody talks alone, the true direction can be measured; Discord's own pan law need not be known.</summary>
    void Learn(Voice[] speaking, int slot, long n)
    {
        if (speaking is not [{ Active: true } v] || n - v.Since < Settled) return;
        for (var back = 1; back < Settled; back++) if (_present[(int)((n - back + History) % History)] is not [var other] || other != v) return;
        double ll = 0, rr = 0, lr = 0;
        for (var k = 3; k < Bins; k++)
        {
            Complex l = _l[slot][k], r = _r[slot][k];
            ll += l.Real * l.Real + l.Imaginary * l.Imaginary;
            rr += r.Real * r.Real + r.Imaginary * r.Imaginary;
            lr += l.Real * r.Real + l.Imaginary * r.Imaginary;
        }
        // Something else is playing as well when the two channels are not copies of one signal.
        var (sum, spread) = (ll + rr, Math.Sqrt((ll - rr) * (ll - rr) + 4 * lr * lr));
        if (sum < 1e-3 || (sum - spread) > .02 * sum) return;
        (v.Ll, v.Rr, v.Lr) = (v.Ll * .97 + ll, v.Rr * .97 + rr, v.Lr * .97 + lr);
        if (++v.Heard < Known) return;
        v.Angle = .5 * Math.Atan2(2 * v.Lr, v.Ll - v.Rr);
        var measured = _voices.Where(x => x.Heard >= Known).ToList();
        Separates = measured.Count < 2 || measured.All(a => measured.All(b => a == b || Math.Abs(Math.Sin(a.Angle - b.Angle)) > Inseparable));
    }

    void Emit(Voice v, long n)
    {
        var slot = (int)(n % History);
        if (v.Fed < n - 1) Array.Clear(v.Tail);
        v.Fed = n;
        Complex[] l = _l[slot], r = _r[slot];
        // In a call between three, both others are always considered, which also covers speakers Discord has not announced
        // yet. That needs directions that were really heard: a wrong guess would hand one person's words to the other.
        var rivals = new List<Voice>();
        foreach (var w in _voices.Count <= 2 && _voices.All(x => x.Heard >= Known) ? (IEnumerable<Voice>)_voices : _present[slot])
        {
            if (w != v && Math.Abs(Math.Sin(w.Angle - v.Angle)) > Inseparable) rivals.Add(w);
        }
        double cos = Math.Cos(v.Angle), sin = Math.Sin(v.Angle);
        if (rivals.Count == 0) for (var k = 0; k < Bins; k++) _work[k] = l[k] * cos + r[k] * sin;
        else if (rivals.Count == 1)
        {
            var other = rivals[0].Angle;
            var scale = 1 / Math.Sin(other - v.Angle);
            double a = Math.Sin(other) * scale, b = -Math.Cos(other) * scale;
            for (var k = 0; k < Bins; k++) _work[k] = l[k] * a + r[k] * b;
        }
        else Crowd(v, rivals, l, r);

        for (var k = Bins; k < Size; k++) _work[k] = Complex.Conjugate(_work[Size - k]);
        Fourier.Transform(_work, true);
        for (var i = 0; i < Hop; i++)
        {
            var x = v.Tail[i] + (float)_work[i].Real * _window[i];
            v.Tail[i] = (float)_work[Hop + i].Real * _window[Hop + i];
            _pcm[i] = (short)Math.Clamp(x * .7f * 32768f, short.MinValue, short.MaxValue);
        }
        _output(v.User, _pcm);
    }

    /// <summary>
    /// Three or more at once: more voices than channels, so there is no exact answer. Speech fills only a few frequencies at
    /// a time, though. Starting from equal shares, every round gives each frequency to those who were strong around it.
    /// </summary>
    void Crowd(Voice v, List<Voice> rivals, Complex[] l, Complex[] r)
    {
        rivals.Add(v);
        var n = rivals.Count;
        if (_power.Length < n * (Bins + 2)) (_power, _smooth, _parts) = (new double[n * (Bins + 2)], new double[n * (Bins + 2)], new Complex[n * Bins]);
        Span<double> cos = stackalloc double[n], sin = stackalloc double[n];
        for (var i = 0; i < n; i++) (cos[i], sin[i]) = (Math.Cos(rivals[i].Angle), Math.Sin(rivals[i].Angle));
        Array.Fill(_smooth, 1);
        for (var round = 0; round < Rounds; round++)
        {
            for (var k = 0; k < Bins; k++)
            {
                double ll = 0, rr = 0, lr = 0;
                for (var i = 0; i < n; i++)
                {
                    var p = _smooth[i * (Bins + 2) + k + 1];
                    (ll, rr, lr) = (ll + p * cos[i] * cos[i], rr + p * sin[i] * sin[i], lr + p * cos[i] * sin[i]);
                }
                var floor = 1e-7 * (ll + rr) + 1e-30;
                (ll, rr) = (ll + floor, rr + floor);
                var det = ll * rr - lr * lr;
                Complex a = (l[k] * rr - r[k] * lr) / det, b = (r[k] * ll - l[k] * lr) / det;
                for (var i = 0; i < n; i++)
                {
                    var part = _smooth[i * (Bins + 2) + k + 1] * (a * cos[i] + b * sin[i]);
                    _parts[i * Bins + k] = part;
                    _power[i * (Bins + 2) + k + 1] = part.Real * part.Real + part.Imaginary * part.Imaginary;
                }
            }
            for (var i = 0; i < n; i++)
            {
                var row = _power.AsSpan(i * (Bins + 2), Bins + 2);
                (row[0], row[^1]) = (row[1], row[^2]);
                for (var k = 1; k <= Bins; k++) _smooth[i * (Bins + 2) + k] = .25 * row[k - 1] + .5 * row[k] + .25 * row[k + 1] + 1e-15;
            }
        }
        _parts.AsSpan((n - 1) * Bins, Bins).CopyTo(_work);
    }

    const int Rounds = 6;
    double[] _power = [], _smooth = [];
    Complex[] _parts = [];
}

/// <summary>Plain radix-2 transform; a few hundred per second cost next to nothing.</summary>
static class Fourier
{
    static readonly Dictionary<int, Complex[]> Roots = new() { [512] = [.. Enumerable.Range(0, 256).Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / 512))] };

    public static void Transform(Complex[] x, bool inverse)
    {
        var n = x.Length;
        var roots = Roots[n];
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1, step = n / len;
            for (var i = 0; i < n; i += len)
                for (var k = 0; k < half; k++)
                {
                    var w = roots[k * step];
                    var t = x[i + k + half] * (inverse ? Complex.Conjugate(w) : w);
                    x[i + k + half] = x[i + k] - t;
                    x[i + k] += t;
                }
        }
        if (inverse) for (var i = 0; i < n; i++) x[i] /= n;
    }
}
