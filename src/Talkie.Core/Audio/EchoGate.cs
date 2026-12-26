using System.Diagnostics;

namespace Talkie.Audio;

/// <summary>
/// Keeps what the loudspeakers play from being taken for the user's words. With headphones nothing of it reaches the
/// microphone, and then nothing is touched. With loudspeakers it learns how loud the room returns the sound, and passes
/// on only what is clearly louder than that: somebody talking right at the microphone.
/// </summary>
/// <param name="clock">Seconds, for tests.</param>
public sealed class EchoGate(Func<double>? clock = null)
{
    const int Block = 320, Rate = 16000;                     // 20 ms
    const int Lags = 20, Tail = 9, Ring = 256;               // how late the echo may start, and how long the room keeps it
    const int Window = 200, Enough = 60;                     // blocks with sound from the loudspeakers that are looked at, and needed
    const int Patience = 150;                                // blocks that wait for the first decision at most
    const float Quiet = 1e-8f;                               // -80 dB
    /// <summary>How alike microphone and loudspeakers rise and fall. Measured with speech: echoes reach .9 to .99, two people taking turns never .82.</summary>
    const double Echoes = .88;
    /// <summary>The same for the first seconds, in which little was heard yet and chance plays a bigger part.</summary>
    const double Sure = .95;
    const double Margin = 6;                                 // times the power of the expected echo, 8 dB

    readonly Func<double> _clock = clock ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
    readonly Lock _gate = new();
    readonly float[] _played = new float[Ring]; readonly long[] _playedAt = new long[Ring];
    float _lastPlayed, _lastHeard, _noise = 1e-3f;
    readonly short[] _open = new short[Block]; int _filled;

    // What the microphone heard while the loudspeakers were on, next to what they had played before.
    readonly float[] _heard = new float[Window]; readonly float[][] _before = [.. Enumerable.Range(0, Window).Select(_ => new float[Lags + Tail])];
    int _next, _count, _since;
    int _lag = 3, _strange, _silent; double _room;
    enum Echo { Unknown, None, Heard }
    Echo _echo;
    /// <summary>Blocks held back until it is clear whether they belong to the user.</summary>
    readonly List<Piece> _held = [];
    readonly Queue<(short[] Pcm, bool Mine)> _waiting = new();
    int _opened;

    /// <summary>The microphone hears the loudspeakers.</summary>
    public bool Active { get { lock (_gate) return _echo == Echo.Heard; } }

    /// <summary>Sound that is going to the loudspeakers now.</summary>
    public void Played(ReadOnlySpan<short> pcm)
    {
        lock (_gate)
        {
            // Loopback says nothing at all while nothing plays, so the time of arrival tells where a piece belongs.
            var end = (long)(_clock() * Rate / Block); var blocks = Math.Max(1, (pcm.Length + Block / 2) / Block);
            for (var i = 0; i < blocks; i++)
            {
                var part = pcm[Math.Min(pcm.Length, i * Block)..Math.Min(pcm.Length, i == blocks - 1 ? pcm.Length : (i + 1) * Block)];
                if (part.Length == 0) continue;
                var at = end - blocks + 1 + i; var slot = (int)(at % Ring); var power = Power(part, ref _lastPlayed);
                _played[slot] = _playedAt[slot] == at ? Math.Max(_played[slot], power) : power;
                _playedAt[slot] = at;
            }
        }
    }

    /// <summary>Takes microphone sound and hands on what is the user's; the rest becomes silence, so that time stays right.</summary>
    public void Heard(ReadOnlySpan<short> pcm, AudioCapture.DataHandler pass)
    {
        while (pcm.Length > 0)
        {
            var n = Math.Min(Block - _filled, pcm.Length);
            pcm[..n].CopyTo(_open.AsSpan(_filled)); pcm = pcm[n..];
            if ((_filled += n) < Block) return;
            _filled = 0;
            // Several blocks can arrive at once; the last one is from now.
            Take(pcm.Length / Block, pass);
        }
    }

    /// <param name="Before">What the loudspeakers had played, or null while they were silent.</param>
    sealed record Piece(short[] Pcm, float Heard, float Noise, float[]? Before);

    void Take(int behind, AudioCapture.DataHandler pass)
    {
        Piece[] ready;
        lock (_gate)
        {
            var now = (long)(_clock() * Rate / Block) - behind; var heard = Power(_open, ref _lastHeard);
            // The microphone's own hiss: the quietest moments, slowly forgotten.
            _noise = Math.Clamp(Math.Min(heard, _noise * 1.01f), 1e-9f, 1e-3f);
            var before = _before[_next]; var loudest = 0f;
            for (var k = 0; k < before.Length; k++) { var slot = (int)((now - k + Ring) % Ring); before[k] = _playedAt[slot] == now - k ? _played[slot] : 0; loudest = Math.Max(loudest, before[k]); }
            var piece = new Piece([.. _open], heard, _noise, loudest < Quiet ? null : [.. before]);
            if (piece.Before != null)
            {
                _heard[_next] = heard; _next = (_next + 1) % Window; _count = Math.Min(_count + 1, Window);
                if (++_since >= 15 && _count >= Enough) { _since = 0; Learn(); }
            }
            _silent = piece.Before == null ? _silent + 1 : 0;
            // Until it is known whether there is an echo at all, words wait instead of getting lost. Once the loudspeakers are silent, waiting would teach nothing.
            if (_echo == Echo.Unknown && (piece.Before != null || _held.Count > 0 && _silent < 25) && _held.Count < Patience) { _held.Add(piece); return; }
            ready = [.. _held, piece];
            _held.Clear();
        }
        foreach (var piece in ready) Forward(piece, pass);
    }

    void Forward(Piece piece, AudioCapture.DataHandler pass)
    {
        var wait = _echo == Echo.Heard && piece.Before != null;
        var mine = !wait || piece.Heard > Margin * _room * Expected(piece.Before!, _lag) && piece.Heard > 5 * piece.Noise;
        if (!wait && _waiting.Count == 0) { pass(piece.Pcm); return; }
        // A single loud block is a clap or an uneven echo. Three in five are speech, and then their start comes along.
        _waiting.Enqueue((piece.Pcm, mine));
        if (_waiting.Count(w => w.Mine) >= 3) _opened = 12;
        if (_waiting.Count < 5 && wait) return;
        do
        {
            var (block, own) = _waiting.Dequeue();
            pass(own && !wait || _opened > 0 ? block : new short[Block]);
            _opened = Math.Max(0, _opened - 1);
        } while (!wait && _waiting.Count > 0);
    }

    /// <summary>What the loudspeakers played around that long ago; a room lets every sound fade.</summary>
    static double Expected(float[] before, int lag)
    {
        double most = 0, keep = 1;
        for (var k = Math.Max(0, lag - 1); k < lag + Tail; k++) { most = Math.Max(most, before[k] * keep); if (k > lag) keep *= .55; }
        return most;
    }

    static readonly double[] Hidden = [1e-5, 1e-3, 1e-2, 1e-1];

    /// <summary>Does the microphone rise and fall with the loudspeakers, how much later, and how loud?</summary>
    void Learn()
    {
        var (best, at) = (0.0, _lag); Span<double> y = stackalloc double[_count]; Span<double> x = stackalloc double[_count]; Span<double> z = stackalloc double[_count];
        for (var i = 0; i < _count; i++) y[i] = Math.Log(_heard[i] + 1e-10);
        for (var lag = 0; lag < Lags; lag++)
        {
            var top = 0.0;
            for (var i = 0; i < _count; i++) top = Math.Max(top, x[i] = Expected(_before[i], lag));
            // A faint echo disappears in the hiss of the microphone, so quiet moments may look alike there.
            foreach (var hidden in Hidden)
            {
                for (var i = 0; i < _count; i++) z[i] = Math.Log(x[i] + top * hidden);
                var alike = Correlation(z, y);
                if (alike > best + .01) (best, at) = (alike, lag);
            }
        }
        if (_echo != Echo.Heard)
        {
            if (best < (_count < Window ? Sure : Echoes)) { if (best < .6 || _count >= 2 * Enough) _echo = Echo.None; return; }
        }
        else
        {
            // While the user talks as well nothing can be learned. If it never looks like an echo any more, headphones were put on.
            _strange = best < .5 ? _strange + 1 : 0;
            if (_strange >= 20) { _echo = Echo.None; return; }
            if (best < .7 || Math.Abs(at - _lag) > 2 && best < Echoes) return;
        }
        _strange = 0;
        // Moments in which the user talks as well are louder than the echo alone, so the lower half counts.
        var ratios = new List<double>();
        for (var i = 0; i < _count; i++) if (Expected(_before[i], at) is var e && e > Quiet && _heard[i] > 3 * _noise) ratios.Add(_heard[i] / e);
        if (ratios.Count < Enough / 4) return;
        ratios.Sort();
        (_lag, _room, _echo) = (at, ratios[ratios.Count * 45 / 100], Echo.Heard);
    }

    static double Correlation(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double mx = 0, my = 0, xy = 0, xx = 0, yy = 0;
        for (var i = 0; i < x.Length; i++) { mx += x[i]; my += y[i]; }
        mx /= x.Length; my /= x.Length;
        for (var i = 0; i < x.Length; i++) { var (a, b) = (x[i] - mx, y[i] - my); xy += a * b; xx += a * a; yy += b * b; }
        return xx < 1e-6 || yy < 1e-6 ? 0 : xy / Math.Sqrt(xx * yy);
    }

    /// <summary>Without the lowest tones, which small loudspeakers do not play and rooms hum with.</summary>
    static float Power(ReadOnlySpan<short> pcm, ref float last)
    {
        var sum = 0f;
        foreach (var s in pcm) { var x = s / 32768f; var d = x - .9f * last; last = x; sum += d * d; }
        return sum / pcm.Length;
    }
}
