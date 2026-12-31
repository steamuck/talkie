using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// The sound of a program: nobody says who speaks, there may be music behind the words, and mostly it is a single voice.
/// So everything goes straight to one line, as if there were no router, and on the side the voice is compared with itself.
/// Only when a second one has certainly been heard, the words are handed out like those of a call without signs.
/// </summary>
public sealed partial class VoiceRouter
{
    /// <summary>Everything a program plays, as long as there is only one voice in it.</summary>
    public const ulong Whole = 1UL << 61;

    readonly Turn _all = new() { Target = Whole };

    /// <summary>
    /// A piece of <see cref="Whole"/> was said by this person. It began and ended so many samples before the last ones.
    /// </summary>
    public event Action<ulong, int, int>? Moved;

    void Listen(int newest)
    {
        if (_ears == null && _apart is { Ready: true } a) _ears = a.Ears();
        if (_ears == null) { Give(_all, _newest); return; }
        for (var i = 0; i < Frame; i++) _sound[i] = _pcm[newest][i] / 32768f;
        var (none, more) = _ears.Hear(_sound);
        if (_crowd.Count == 0 && _people.Count == 1 && (_turn.Target == 0 || _turn.Over)) Rest();
        // With a single voice nothing has to wait.
        if (_turn == _all) Give(_all, _newest);
        if (_newest < WhoSpeaks.Late) return;
        _now = _newest - WhoSpeaks.Late;
        var slot = (int)(_now % History);
        (_loud[slot], _several[slot]) = (none < .5f && _power[slot] > 100, more > Some);
        if (_loud[slot]) _lastLoud = _now;
        if (_crowd.Count > 0) Crowded(); else if (_turn == _all) Watch(); else Guessed();
    }

    /// <summary>Only one voice, from the beginning or again: everything goes the short way.</summary>
    void Rest()
    {
        if (_all.Owner != _people[0] && (_all.Owner != null || _people[0].Id != 1)) Named?.Invoke(Whole, _people[0].Id);
        (_turn, _all.Owner, _quiet) = (_all, _people[0], 0);
        for (var i = Math.Max(0, _newest - WhoSpeaks.Late); i < _newest; i++) if (_turns[i % History] == null) Give(_all, i);
    }

    /// <summary>One voice so far. Is it still the same?</summary>
    void Watch()
    {
        var loud = _loud[_now % History];
        _quiet = loud ? 0 : _quiet + 1;
        if (loud)
        {
            if (_all.Words.Count == 0) _all.From = _now;
            _all.Words.AddRange(_pcm[_now % History]);
        }
        if (Many())
        {
            // The last words are already those of both.
            _all.Words.RemoveRange(Math.Max(0, _all.Words.Count - 14 * Frame), Math.Min(14 * Frame, _all.Words.Count));
            Note();
            if (_turn == _all) Overlap();
            return;
        }
        // Somebody else may take over after any pause.
        if (_all.Words.Count >= 75 * Frame || _all.Words.Count > 0 && _quiet >= 8) Note();
    }

    /// <summary>Keeps in mind how the last words sounded, and compares them with all before.</summary>
    void Note()
    {
        if (_all.Words.Count < 15 * Frame) { _all.Words.Clear(); return; }
        var piece = new Turn { Owner = _all.Owner, Target = Whole, From = _all.From, First = _all.From, Last = _now - _quiet, Began = Ago(_now - _all.From), Ended = Ago(_quiet), Voice = prints.Hear(CollectionsMarshal.AsSpan(_all.Words)) };
        piece.Bits.Add(new(piece.From, piece.Voice));
        _all.Words.Clear();
        Add(piece);
        Reconsider();
        if (_people.Count == 1) return;
        // There are two or more. Words of the others that can still be taken back get lines of their own, unless the user
        // has put them right already.
        var last = _said.Where(t => t.Target == Whole && t.From > Oldest + 3).Reverse().TakeWhile(t => t.Owner != _people[0] && !t.Sure).Reverse().ToList();
        if (last.Count == 0) { (_turn, _resumed) = (new() { Owner = _people[0], Target = Whole, Settled = true, Over = true, From = _now, Began = Ago(0) }, -1); TakeBack(_now + 1); return; }
        foreach (var t in _said.Where(t => t.Target == Whole && t.From >= last[0].From)) t.Target = 0;
        TakeBack(Math.Max(0, last[0].From - 3));
        List<Turn> turns = [];
        foreach (var (k, t) in last.Index())
        {
            long since = Math.Max(0, t.From - 3), until = k < last.Count - 1 ? last[k + 1].From - 3 : _now + 1;
            // Who sounds different begins a new line, even if it is not known yet that this is another voice.
            if (k == 0 || t.Bits[0].Set != last[k - 1].Bits[0].Set)
            {
                turns.Add(new() { Settled = true, From = since, Began = Ago(_now - since) });
                Unnamed(turns[^1]);
                if (t.Owner is { } who) Name(turns[^1], who);
            }
            for (var i = since; i < until; i++) { Give(turns[^1], i); if (_loud[i % History]) Hear(turns[^1], i); }
        }
        _turn = turns[^1];
        Weigh(_turn, 8);
        (_turn.NextCheck, _resumed, _odd) = (_turn.Length + 20, -1, false);
        _after.Clear();
        foreach (var t in turns.SkipLast(1)) Remember(t);
    }
}
