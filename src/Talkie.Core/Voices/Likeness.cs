using System.Numerics;
using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// What was heard of one voice: a sum over all its moments, each worth the more the longer it was. Two of them can be put
/// together, and one can be taken out of the other again.
/// </summary>
public sealed class Heard
{
    /// <summary>In the directions in which voices differ, and the way the voice model says it.</summary>
    internal readonly float[] Sum, Raw;
    /// <summary>A sentence of two seconds is worth 1.3, a word a half, and what somebody says without a break never more than 1.9.</summary>
    public float Worth { get; internal set; }
    /// <summary>How long it was.</summary>
    public float Seconds { get; internal set; }
    /// <summary>How much of it had to be taken out of other voices.</summary>
    internal float Mixed { get; set; }

    internal Heard(int size, int raw) => (Sum, Raw) = (new float[size], new float[raw]);
    public Heard(Heard other) : this(other.Sum.Length, other.Raw.Length) => Add(other);

    public Heard Add(Heard other, float times = 1)
    {
        Worth += other.Worth * times;
        Seconds += other.Seconds * times;
        for (var i = 0; i < Sum.Length; i++) Sum[i] += other.Sum[i] * times;
        for (var i = 0; i < Raw.Length; i++) Raw[i] += other.Raw[i] * times;
        return this;
    }

    internal Heard Scale(float by)
    {
        Worth *= by;
        foreach (ref var v in Sum.AsSpan()) v *= by;
        foreach (ref var v in Raw.AsSpan()) v *= by;
        return this;
    }
}

/// <summary>
/// Tells how much more likely it is that two moments of speech come from one person than from two. The voice model only says
/// in which direction a voice lies. In which of these directions people really differ, how much one and the same voice
/// wanders from sentence to sentence, and how much more it does the shorter they are was learned from 32,000 people in 13
/// languages, with music, noise and other voices behind them. So a long sentence counts more than a word, and somebody of
/// whom little is known is not simply less alike.
/// </summary>
public sealed class Likeness
{
    readonly int _raw, _size;
    readonly float[] _mean, _turn, _apart;
    readonly float _wander, _short;
    /// <summary>How far people differ in each direction, and the middle of them all.</summary>
    internal float[] Apart => _apart;
    internal float[] Middle => _mean;
    /// <summary>
    /// A voice that was taken out of others is never quite the same: a word says as much as any other word, but a long
    /// sentence tells far less than one that was heard alone.
    /// </summary>
    const float Blur = .25f;

    public Likeness(string path)
    {
        using var from = new BinaryReader(File.OpenRead(path));
        (_raw, _size) = (from.ReadInt32(), from.ReadInt32());
        if (_raw is < 1 or > 4096 || _size is < 1 or > 4096) throw new InvalidDataException(path);
        (_wander, _short) = (from.ReadSingle(), from.ReadSingle());
        (_mean, _apart, _turn) = (new float[_raw], new float[_size], new float[_size * _raw]);
        foreach (var part in new[] { _mean, _apart, _turn }) from.BaseStream.ReadExactly(MemoryMarshal.AsBytes(part.AsSpan()));
    }

    public Heard Nothing => new(_size, _raw);

    float Worth(float seconds, float mixed) => 1 / (_wander + Blur * mixed + (_short - Blur / 2 * mixed) / seconds);

    /// <param name="print">Unit vector of <see cref="VoicePrints.Print"/> for so many seconds of speech.</param>
    /// <param name="mixed">1 for a voice that was taken out of others.</param>
    public Heard Take(ReadOnlySpan<float> print, float seconds, float mixed = 0)
    {
        var heard = new Heard(_size, _raw) { Worth = Worth(seconds, mixed), Seconds = seconds, Mixed = mixed };
        for (var i = 0; i < _raw; i++) heard.Raw[i] = print[i] * heard.Worth;
        Span<float> off = stackalloc float[_raw];
        for (var i = 0; i < _raw; i++) off[i] = heard.Raw[i] - _mean[i] * heard.Worth;
        for (var i = 0; i < _size; i++) heard.Sum[i] = Dot(_turn.AsSpan(i * _raw, _raw), off);
        return heard;
    }

    /// <summary>
    /// Another moment of the same sentence. All of them share the mood and the way in which it was said, so together they
    /// tell less about the voice than moments of different ones, which are simply added.
    /// </summary>
    public Heard Longer(Heard? sentence, Heard moment)
    {
        if (sentence == null) return moment;
        var seconds = sentence.Seconds + moment.Seconds;
        var mixed = (sentence.Mixed * sentence.Seconds + moment.Mixed * moment.Seconds) / seconds;
        var whole = new Heard(_size, _raw) { Worth = Worth(seconds, mixed), Seconds = seconds, Mixed = mixed };
        var (one, two) = (whole.Worth * sentence.Seconds / (seconds * sentence.Worth), whole.Worth * moment.Seconds / (seconds * moment.Worth));
        for (var i = 0; i < _size; i++) whole.Sum[i] = one * sentence.Sum[i] + two * moment.Sum[i];
        for (var i = 0; i < _raw; i++) whole.Raw[i] = one * sentence.Raw[i] + two * moment.Raw[i];
        return whole;
    }

    static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count) sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        var rest = Vector.Sum(sum);
        for (; i < a.Length; i++) rest += a[i] * b[i];
        return rest;
    }

    /// <summary>How well all of this fits one voice, whoever it may be (logarithm of a likelihood).</summary>
    public float Fit(Heard one, Heard? two = null)
    {
        var worth = one.Worth + (two?.Worth ?? 0);
        if (worth <= 0) return 0;
        float good = 0;
        var room = 1.0;
        for (var i = 0; i < _size; i++)
        {
            var s = two == null ? one.Sum[i] : one.Sum[i] + two.Sum[i];
            var wide = 1 + _apart[i] * worth;
            good += s * s * _apart[i] / wide;
            // Products instead of logarithms: this runs thousands of times after every sentence.
            room *= wide;
            if (room > 1e250) { good -= (float)Math.Log(room); room = 1; }
        }
        return .5f * (good - (float)Math.Log(room));
    }

    /// <summary>One voice rather than two? Zero = cannot be told, 3 = twenty times more likely, -3 = twenty times less.</summary>
    public float Same(Heard one, Heard two) => Fit(one, two) - Fit(one) - Fit(two);
}
