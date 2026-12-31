using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// Nobody says who speaks. Words are passed on at once, on a line without a name; the name follows as soon as the voice is
/// recognised. After a short pause inside a sentence somebody else may have taken over: then the words since that pause are
/// taken back and get a line of their own. And because every sentence makes the voices better known, the last minutes are
/// looked at once more, all together, whenever somebody has finished.
/// </summary>
public sealed partial class VoiceRouter
{
    /// <summary>As many of the last things that were said are compared with each other.</summary>
    const int Compared = 80;
    /// <summary>Speech since a pause after which it is not clear yet who goes on.</summary>
    readonly List<short> _after = [];
    int _gap, _nextAfter;
    /// <summary>Gets the next line, although at the moment nothing belongs to them.</summary>
    Voice? _coming;

    /// <summary>Frames of silence after which a new line begins. In a film nobody waits for an answer.</summary>
    int TurnEnd => program ? 60 : 30;

    void Guessed()
    {
        var (loud, gap) = (_loud[_now % History], _quiet);
        _quiet = loud ? 0 : _quiet + 1;
        if (_people.Count != 1 && !program) Overhear();
        var words = loud && _loud[(_now + History - 1) % History];
        if (_turn.Target == 0) { if (words) Begin(); return; }
        if (_turn.Over) { if (words) Begin(); else Give(_turn, _now); return; }

        // Tiny gaps are part of ordinary words.
        if (loud && gap >= 3 && _resumed < 0 && _turn.Length >= 10 && (_people.Count > 1 || program)) (_resumed, _gap, _nextAfter) = (_now, gap, 12);
        if (loud) { if (_resumed < 0) Hear(_turn, _now); else _after.AddRange(_pcm[_now % History]); }
        Give(_turn, _now);
        if (_glances.Count > 0) Behold();
        if ((_people.Count != 1 || program) && Many()) { if (_resumed >= 0) Resume(true); Overlap(); return; }
        var last = _quiet >= TurnEnd;
        if (_resumed >= 0) { if (last || _after.Count >= _nextAfter * Frame || _now - _resumed > 60) Resume(last || _now - _resumed > 60); }
        else if (loud && _turn.Length >= _turn.NextCheck)
        {
            var turn = _turn;
            if (turn is { Owner: { } who, Length: >= 45 }) Doubt(who);
            if (_turn == turn && !(turn.Settled && turn.Owner != null)) Judge(turn);
        }
        if (_news && _resumed < 0) { Reconsider(); Divide(); }
        if (!last) return;
        Finish();
        if (!program) { End(_turn); return; }
        Remember(_turn);
        _turn.Over = true;
    }

    /// <summary>Another 20 ms of speech.</summary>
    /// <param name="found">What the network found of it, if others spoke as well.</param>
    void Hear(Turn turn, long frame, short[]? found = null)
    {
        if (turn.Found != (found != null)) { Weigh(turn, 8); turn.Found = found != null; }
        // Somebody else may be heard in this place after a pause.
        else if (turn.Found && frame - turn.Last > 5) Weigh(turn, 15);
        var pcm = found ?? _pcm[frame % History];
        (turn.First, turn.Last) = (turn.First < 0 ? frame : turn.First, frame);
        if (turn.Words.Count == 0) turn.Fresh = frame;
        // The last moments may come once more, without the others.
        if (turn.Said.Count > 0 && turn.Said[^1] >= frame) turn.Said.RemoveAll(f => f >= frame);
        turn.Said.Add(frame);
        turn.Length++;
        turn.Words.AddRange(pcm);
        Keep(turn.Recent, pcm, 35);
        // What the network found may still turn out to be somebody else's.
        if (turn.Found) Weigh(turn, 125, 50); else Weigh(turn, 75);
    }

    void Begin()
    {
        (_turn, _resumed) = (new() { NextCheck = 14, From = _now, Began = Ago(0) }, -1);
        _after.Clear();
        // Only one other person: no question who it is.
        if (_people.Count == 1 && !program) (_turn.Owner, _turn.Target, _turn.Sure) = (_people[0], _people[0].Id, true); else Unnamed(_turn);
        var since = Math.Max(0, _now - 4);
        TakeBack(since);
        for (var i = since; i <= _now; i++)
        {
            Give(_turn, i);
            if (_loud[i % History]) Hear(_turn, i);
        }
    }

    void Unnamed(Turn turn)
    {
        // The words of a crowd may go on for longer than all other lines are used once.
        do _uses++; while (_crowd.Exists(q => IsSlot(q.Turn.Target) && Line(q.Turn.Target) == Line(_uses)));
        (turn.Target, turn.Owner) = (Slot | _uses, null);
        Named?.Invoke(turn.Target, 0);
    }

    void Name(Turn turn, Voice who)
    {
        if (turn.Owner == who) return;
        // It is known better now than when its pieces were compared.
        foreach (var b in turn.Bits) (b.Set, b.Whose) = (who, null);
        Call(turn, who);
    }

    void Call(Turn turn, Voice who)
    {
        if (turn.Owner == who) return;
        turn.Owner = who;
        if (who is { Stranger: true, Announced: false }) { who.Announced = true; StrangerHeard?.Invoke(who.Id); }
        if (IsSlot(turn.Target)) Named?.Invoke(turn.Target, who.Id);
        else if (turn.Target == Whole) Moved?.Invoke(who.Id, (int)(_newest - turn.First) * Frame, (int)(_newest - turn.Last) * Frame);
    }

    /// <summary>Somebody else has been speaking since that frame.</summary>
    void Switch(Voice? who, long since)
    {
        var next = new Turn { Settled = who != null, From = since, Began = Ago(_now - since), Solo = since };
        var said = new List<long>();
        for (var i = Math.Max(_turn.From, Oldest); i < (_resumed >= 0 ? _resumed : _now + 1); i++) if (_loud[i % History] && _turns[i % History] == _turn) said.Add(i);
        Cut(_turn, since, said);
        _resumed = -1;
        _after.Clear();
        // First what the window showed meanwhile goes with the words, or it would seem to have been shown for the one before.
        TakeBack(since);
        _coming = who;
        End(_turn);
        (_turn, _coming) = (next, null);
        Unnamed(next);
        if (who != null) Name(next, who);
        var gap = 0;
        for (var i = Math.Max(since, Oldest); i <= _now; i++)
        {
            Give(next, i);
            if (!_loud[i % History]) { gap++; continue; }
            if (gap >= 3) Weigh(next, 15);
            Hear(next, i);
            gap = 0;
        }
        (_odd, next.NextCheck) = (false, next.Length + (who == null ? 8 : 20));
    }

    void Finish()
    {
        if (_turn.Target == 0) return;
        if (_resumed >= 0) Resume(true);
        // Every piece that gets a line of its own may turn out to be the words of two people again.
        for (var k = 0; k < 4 && _turn.Target != Whole && !_turn.Sure; k++)
        {
            Weigh(_turn, 10);
            if (!_news) break;
            Reconsider();
            if (!Divide()) break;
        }
        if (_turn.Owner == null && _turn.Target != Whole) Judge(_turn, true);
        if (_turn.Owner != null) _previous = _turn.Owner;
    }

    /// <summary>
    /// Who said this, and how likely that is. Nobody means a voice that is not known yet: somebody in the list who has not
    /// spoken until now, or somebody new.
    /// </summary>
    /// <param name="goes">Who has just been speaking, and how likely it is that they go on.</param>
    /// <param name="seen">What the window showed meanwhile.</param>
    /// <param name="own">What was said before it, if that is not everything that is known of <paramref name="turn"/>.</param>
    (Voice? Best, double Sure, double Goes) Who(Heard heard, Turn turn, double goes = 0, List<Glance>? seen = null, Heard? own = null)
    {
        own ??= turn.Voice;
        var shown = seen is { Count: > 0 };
        var free = _people.Where(p => !_crowd.Exists(q => q.Turn != turn && q.Turn.Owner == p)).ToList();
        var others = Math.Max(1, free.Count - (goes > 0 ? 1 : 0));
        double all = 0, most = 0, same = 0, unknown = program ? .1 : .02;
        Voice? best = null;
        if (goes > 0 && turn.Owner == null) all = same = goes * Odds(own);
        foreach (var p in free)
        {
            var mine = p == turn.Owner && goes > 0;
            var before = (mine ? goes : (1 - goes) / others) * (shown ? Shown(seen!, p) : 1);
            if (!shown && !prints.Knows(p.Id) && !(mine && own != null)) { unknown += before; continue; }
            // What was said just now belongs to the voice as well.
            var odds = before * Odds(mine && own != null ? Else(p, turn) is { } known ? known.Add(own) : own : prints.Of(p.Id));
            all += odds;
            if (mine) same = odds;
            if (odds > most) (best, most) = (p, odds);
        }
        all += unknown;
        return unknown > most ? (null, unknown / all, same / all) : (best, most / all, same / all);

        double Odds(Heard? voice) => voice == null ? 1 : Math.Exp(Math.Clamp(prints.Likeness.Same(voice, heard), -40, 40));
    }

    /// <summary>All that is known about a voice besides these very words.</summary>
    Heard? Else(Voice who, Turn turn)
    {
        var all = prints.Of(who.Id);
        if (Together(turn.Bits.Where(b => b.Counted == who)) is { } own) all?.Add(own, -1);
        return all is { Worth: > .05f } ? all : null;
    }

    /// <summary>Whose voice is it? The more has been said, the clearer it is.</summary>
    void Judge(Turn turn, bool last = false)
    {
        turn.NextCheck = turn.Length + (turn.Length < 32 ? 6 : 14);
        if (turn.Length < 8) return; // a click, not a word
        var heard = turn.Words.Count >= 8 * Frame ? prints.Hear(CollectionsMarshal.AsSpan(turn.Words), turn.Found) : null;
        if (turn.Voice != null) heard = heard == null ? turn.Voice : prints.Likeness.Longer(turn.Voice, heard);
        if (heard == null) return;
        var (best, sure, _) = Who(heard, turn, 0, turn.Seen);
        if (best != null && sure > (turn.Owner == null ? .9 : .97)) Name(turn, best);
        turn.Settled = turn.Length >= 75 && turn.Owner != null;
        if (turn.Owner != null || turn.Length < 75 || last) return;
        // Somebody new who does not stop for a second: everything together may show who that is.
        Weigh(turn, 8);
        Reconsider();
    }

    /// <summary>So much speaks for a longer pause as the moment when somebody else begins.</summary>
    const float Rested = 6;

    /// <summary>Speech goes on after a short pause. Still the same person?</summary>
    void Resume(bool last)
    {
        var (since, frames) = (_resumed, _after.Count / Frame);
        if (frames >= 8)
        {
            if (_turn.Words.Count >= 8 * Frame) Weigh(_turn, 8);
            // People mostly go on themselves, the more so the shorter the pause.
            var (best, sure, goes) = Who(prints.Hear(CollectionsMarshal.AsSpan(_after)), _turn, _gap < 6 ? .97 : _gap < 15 ? .85 : .6, _turn.Seen.FindAll(g => g.Frame >= since));
            if (best != null && best != _turn.Owner && sure > .9) { Switch(best, _odd ? Exactly(best, _oddSince) : Exactly(best, since, Rested, 0, since)); return; }
            // Not the same person, but who it is only their next words can tell.
            if (goes < (frames < 20 ? .02 : .1)) { Switch(null, _odd ? Exactly(null, _oddSince) : since); return; }
            if (!last && goes < .8 && frames < 40) { _nextAfter = frames + 6; return; }
        }
        _resumed = -1;
        for (var i = 0; i < _after.Count; i += Frame) { _turn.Length++; Keep(_turn.Recent, CollectionsMarshal.AsSpan(_after).Slice(i, Frame), 35); }
        if (frames > 0) _turn.Last = _now - _quiet;
        if (_turn.Words.Count == 0) _turn.Fresh = since;
        for (var i = Math.Max(since, Oldest); i <= _now; i++) if (_loud[i % History] && (_turn.Said.Count == 0 || _turn.Said[^1] < i)) _turn.Said.Add(i);
        _turn.Words.AddRange(_after);
        _after.Clear();
        _turn.NextCheck = _turn.Length + (_turn.Owner == null ? 6 : _odd ? 12 : 20);
    }

    /// <summary>Somebody else may have taken over without any pause.</summary>
    void Doubt(Voice current)
    {
        _turn.NextCheck = _turn.Length + 15;
        if (_turn.Recent.Count < 30 * Frame) return;
        var (best, sure, goes) = Who(prints.Hear(CollectionsMarshal.AsSpan(_turn.Recent)[^Math.Min(35 * Frame, _turn.Recent.Count)..]), _turn, .95, _turn.Seen.FindAll(g => g.Frame > _now - 40));
        if (best == current || sure < .8) best = null;
        // It may be clear that this is not the same voice any more, but not yet whose it is.
        if (best == null && goes > .02) { _odd = false; return; }
        // One odd moment happens in every voice; two in a row do not.
        if (!_odd) { (_odd, _oddSince, _turn.NextCheck) = (true, _now - 15, _turn.Length + 12); return; }
        _odd = false;
        Switch(best, Exactly(best, _oddSince));
    }

    /// <summary>
    /// Somebody else has been speaking since about that frame. Since when exactly? They may have begun before a pause
    /// already, or without any.
    /// </summary>
    /// <param name="sure">How much speaks for that frame, and between which ones it certainly was.</param>
    long Exactly(Voice? who, long since, float sure = 0, long earliest = 0, long latest = long.MaxValue)
    {
        List<long> at = [];
        List<short> sound = [];
        for (var f = Math.Max(Math.Max(_turn.Solo, _turn.First), Math.Max(Oldest, since - 45)); f <= Math.Min(_now, since + 60); f++)
        {
            if (!_loud[f % History] || _turns[f % History] != _turn) continue;
            at.Add(f);
            sound.AddRange(_pcm[f % History]);
        }
        var (before, after) = (_turn.Owner is { } o && prints.Of(o.Id) is { Worth: > .8f } own ? own : _turn.Voice, who != null && prints.Of(who.Id) is { Worth: > .8f } theirs ? theirs : null);
        if (before == null || at.Count < 2 * Glimpsed || !at.Exists(f => f >= earliest && f <= latest)) return since;
        after ??= prints.Hear(CollectionsMarshal.AsSpan(sound)[^(Glimpsed * Frame)..]);
        return Border(at, sound, before, after, _power, f => f == since ? sure : f < earliest || f > latest ? -100 : 0);
    }

    // ---- all together --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Puts everything that was said in the last minutes in order anew: which pieces belong together, and whose they are.
    /// The first words of somebody may have been too few; the tenth sentence shows whose they were.
    /// </summary>
    void Reconsider()
    {
        _news = false;
        var lately = Lately();
        // An evening of videos has more voices than anybody can keep apart.
        if (program && _people.Count > 1) foreach (var gone in _people.Where(p => p != _coming && !Array.Exists(lately, t => t.Owner == p || t.Bits.Exists(b => b.Set == p))).ToList()) { Remove(gone.Id); prints.Forget(gone.Id); }
        Turn[] all = [.. lately.Where(t => t is { Sure: false, Target: not 0, Bits.Count: > 0 } && t.From >= _begun).TakeLast(Compared)];
        if (all.Length == 0 || _people.Count < 2 && !program) return;
        (int Line, Bit Bit, long Until)[] bits = [.. all.SelectMany((t, i) => t.Bits.Select((b, k) => (i, b, k + 1 < t.Bits.Count ? t.Bits[k + 1].From - 1 : Math.Max(t.Last, b.From))))];
        List<long>[] said = [.. bits.Select(b => all[b.Line].Said.FindAll(f => f >= b.Bit.From && f <= b.Until))];

        // First the voices of which something is certain, then all others with a name, then those of which too little was
        // heard until now. What is new begins on its own, or it would hardly ever be noticed that somebody is new.
        var (like, known) = (prints.Likeness, _people.Where(p => prints.Certain(p.Id) != null).ToList());
        List<Voice> sets = [.. known, .. bits.Select(b => b.Bit.Set).OfType<Voice>().Distinct().Except(known).OrderByDescending(_people.Contains)];
        var (named, next) = (sets.Count(_people.Contains), sets.Count);
        var at = new int[bits.Length];
        for (var i = 0; i < bits.Length; i++) at[i] = bits[i].Bit.Set is { } own ? sets.IndexOf(own) : i > 0 && bits[i - 1].Line == bits[i].Line ? at[i - 1] : next++;
        Turn[] sure = [.. lately.Where(t => t is { Sure: true, Owner: not null })];
        // Somebody of the list who has not been heard yet is as likely as anybody. Somebody who is not even in it is not.
        var unheard = _people.Where(p => !p.Stranger && !sets.Contains(p)).ToList();
        var puzzle = new Puzzle(like, [.. bits.Select(b => b.Bit.Voice)], [.. bits.Select(b => b.Line)], [.. known.Select(p => prints.Certain(p.Id)!)], named, unheard.Count > _people.Count(p => p.Stranger) ? 0 : 4, Beside, Suits);
        puzzle.Solve(at);

        // A group stays the voice that most of it was.
        var voices = new Dictionary<int, Voice>(known.Select((p, g) => KeyValuePair.Create(g, p)));
        foreach (var part in Enumerable.Range(0, bits.Length).Where(i => bits[i].Bit.Set != null).GroupBy(i => (Group: puzzle.At[i], Voice: bits[i].Bit.Set!)).OrderByDescending(Length))
            if (!voices.ContainsValue(part.Key.Voice)) voices.TryAdd(part.Key.Group, part.Key.Voice);
        var (fresh, shown) = (new List<Voice>(), new Dictionary<int, Voice?>());
        foreach (var group in puzzle.At.Distinct().Where(g => !Named(g)).OrderByDescending(g => Length(Of(g))).ToList())
        {
            // Something else may have told who that is.
            if (_people.Where(p => !voices.ContainsValue(p) && Of(group).Any(i => all[bits[i].Line].Owner == p)).MaxBy(p => Length(Of(group).Where(i => all[bits[i].Line].Owner == p))) is { } told) { voices[group] = told; continue; }
            var near = puzzle.Nearest(group, Named);
            var unlike = near < 0 ? float.MaxValue : -puzzle.Gain(near, group);
            // Single odd moments spread over the minutes are no other voice, a few sentences in a row are.
            var (enough, much) = unheard.Count > 0 ? (1f, 3) : (2.5f, 3 + 5 * Runs(group));
            if (unheard.Count == 1 && unlike > 2) { voices[group] = unheard[0]; unheard.Clear(); }
            else if (Length(Of(group)) > enough && unlike > much && _people.Count + fresh.Count < 40)
            {
                if (!voices.TryGetValue(group, out var s)) voices[group] = s = new(0) { Stranger = true };
                s.Id = _strangers + 1UL + (ulong)fresh.Count;
                fresh.Add(s);
            }
            else
            {
                voices.TryAdd(group, new(0) { Stranger = true });
                // Too little to be sure of. It is shown as whoever sounds most like it, but never as somebody else who talks meanwhile.
                if (unlike > much) near = puzzle.Nearest(group, g => Named(g) && !Of(group).Any(i => g < named && Suits(i, g) <= -Puzzle.Clash || Of(g).Any(j => Beside(i, j))));
                shown[group] = near < 0 ? null : voices[near];
            }
        }
        // The voice that was heard first keeps the first number.
        if (program && _people is [var one] && known.Count == 0 && Shown(puzzle.At[0]) is { } early && early != one)
        {
            foreach (var (g, v) in voices.ToList()) if (v == one) voices[g] = early; else if (v == early) voices[g] = one;
            foreach (var (g, v) in shown.ToList()) if (v == one) shown[g] = early; else if (v == early) shown[g] = one;
        }
        _strangers += (ulong)fresh.Count;
        _people.AddRange(fresh);

        foreach (var b in lately.SelectMany(t => t.Bits)) b.Counted = null;
        foreach (var p in _people) prints.Believe(p.Id, Sum(Enumerable.Range(0, bits.Length).Where(i => voices[puzzle.At[i]] == p)));
        Voice?[] had = [.. bits.Select(b => b.Bit.Whose)];
        for (var i = 0; i < bits.Length; i++) (bits[i].Bit.Set, bits[i].Bit.Whose, bits[i].Bit.Counted) = (voices[puzzle.At[i]], Shown(puzzle.At[i]), Named(puzzle.At[i]) ? voices[puzzle.At[i]] : null);
        foreach (var t in all)
        {
            // A word is too little for a name as long as more of them follow.
            if (Mainly(t.Bits) is not { } most || t is { Owner: null, Ended: long.MaxValue, Voice.Seconds: < 1 }) continue;
            Call(t, most);
            if (t.Bits.Exists(b => b.Set != most) && Together(t.Bits.Where(b => b.Set == most)) is { } own) t.Voice = own;
        }
        // A makeshift name whose words were all somebody else's.
        foreach (var s in _people.Where(p => p.Stranger && p.Id != 1 | !program && !fresh.Contains(p)).ToList())
            if (!Lately().Any(t => t.Owner == s || t.Bits.Exists(b => b.Set == s)) && Enumerable.Range(0, bits.Length).Where(i => had[i] == s).GroupBy(i => bits[i].Bit.Whose).MaxBy(Length)?.Key is { } real) Merge(s.Id, real.Id);

        bool Named(int group) => voices.TryGetValue(group, out var v) && (_people.Contains(v) || fresh.Contains(v));
        Voice? Shown(int group) => shown.TryGetValue(group, out var v) ? v : voices[group];
        IEnumerable<int> Of(int group) => Enumerable.Range(0, bits.Length).Where(i => puzzle.At[i] == group);
        float Length(IEnumerable<int> some) => some.Sum(i => bits[i].Bit.Voice.Seconds);
        // Pieces of one line tell less about a voice than those of several.
        Heard Sum(IEnumerable<int> some) => some.GroupBy(i => bits[i].Line).Aggregate(like.Nothing, (sum, line) => sum.Add(Together(line.Select(i => bits[i].Bit))!));
        int Runs(int group) { var lines = Of(group).Select(i => bits[i].Line).ToHashSet(); return lines.Count(i => !lines.Contains(i - 1)); }

        // Nobody says two things at once, not even if one of them has only just begun.
        bool Beside(int i, int j) => Math.Min(bits[i].Until, bits[j].Until) - Math.Max(bits[i].Bit.From, bits[j].Bit.From) > 25 || Both(said[i], said[j]) || Last(i) && Last(j) && Talks(i) && Talks(j);
        bool Last(int i) => i + 1 == bits.Length || bits[i + 1].Line != bits[i].Line;
        bool Talks(int i) => _crowd.Exists(q => q.Turn == all[bits[i].Line]);

        float Suits(int i, int g)
        {
            var (turn, who) = (all[bits[i].Line], sets[g]);
            if (Talks(i) && _crowd.Exists(q => q.Turn != turn && q.Turn.Owner == who && (q.Turn.Sure || q.Turn.Bits.Count == 0))) return -Puzzle.Clash;
            if (Array.Exists(sure, o => o.Owner == who && (Math.Min(o.Last, bits[i].Until) - Math.Max(o.First, bits[i].Bit.From) > 25 || Both(said[i], o.Said)))) return -Puzzle.Clash;
            var left = turn.Left == who ? (who.Meant ? Meant : Agreed) / turn.Bits.Count : 0;
            return turn.Seen.Count == 0 ? left : left + (float)Math.Log(VoiceRouter.Shown(turn.Seen.FindAll(s => s.Frame <= bits[i].Until + Around && s.Frame >= bits[i].Bit.From - Around), who));
        }
    }

    /// <summary>
    /// So much speaks for a name that the user has left as it is while putting another one right, and for that of a line
    /// they were referring to: "this was the second voice" means the one that said those other words.
    /// </summary>
    const float Agreed = 5, Meant = 20;

    /// <summary>Most of a short word was said at the same time.</summary>
    static bool Both(List<long> one, List<long> other)
    {
        if (one.Count == 0 || other.Count == 0 || one[^1] < other[0] || other[^1] < one[0]) return false;
        var both = one.Count(f => other.BinarySearch(f) >= 0);
        return both >= 8 && both > .6f * Math.Min(one.Count, other.Count);
    }

    /// <summary>To whom most of it belongs. Those who came first if it is nobody in particular.</summary>
    static Voice? Mainly(IEnumerable<Bit> bits) => bits.GroupBy(b => b.Whose).MaxBy(g => g.Sum(b => b.Voice.Seconds))?.Key;

    /// <summary>
    /// The first piece that can still be taken back and was said by somebody else than most of what came before it. The first
    /// words after a pause may be too few to show it, above all if both sound alike, but with more of them it becomes clear.
    /// </summary>
    static Bit? Joint(Turn turn, long since)
    {
        if (turn.Sure) return null;
        for (var k = 1; k < turn.Bits.Count; k++) if (turn.Bits[k] is { Whose: { } who } b && b.From >= since && who != Mainly(turn.Bits.Take(k))) return b;
        return null;
    }

    /// <summary>Two people on one line: each of them gets their own.</summary>
    bool Divide()
    {
        if (_turn.Over || _turn.Target is 0 or Whole || Joint(_turn, Math.Max(_turn.Solo, Oldest + 3)) is not { } b) return false;
        Switch(b.Whose, Exactly(b.Whose, b.From, 1));
        return true;
    }
}
