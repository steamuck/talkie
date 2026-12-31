using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// A third person joins two who talk already. Without signs nobody says so. But the network gives everybody only what is
/// theirs, and so the voice of the third one is in what is left over.
/// </summary>
public sealed partial class VoiceRouter
{
    /// <summary>Frames of speech after which somebody else is believed to be there, and the same for a voice that is known.</summary>
    const int Unclaimed = 20, Interjected = 12;
    /// <summary>More voices than this at once are too much for the computer.</summary>
    const int AtOnce = 4;

    /// <summary>What nobody got.</summary>
    readonly Trace _rest = new();
    /// <summary>Tells a voice from music.</summary>
    IEars? _restEars;
    long _restHeard = -1000;
    readonly bool[] _spoke = new bool[History];

    /// <summary>What nobody got in this piece, and whether somebody is speaking in it.</summary>
    void Remains(Piece p)
    {
        if (_live || _apart is not { Ready: true } a) return;
        var last = p.Runs[^1];
        for (var i = p.Known; i < Reach; i++) p.Mix[i] -= last.Sound1[i] + last.Sound2[i];
        Found(p, _rest, p.Mix);

        _restEars ??= a.Ears();
        if (_restHeard != p.From - 1) _restEars.Forget();
        for (_restHeard = p.From; _restHeard < p.To; _restHeard++)
        {
            var speech = _restEars.Hear(_rest.Sound.AsSpan((int)(_restHeard % History) * Frame, Frame)).None < .5f;
            if (_restHeard >= WhoSpeaks.Late) _spoke[(_restHeard - WhoSpeaks.Late) % History] = speech;
        }
        _restHeard--;
    }

    void Newcomer(Piece p)
    {
        if (_live || _apart is not { Ready: true }) return;
        long first = -1;
        var n = 0;
        _spoken.Clear();
        for (var f = Math.Max(0, p.To - 60); f < p.To - WhoSpeaks.Late; f++)
        {
            if (!_spoke[f % History] || !Left(f, p.Until)) continue;
            if (first < 0) first = f;
            n++;
            foreach (var v in _rest.Sound.AsSpan((int)(f % History) * Frame, Frame)) _spoken.Add((short)Math.Clamp(v * 32768f, short.MinValue, short.MaxValue));
        }
        if (n < Interjected || _crowd.Count is 0 or >= AtOnce) return;
        // Everybody in the call is speaking already: it is something else.
        var free = _people.Where(v => !_crowd.Exists(q => q.Turn.Owner == v)).ToList();
        if (!program && free.Count == 0) return;
        // The network does not find everything. What is missing of somebody who has a place already is no other voice.
        var heard = prints.Hear(CollectionsMarshal.AsSpan(_spoken));
        float missing = Most(_crowd.Select(Known)), other = Most(free.Select(v => prints.Of(v.Id)));
        if (missing > Math.Max(3, other) || n < Unclaimed && other < 5) return;
        float Most(IEnumerable<Heard?> voices) => voices.OfType<Heard>().Where(v => v.Worth > .8f).Select(v => prints.Likeness.Same(v, heard)).DefaultIfEmpty().Max();

        var began = Math.Max(0, first - 5);
        var turn = new Turn { NextCheck = 14, From = began, Began = Ago(_now - began) };
        Unnamed(turn);
        if (!program && free is [{ Stranger: false } only] && _crowd.TrueForAll(q => q.Turn.Owner != null)) Name(turn, only);
        Enter(turn, began, began, true);
        Move(_rest, _crowd[^1].Trace, began, p.Until);
        Array.Fill(_rest.At, -1);
    }

    /// <summary>
    /// Whoever begins while the last word of another one is still being said is in what is left over until they get the place
    /// of the other one: since when?
    /// </summary>
    long Before(long since, long until)
    {
        var first = since;
        for (long f = since - 1, gap = 0; f >= Math.Max(Oldest, since - 100) && gap < 5; f--) if (_spoke[f % History] && Left(f, until)) (first, gap) = (f, 0); else gap++;
        return first;
    }

    /// <summary>Whether around that frame far more was left over than the network usually forgets.</summary>
    bool Left(long frame, long until)
    {
        float rest = 0, all = 0;
        for (var f = Math.Max(0, frame - 4); f < Math.Min(until, frame + 5); f++)
        {
            var slot = f % History;
            if (_rest.At[slot] == f) rest += _rest.Power[slot];
            all += _power[slot];
        }
        return rest > all * .1f && rest > 9 * Loud * Loud;
    }
}
