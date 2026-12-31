using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// A window that is out of sight is brought up to date only about once a second. What it shows then is true at that moment
/// and no longer: much too seldom to say when somebody begins, but it tells whose voice it was that was heard just then.
/// </summary>
public sealed partial class VoiceRouter
{
    /// <summary>Frames from a voice to its sign, and how many before and after that moment have to belong to the same words.</summary>
    const int Later = 9, Around = 3;

    sealed record Glance(long Frame, Voice[] Shown);

    /// <summary>Those whose words have not been passed on yet.</summary>
    readonly List<Glance> _glances = [];

    /// <summary>At this very moment exactly these people are shown as speaking.</summary>
    public void Glimpse(IReadOnlyCollection<ulong> speaking)
    {
        if (_live || _closed || _now < Later + Around) return;
        var g = new Glance(_now - Later, [.. _people.Where(p => speaking.Contains(p.Id))]);
        _glances.Add(g);
        if (_crowd.Count == 0) Behold();
        if (_apart is not { Ready: true } || _now - _lastLoud > 10) return;
        if (_crowd.Count == 0) Meet(g);
        if (_crowd.Count > 0) Join(g);
    }

    /// <summary>One voice has the floor, but somebody else is shown beside it.</summary>
    void Meet(Glance g)
    {
        if (_turn is not { Owner: { } owner, Over: false } || !g.Shown.Contains(owner) || !g.Shown.Any(p => p != owner && Audible(p))) return;
        if (_resumed >= 0) Resume(true);
        if (_turn.Owner == owner) Overlap();
    }

    /// <summary>Whoever is shown and is not known to be one of the crowd belongs to it.</summary>
    void Join(Glance g)
    {
        List<Voice> missing = [.. g.Shown.Where(p => !_crowd.Exists(q => q.Turn.Owner == p))];
        if (missing.Count == 0) return;
        if (_crowd.FindAll(q => q.Turn.Owner == null) is { Count: > 0 } unnamed)
        {
            // Two of them could be either.
            if (unnamed is [var one] && missing is [var only] && one.Began <= g.Frame && !(one.Turn.Voice is { } voice && prints.Same(only.Id, voice) < -3)) Name(one.Turn, only);
            return;
        }
        // Perhaps only a name was wrong: somebody who has never been shown is not shown now either.
        if (missing is [var other] && _crowd.FindAll(q => q.Quiet < 10 && q.Began <= g.Frame && !q.Turn.Sure && !Seen(q, g)) is [var wrong])
        {
            Weigh(wrong.Turn, 15);
            if (wrong.Turn.Voice is { } heard && prints.Same(other.Id, heard) > prints.Same(wrong.Turn.Owner!.Id, heard) - 3) { Name(wrong.Turn, other); return; }
        }
        foreach (var who in missing.Where(Audible).Take(AtOnce - _crowd.Count))
        {
            // They have begun since the window was looked at before. What they got already is not given twice.
            var began = Before(Math.Max(0, g.Frame - Back), _now);
            var turn = new Turn { NextCheck = 14, From = began, Began = Ago(_now - began) };
            Unnamed(turn);
            Name(turn, who);
            Enter(turn, began, After(began, t => t.Owner == who));
        }
    }

    /// <summary>What was shown while somebody spoke, as odds that it was this person.</summary>
    static double Shown(List<Glance> seen, Voice who) => Math.Exp(Math.Clamp(seen.Sum(g => g.Shown.Contains(who) ? 2 : -3), -12, 12));

    /// <summary>Everything that was shown fits this person, and nobody else.</summary>
    bool Proven(Turn turn, Voice who) => turn.Seen.Count > 0 && turn.Seen.TrueForAll(g => g.Shown.Contains(who)) && _people.TrueForAll(p => p == who || turn.Seen.Exists(g => !g.Shown.Contains(p)));

    /// <summary>What was said since that frame turned out to be somebody else's, so what was shown then belongs to them as well.</summary>
    void Unsee(Turn turn, long since)
    {
        foreach (var g in turn.Seen.FindAll(g => g.Frame + Around >= since))
        {
            turn.Seen.Remove(g);
            if (!_glances.Contains(g)) _glances.Add(g);
        }
    }

    /// <summary>One voice has the floor: finds out whose words were heard when the window was looked at.</summary>
    void Behold()
    {
        for (var k = 0; k < _glances.Count; k++)
        {
            var g = _glances[k];
            _glances.RemoveAt(k--);
            if (g.Frame - Around < Oldest || _turns[g.Frame % History] is not { } turn || turn == Shared || turn.Target == 0) continue;
            var loud = 0;
            for (var i = g.Frame - Around; i <= g.Frame + Around; i++) if (_loud[i % History] && _turns[i % History] == turn) loud++;
            if (loud < 5) continue;
            turn.Seen.Add(g);
            if (turn == _turn) Check(g);
        }
    }

    /// <summary>Do the words that are being said now fit what was shown?</summary>
    void Check(Glance g)
    {
        var turn = _turn;
        // Words after a pause: this may settle who goes on.
        if (_resumed >= 0) { if (g.Frame >= _resumed) Resume(false); return; }
        if (turn.Owner is not { } owner || g.Shown.Length > 0 && !g.Shown.Contains(owner) && !turn.Seen.Exists(s => s.Shown.Contains(owner))) { Judge(turn); return; }
        if (g.Shown.Length == 0 || g.Shown.Contains(owner) || turn.Recent.Count < 15 * Frame) return;
        // It was the owner before, so somebody else has taken over since.
        var before = turn.Seen.FindLast(s => s.Shown.Contains(owner))!.Frame;
        var (best, sure, _) = Who(prints.Hear(CollectionsMarshal.AsSpan(turn.Recent)[^Math.Min(25 * Frame, turn.Recent.Count)..]), turn, .9, turn.Seen.FindAll(s => s.Frame > before));
        if (best == null || best == owner || sure <= .8) return;
        var (since, paused) = Taken(before + 1, g.Frame - Around);
        Switch(best, Exactly(best, since, paused ? Rested : 1, before + 1, g.Frame - Around));
    }

    /// <summary>Since when somebody has been speaking who took over between those two frames: after a pause, if there was one.</summary>
    (long Since, bool Paused) Taken(long after, long before)
    {
        var (best, most, quiet) = (Math.Max(after, before - 10), 1, 0);
        for (var i = Math.Max(after, Oldest); i <= before; i++)
        {
            if (!_loud[i % History]) { quiet++; continue; }
            if (quiet > most) (best, most) = (i, quiet);
            quiet = 0;
        }
        return (best, most >= 5);
    }

    /// <summary>The end of the longest pause of a voice between those two frames.</summary>
    static long Paused(Part q, long after, long before)
    {
        var (best, most, quiet) = (Math.Max(after, before - 10), 1, 0);
        for (var f = after; f <= before; f++)
        {
            var slot = (int)(f % History);
            if (q.Trace.At[slot] != f || q.Trace.Power[slot] <= Loud * Loud) { quiet++; continue; }
            if (quiet > most) (best, most) = (f, quiet);
            quiet = 0;
        }
        return best;
    }

    /// <summary>The same for several voices, as soon as they are apart.</summary>
    void Behold(Piece p)
    {
        for (var k = 0; k < _glances.Count; k++)
        {
            var g = _glances[k];
            if (g.Frame + Around >= p.To) continue;
            _glances.RemoveAt(k--);
            if (g.Frame - Around < Oldest) continue;
            foreach (var q in _crowd.ToArray())
            {
                var loud = 0;
                for (var f = g.Frame - Around; f <= g.Frame + Around; f++)
                {
                    var slot = (int)(f % History);
                    if (q.Trace.At[slot] == f ? q.Trace.Power[slot] > Loud * Loud && Heard(q.Trace, f, p.Until) : _loud[slot] && Same(_turns[slot], q.Turn)) loud++;
                }
                if (loud < 5 || q.Turn.Seen.Contains(g)) continue;
                q.Turn.Seen.Add(g);
                if (g.Shown.Length == 0 || q.Turn.Owner is { } o && g.Shown.Contains(o)) continue;
                q.Since = Paused(q, Math.Max(q.First, (q.Turn.Seen.FindLast(s => q.Turn.Owner is { } before && s.Shown.Contains(before))?.Frame ?? -1) + 1), g.Frame - Around);
                // Everybody who is shown has a voice of their own already, and a sign is never that late: nothing but an echo of them.
                if (g.Frame - q.Since >= 15 && g.Shown.All(v => _crowd.Exists(k => k != q && k.Turn.Owner == v)))
                {
                    Undo(q, Math.Max(q.Since, q.First));
                    Leave(q);
                    Remember(q.Turn);
                }
                // It was the owner before, so somebody else has taken their place since.
                else if (Seen(q, g)) Replace(q, p);
                else (q.Turn.Settled, q.Turn.NextCheck) = (false, 0);
            }
        }
    }

    /// <summary>Whether the owner of a voice is shown now, or was shown before while it spoke.</summary>
    static bool Seen(Part q, Glance now) => q.Turn.Owner is { } o && (now.Shown.Contains(o) || q.Turn.Seen.Exists(s => s.Shown.Contains(o)));
}
