using System.Runtime.InteropServices;

namespace Talkie.Voices;

/// <summary>
/// What happens while several people talk at once. From the moment when a second voice begins until only one is left, the
/// sound goes to <see cref="Apart"/> piece by piece, and what comes back is passed on to everybody separately: half a
/// second later than usual, but without the words of the others.
/// </summary>
public sealed partial class VoiceRouter
{
    /// <summary>
    /// Frames of 20 ms: how much follows a new piece so that its last words are heard in full, how long a piece may get
    /// when the computer is behind, how long before their sign somebody may have begun, and how long after it they may
    /// still be heard.
    /// </summary>
    const int Ahead = 14, Most = 72, Back = 30, Tail = 5;
    /// <summary>More frames than this cannot wait, or what lies before them is forgotten.</summary>
    const int Behind = 120;
    /// <summary>From this share on a moment counts as several voices.</summary>
    const float Some = .25f;
    /// <summary>What the network hears at once, in samples.</summary>
    const int Reach = 255 * Splitter.Hop;

    /// <summary>What was found of a voice in the last seconds.</summary>
    sealed class Trace
    {
        public readonly float[] Sound = new float[History * Frame], Power = new float[History];
        /// <summary>Which frame lies in which place.</summary>
        public readonly long[] At = [.. Enumerable.Repeat(-1L, History)];
        /// <summary>The first frame that was not passed on yet.</summary>
        public long Given;
        public Turn? Turn;
    }

    /// <summary>One of several voices.</summary>
    sealed class Part(Turn turn, Trace trace, long began, long given)
    {
        public readonly Turn Turn = turn;
        public readonly Trace Trace = trace;
        /// <summary>Frames: from when on the voice may be there, what was not passed on yet, and from when on it is gone.</summary>
        public readonly long Began = began, First = given;
        public long Given = given, End = long.MaxValue;
        /// <summary>The frames in which something was said, for the case that it has to be undone.</summary>
        public readonly List<long> Said = [];
        /// <summary>What it taught about its owner while the signs were there.</summary>
        public Heard? Learned;
        /// <summary>Frames since it was last heard.</summary>
        public int Quiet;
        public bool Open;
        /// <summary>How much speaks for it by now that somebody else is heard here, and since which frame.</summary>
        public float Foreign;
        public long Since;

        /// <summary>How the voice sounds, if its owner is not known.</summary>
        public float[]? Print;
    }

    /// <summary>Some sound on its way through the network. Frames, except for the first sample of all.</summary>
    internal sealed class Piece
    {
        internal long From, To, Until, Start;
        internal readonly float[] Mix = new float[Reach];
        internal readonly List<Run> Runs = [];
        internal int Known => (int)(From * Frame - Start);
    }

    internal sealed class Run
    {
        internal object First = null!;
        internal object? Second;
        internal Guide Guide1, Guide2;
        internal readonly float[] Sound1 = new float[Reach], Sound2 = new float[Reach];
    }

    /// <summary>Whether two voices have changed places: how much speaks for it by now, and since which frame.</summary>
    sealed class Mixup(Part one, Part two)
    {
        public readonly Part One = one, Two = two;
        public float Signs;
        public long Since;
    }

    readonly Apart? _apart = apart;
    readonly List<Part> _crowd = [];
    readonly List<Mixup> _mixups = [];
    readonly List<Trace> _traces = [];
    readonly Piece _piece = new();
    readonly List<Run> _runs = [];
    /// <summary>The piece is being worked on.</summary>
    bool _away;
    /// <summary>Several voices at once, as far as one can hear.</summary>
    readonly bool[] _several = new bool[History];
    IEars? _ears;
    long _heard = -1000;
    readonly float[] _sound = new float[Frame];
    readonly short[] _out = new short[Frame];

    /// <summary>Words of this person or slot are on their way, although nothing arrives for a moment.</summary>
    public event Action<ulong, bool>? Waiting;

    /// <summary>Several people are being taken apart.</summary>
    public bool Crowd => _crowd.Count > 0;

    // ---- is there more than one? ---------------------------------------------------------------------------------------

    /// <summary>Counts the voices up to now. Listens only when it is asked, but always knows the last second as well.</summary>
    void Overhear()
    {
        if (_apart is not { Ready: true } a || _now - _lastLoud > 50) return;
        _ears ??= a.Ears();
        if (_heard < _now - 100) { _ears.Forget(); _heard = Math.Max(-1, _now - 50); }
        while (_heard < _now)
        {
            var slot = ++_heard % History;
            for (var i = 0; i < Frame; i++) _sound[i] = _pcm[slot][i] / 32768f;
            var several = _ears.Hear(_sound).More > Some;
            if (_heard >= WhoSpeaks.Late) _several[(_heard - WhoSpeaks.Late) % History] = several;
        }
    }

    /// <summary>The last frame whose voices are counted.</summary>
    long Counted => program ? _now : _now - WhoSpeaks.Late;

    int Several(long from, long to)
    {
        var n = 0;
        for (var i = Math.Max(Math.Max(0, from), _now - History + 1); i <= to; i++) if (_several[i % History]) n++;
        return n;
    }

    /// <summary>Not just a moment that sounded like two. Music and noise can do that for a little longer.</summary>
    bool Many() => _apart is { Ready: true } && (program ? Several(Counted - 13, Counted) >= 10 : Several(Counted - 5, Counted) >= 4);

    /// <summary>The same up to this very moment, although nobody has asked for it until now.</summary>
    bool Second()
    {
        if (_apart is not { Ready: true }) return false;
        Overhear();
        return Many();
    }

    /// <summary>At least two people who can be heard are said to speak.</summary>
    bool Meets()
    {
        if (_apart is not { Ready: true } || _now - _lastLoud > 10) return false;
        var active = _people.Where(p => p.Active).ToList();
        if (active.Count < 2) return false;
        if (active.Count(p => Audible(p)) > 1) return true;
        // Somebody who was never heard alone may be the user, whose voice is not in this sound.
        if (active.Count > 2 || !Second()) return false;
        foreach (var p in active) p.Audible = true;
        return true;
    }

    bool Audible(Voice p) => p.Audible || p.Lessons > 0 || prints.Knows(p.Id);

    /// <summary>
    /// Since when there has been a second voice, as far as one can hear. What somebody got since then holds the words of
    /// two; it is taken back, and comes once more when they are apart.
    /// </summary>
    long Mixed(Turn mine)
    {
        if (!program) Overhear();
        var since = Counted;
        for (long i = since, clear = 0; i > _now - Back && i >= 0 && clear < 4; i--) if (_several[i % History]) (since, clear) = (i, 0); else clear++;
        since = Math.Max(0, since - 3);
        while (since <= _now && _turns[since % History] != mine) since++;
        TakeBack(since);
        return since;
    }

    // ---- who is in it --------------------------------------------------------------------------------------------------

    /// <param name="exact">What this voice got after that frame was taken back.</param>
    void Enter(Turn turn, long began, long given, bool exact = false)
    {
        var trace = _traces.Find(t => Same(t.Turn, turn));
        if (trace == null)
        {
            trace = _traces.Find(t => !_crowd.Exists(q => q.Trace == t) && t.At.Max() < _now - History / 2);
            if (trace == null) _traces.Add(trace = new());
            Array.Fill(trace.At, -1);
            trace.Given = 0;
        }
        trace.Turn = turn;
        if (exact) trace.Given = given;
        // Whoever was speaking until now goes on without a seam.
        _crowd.Add(new Part(turn, trace, began, Math.Max(given, trace.Given)) { Open = exact });
        Waiting?.Invoke(turn.Target, true);
    }

    static bool Same(Turn? a, Turn b) => a != null && (a == b || a.Owner != null && a.Owner == b.Owner);

    /// <summary>One frame later while the signs tell who speaks, or nobody does.</summary>
    void Crowded()
    {
        if (!_away && _apart is not { Ready: true })
        {
            // It was switched off in the middle of it.
            if (_crowd.Count > 1) Skip(_newest + 1);
            foreach (var q in _crowd.Skip(1).ToList()) { Leave(q); Remember(q.Turn); }
            Thin();
            return;
        }
        if (_live)
        {
            Sift();
            foreach (var p in _people)
            {
                if (!p.Active || !Audible(p)) continue;
                if (_crowd.Find(q => q.Turn.Owner == p) is { } here) here.End = long.MaxValue;
                else if (_turn.Owner == p) { Enter(_turn, 0, Math.Min(_now, Mixed(_turn)), true); _turn = new(); }
                else
                {
                    // The sign comes later than the voice. What somebody got already is not given twice.
                    var began = Math.Max(0, Math.Max(_now - 60, p.Since - Back));
                    Enter(Known(p), began, After(began, t => t.Owner == p));
                }
            }
            if (_turn.Owner != null) End(_turn);
            foreach (var q in _crowd) if (q.End == long.MaxValue && !(q.Turn.Owner is { Active: true } o && _people.Contains(o))) q.End = _now + Tail;
        }
        else if (!program) Overhear();
        Thin();
        if (_crowd.Count > 0) _apart!.Work(this);
    }

    /// <summary>Without signs: a second voice was heard beside the one that has the floor.</summary>
    void Overlap()
    {
        var (mine, given) = (_turn, Mixed(_turn));
        _turn = new();
        if (mine == _all) mine = new() { Owner = _all.Owner, Target = Whole, Settled = true, From = _now, Began = Ago(0) };
        // The last words are already those of both.
        mine.Words.RemoveRange(Math.Max(0, mine.Words.Count - 20 * Frame), Math.Min(20 * Frame, mine.Words.Count));
        Enter(mine, 0, given, true);
        if (mine.Owner == null) _crowd[^1].Print = mine.Voice is { } v ? Unit(v.Raw) : mine.Words.Count >= 25 * Frame ? prints.Print(CollectionsMarshal.AsSpan(mine.Words)) : null;
        // Whoever had the floor until just now is most likely the one who goes on beside it, and has got those words already.
        long began = Math.Max(0, _now - Back), first = After(began, t => t.Target != mine.Target && (t.Owner == null || t.Owner != mine.Owner));
        var other = new Turn { NextCheck = 14, From = first, Began = Ago(_now - first) };
        Unnamed(other);
        // With two others in the call it can only be the second one.
        if (mine.Owner != null && _people.Where(p => p != mine.Owner).ToList() is [{ Stranger: false } only]) Name(other, only);
        Enter(other, began, first);
        _apart!.Work(this);
    }

    /// <summary>What somebody has got since that frame is not given twice: the first one after it.</summary>
    long After(long since, Predicate<Turn> got)
    {
        for (var i = _now; i >= since; i--) if (_turns[i % History] is { } t && got(t)) return i + 1;
        return since;
    }

    static float[] Unit(float[] x) { var length = MathF.Sqrt(x.Sum(v => v * v)) + 1e-12f; return [.. x.Select(v => v / length)]; }

    void Leave(Part q)
    {
        _crowd.Remove(q);
        _mixups.RemoveAll(m => m.One == q || m.Two == q);
        Waiting?.Invoke(q.Turn.Target, false);
    }

    /// <summary>Whoever has finished leaves. The last one goes on without any help.</summary>
    void Thin()
    {
        foreach (var q in _crowd.Where(q => q.Given >= q.End).ToList()) { Leave(q); Remember(q.Turn); }
        if (_away || _crowd is not [var last]) return;
        Leave(last);
        _turn = last.Turn;
        if (_turn.Found) { Weigh(_turn, 8); _turn.Found = false; }
        (_alone, _turn.Solo) = (_now, last.Given);
        var newest = _now;
        // Still nobody but the one voice of a program: nothing has to wait any more.
        if (program && _turn.Target == Whole && _people.Count == 1) { Remember(_turn); if (_people.Count == 1) (_turn, newest) = (_all, _newest); }
        for (var i = last.Given; i <= newest; i++) Give(_turn, i);
        last.Trace.Given = newest + 1;
        if (_live) return;
        (_resumed, _odd, _quiet) = (-1, false, 0);
        _after.Clear();
        (_turn.NextCheck, _turn.Settled) = (_turn.Length + 20, _turn.Owner != null);
        // What follows after a pause may just as well be said by one of the others.
        for (var i = last.Said.Count > 0 ? last.Said[^1] + 1 : last.Given; i <= _now; i++)
        {
            var loud = i >= last.Given && _loud[i % History];
            if (loud && _resumed < 0 && _quiet >= 3) (_resumed, _gap, _nextAfter) = (i, _quiet, 12);
            if (loud && _resumed >= 0) _after.AddRange(_pcm[i % History]);
            _quiet = loud ? 0 : _quiet + 1;
        }
    }

    /// <summary>The signs have come or gone in the middle of it.</summary>
    void Change()
    {
        foreach (var q in _crowd.ToArray())
        {
            // Without an owner there will not be a sign either.
            if (_live && q.Turn.Owner == null) { Judge(q.Turn); q.End = Math.Min(q.End, _now + 1); }
            q.Quiet = 0;
        }
    }

    // ---- to the network and back ------------------------------------------------------------------------------------------

    /// <summary>The next piece to be taken apart, once there is enough of it.</summary>
    internal Piece? Next()
    {
        if (_crowd.Count < 2 || _away) return null;
        var from = _crowd.Min(q => q.Given);
        long heard = _newest + 1, end = !_live || _crowd.Count(q => q.End == long.MaxValue) > 1 ? long.MaxValue : _crowd.Max(q => q.End == long.MaxValue ? from : q.End);
        // Where only one voice goes on, nothing has to be waited for.
        if (heard - from > Behind) { Skip(from = heard - Behind / 2); return null; }
        var to = Math.Min(from + Most, end <= heard - 2 ? end : heard - Ahead);
        var fresh = _crowd.TrueForAll(q => q.Given > from || q.Given == q.Began);
        if (to <= from || to != end && to - from < (fresh ? _apart!.Fresh / 2 : _apart!.Fresh)) return null;

        var p = _piece;
        (p.From, p.To, p.Until) = (from, to, Math.Min(heard, to + Ahead));
        p.Start = p.Until * Frame - Reach;
        while (p.Runs.Count > 0) { _runs.Add(p.Runs[^1]); p.Runs.RemoveAt(p.Runs.Count - 1); }
        var loud = false;
        for (var f = from; f < to; f++) loud |= _loud[f % History];
        var there = _crowd.Where(q => q.Began < to).ToList();
        // The strongest voice first. The others are looked for in what is left without it.
        if (there.Count > 2) there = [.. there.OrderByDescending(q => Strength(q, from))];
        if (loud)
        {
            Mixture(p, p.Mix);
            for (; there.Count > 2; there.RemoveAt(0)) Add(there[0], null);
            Add(there[0], there.Count > 1 ? there[1] : null);
        }
        _away = true;
        return p;

        void Add(Part first, Part? second)
        {
            var run = _runs.Count > 0 ? _runs[^1] : new();
            _runs.Remove(run);
            (run.First, run.Second) = (first, second);
            Past(p, first, run.Sound1);
            if (second != null) Past(p, second, run.Sound2);
            else for (var i = 0; i < p.Known; i++) run.Sound2[i] = p.Mix[i] - run.Sound1[i] - p.Runs.Sum(r => r.Sound1[i]);
            run.Guide1 = Hint(p, [first], first.Turn.Owner is { } o && prints.Sound(o.Id) is { } known ? known : first.Print);
            run.Guide2 = second == null ? Hint(p, [.. there.Where(q => q != first)], null) with { Whose = Whose.Others } : Hint(p, [second], second.Turn.Owner is { } o2 && prints.Sound(o2.Id) is { } known2 ? known2 : second.Print);
            p.Runs.Add(run);
        }
    }

    /// <summary>How loud somebody was in the last second, as far as it is known.</summary>
    double Strength(Part q, long until)
    {
        double sum = 0;
        for (var f = Math.Max(0, until - 50); f < until; f++)
        {
            var slot = (int)(f % History);
            if (q.Trace.At[slot] == f) sum += q.Trace.Power[slot]; else if (Same(_turns[slot], q.Turn)) sum += _power[slot];
        }
        return sum;
    }

    /// <summary>The computer does not keep up. Mixed words are better than none, so whoever was there first gets them.</summary>
    void Skip(long to)
    {
        foreach (var q in _crowd)
        {
            for (var f = q.Given; f < Math.Min(to, q.End); f++)
            {
                if (q == _crowd[0]) VoiceReceived?.Invoke(q.Turn.Target, _pcm[f % History]);
                _turns[f % History] = Shared;
            }
            q.Trace.Given = q.Given = Math.Max(q.Given, to);
        }
    }

    Guide Hint(Piece p, Part[] whose, float[]? print)
    {
        bool[]? signs = null;
        if (_live)
        {
            signs = new bool[Reach / Splitter.Hop + 1];
            for (var i = 0; i < signs.Length; i++)
            {
                var frame = Math.Min((p.Start + i * Splitter.Hop) / Frame, _now);
                if (frame >= Oldest) signs[i] = Array.Exists(whose, q => q.Turn.Owner?.Signs[frame % History] == true);
            }
        }
        return new(print == null ? Whose.Unknown : Whose.Known, print, signs);
    }

    void Mixture(Piece p, float[] to)
    {
        for (var i = 0; i < Reach; i++)
        {
            var at = p.Start + i;
            to[i] = at < 0 ? 0 : _pcm[at / Frame % History][at % Frame] / 32768f;
        }
    }

    /// <summary>What is known of a voice up to the new piece: what was found of it, or all there was while it was alone.</summary>
    void Past(Piece p, Part q, float[] to)
    {
        for (var i = 0; i < p.Known;)
        {
            long at = p.Start + i, frame = at < 0 ? -1 : at / Frame;
            var n = (int)Math.Min(p.Known - i, at < 0 ? -at : Frame - at % Frame);
            var (slot, inside) = ((int)(frame % History), (int)(at % Frame));
            var here = to.AsSpan(i, n);
            if (at >= 0 && q.Trace.At[slot] == frame) q.Trace.Sound.AsSpan(slot * Frame + inside, n).CopyTo(here);
            else if (at >= 0 && Same(_turns[slot], q.Turn)) for (var k = 0; k < n; k++) here[k] = _pcm[slot][inside + k] / 32768f;
            else here.Clear();
            i += n;
        }
    }

    /// <summary>The network has done its work.</summary>
    internal void Done(Piece p)
    {
        _away = false;
        if (_closed) return;
        foreach (var run in p.Runs)
        {
            Found(p, ((Part)run.First).Trace, run.Sound1);
            if (run.Second is Part second) Found(p, second.Trace, run.Sound2);
        }
        if (p.Runs.Count > 0)
        {
            Remains(p);
            Compare(p);
            Newcomer(p);
        }
        if (!_live) Behold(p);
        foreach (var q in _crowd) if (q.Given < p.To) Pass(p, q);
        if (!_live) Settle(p);
        Thin();
    }

    void Found(Piece p, Trace trace, float[] sound)
    {
        for (var f = p.From; f < p.Until; f++)
        {
            var slot = (int)(f % History);
            Span<float> from = sound.AsSpan((int)(f * Frame - p.Start), Frame), to = trace.Sound.AsSpan(slot * Frame, Frame);
            // The last piece already had a look at this one, so there is no seam.
            if (f == p.From && trace.At[slot] == f) for (var i = 0; i < Frame; i++) to[i] += (from[i] - to[i]) * (i + .5f) / Frame;
            else from.CopyTo(to);
            var power = 0f;
            foreach (var v in to) power += v * v;
            (trace.At[slot], trace.Power[slot]) = (f, power / Frame * 32768 * 32768);
        }
    }

    /// <summary>
    /// The network can confuse people who sound alike. So what it found of everybody is compared with what is known of all
    /// their voices, piece by piece, until it is clear.
    /// </summary>
    void Compare(Piece p)
    {
        Part[] all = [.. _crowd.Where(q => q.Began < p.To)];
        Heard?[] now = [.. all.Select(q => Spoken(q, p))], known = [.. all.Select(Known)];
        for (var i = 0; i < all.Length; i++) for (var k = i + 1; k < all.Length; k++)
        {
            var (a, b) = (all[i], all[k]);
            if (_mixups.Find(m => m.One == a && m.Two == b) is not { } m) _mixups.Add(m = new(a, b));
            var signs = Same(i, k) + Same(k, i) - Same(i, i) - Same(k, k);
            // As long as one of them sounds like themselves they are where they belong.
            if (Same(i, i) > 1 || Same(k, k) > 1) signs = Math.Min(signs, 0);
            if (m.Signs == 0) m.Since = p.From;
            m.Signs = Math.Max(0, m.Signs + signs);
            if (m.Signs > Confused) { Swap(a, b, m.Since, p); (now[i], now[k], m.Signs) = (now[k], now[i], 0); }
        }
        // Nobody can have joined when everybody in the call is speaking already.
        if (_live || !program && _people.TrueForAll(v => _crowd.Exists(q => q.Turn.Owner == v))) return;
        // Those who are known, but are not supposed to be speaking.
        List<Heard> others = [.. _people.Where(v => !_crowd.Exists(q => q.Turn.Owner == v)).Select(v => prints.Of(v.Id)).OfType<Heard>().Where(h => h.Worth > .8f)];
        var odd = -1;
        for (var i = 0; i < all.Length; i++)
        {
            var q = all[i];
            if (now[i] is not { } heard || Array.Exists(known, h => h == null)) continue;
            if (q.Foreign == 0) q.Since = p.From;
            var other = others.Count == 0 ? 0 : Math.Max(0, others.Max(h => prints.Likeness.Same(h, heard)) - 2);
            q.Foreign = Math.Max(0, q.Foreign + other - Enumerable.Range(0, all.Length).Max(k => Same(k, i)));
            if (q.Foreign > Strange && (odd < 0 || q.Foreign > all[odd].Foreign)) odd = i;
        }
        if (odd < 0) return;
        // One at a time: some words of the same voice may have come out in the place of another one as well.
        foreach (var q in all) if (q != all[odd]) q.Foreign = 0;
        all[odd].Since = Changed(all[odd], p, known[odd]!);
        Replace(all[odd], p);

        float Same(int who, int what) => known[who] is { } w && now[what] is { } h ? prints.Likeness.Same(w, h) : 0;
    }

    /// <summary>
    /// Since when somebody else is heard in this place. It is noticed piece by piece, but people begin at any moment, often
    /// while the last word of another one is still being said.
    /// </summary>
    long Changed(Part q, Piece p, Heard before)
    {
        List<long> at = [];
        List<short> sound = [];
        for (var f = Math.Max(Math.Max(q.First, Oldest), q.Since - 40); f < Math.Min(p.Until, q.Since + 60); f++)
        {
            var slot = (int)(f % History);
            if (q.Trace.At[slot] != f || q.Trace.Power[slot] < Loud * Loud || !Heard(q.Trace, f, p.Until)) continue;
            at.Add(f);
            foreach (var v in q.Trace.Sound.AsSpan(slot * Frame, Frame)) sound.Add((short)Math.Clamp(v * 32768f, short.MinValue, short.MaxValue));
        }
        if (at.Count < 2 * Glimpsed) return q.Since;
        var last = Math.Min(at.Count / 2, 40) * Frame;
        // Or the other one has not been in what is left over any more since then.
        return Border(at, sound, before, prints.Hear(CollectionsMarshal.AsSpan(sound)[^last..]), q.Trace.Power, f => f - Before(f, p.Until) >= 5 ? 4 : 0);
    }

    /// <summary>Frames of speech that tell a little of whose they are.</summary>
    const int Glimpsed = 16;

    /// <summary>
    /// Where one voice ends and another one begins: everything from there on should sound more like the new one, and
    /// everything before it more like the old one. Most likely somebody draws a breath there.
    /// </summary>
    /// <param name="at">The frames in which something is said, and <paramref name="sound"/> what is said in them.</param>
    /// <param name="signs">What else speaks for a frame.</param>
    long Border(List<long> at, List<short> sound, Heard before, Heard after, float[] powers, Func<long, float>? signs = null)
    {
        const int step = 8;
        var (since, most, sum, next) = (at[0], float.MinValue, 0f, (at.Count - Glimpsed) / step * step);
        for (var i = at.Count - 1; i >= 0; i--)
        {
            for (; next >= 0 && next + Glimpsed / 2 >= i; next -= step)
            {
                var heard = prints.Hear(CollectionsMarshal.AsSpan(sound).Slice(next * Frame, Glimpsed * Frame));
                sum += (prints.Likeness.Same(after, heard) - prints.Likeness.Same(before, heard)) * Trust * step / Glimpsed;
            }
            var power = (powers[at[Math.Max(0, i - 1)] % History] + powers[at[i] % History]) / 2;
            var all = sum + (signs?.Invoke(at[i]) ?? 0) + Math.Clamp(-.5f * MathF.Log(power / (300 * 300)), -1, 1);
            if (i > 0 && at[i] - at[i - 1] > 3) all += Breath;
            if (all > most) (since, most) = (at[i], all);
        }
        return since;
    }

    /// <summary>How much the sound of so few frames counts, and what a short pause adds to it.</summary>
    const float Trust = 2, Breath = 3;

    /// <summary>So much has to speak for it that a voice is none of those who are known to talk.</summary>
    internal float Strange { get; init; } = 4;

    /// <summary>Somebody new was taken for one of those who were there already. The words since then get a line of their own.</summary>
    /// <param name="who">Whose words they are, if that is known already.</param>
    void Replace(Part q, Piece p, Voice? who = null)
    {
        var since = Math.Max(q.Since, q.First);
        Undo(q, since);
        // The last words of whoever was there before are still on their way.
        q.End = since;
        Pass(p, q);
        Leave(q);
        _coming = who;
        Remember(q.Turn);
        _coming = null;
        var began = Before(since, p.Until);
        var turn = new Turn { NextCheck = 14, From = began, Began = Ago(_now - began) };
        Unnamed(turn);
        if (who != null && !_crowd.Exists(o => o.Turn.Owner == who)) Name(turn, who);
        Enter(turn, began, began, true);
        Move(_rest, _crowd[^1].Trace, began, since);
        Move(q.Trace, _crowd[^1].Trace, since, p.Until);
    }

    /// <summary>What was found since that frame is somebody else's.</summary>
    static void Move(Trace from, Trace to, long since, long until)
    {
        for (var f = since; f < until; f++)
        {
            var slot = (int)(f % History);
            if (from.At[slot] != f) continue;
            (to.At[slot], to.Power[slot], from.At[slot]) = (f, from.Power[slot], -1);
            from.Sound.AsSpan(slot * Frame, Frame).CopyTo(to.Sound.AsSpan(slot * Frame, Frame));
        }
    }

    /// <summary>So much has to speak for it that two voices were confused.</summary>
    internal float Confused { get; init; } = 5;

    /// <summary>
    /// What is known of a voice besides what the network has just found. A name that is only a guess may be wrong; then
    /// what the voice said before is the better measure.
    /// </summary>
    Heard? Known(Part q)
    {
        var (own, whole) = (q.Turn.Voice, q.Turn.Owner is { } o ? prints.Of(o.Id) : null);
        if (!q.Turn.Sure && own is { Worth: > .8f }) return own;
        return whole is { Worth: > .8f } ? whole : null;
    }

    readonly List<short> _spoken = [];
    /// <summary>How that sounds what was found of somebody in this piece.</summary>
    Heard? Spoken(Part q, Piece p)
    {
        _spoken.Clear();
        for (var f = p.From; f < p.Until; f++)
        {
            var slot = (int)(f % History);
            if (q.Trace.At[slot] != f || q.Trace.Power[slot] < Loud * Loud || !Heard(q.Trace, f, p.Until)) continue;
            foreach (var v in q.Trace.Sound.AsSpan(slot * Frame, Frame)) _spoken.Add((short)Math.Clamp(v * 32768f, short.MinValue, short.MaxValue));
        }
        return _spoken.Count >= 15 * Frame ? prints.Hear(CollectionsMarshal.AsSpan(_spoken)) : null;
    }

    /// <summary>Gives two people their words back, also those that were passed on already.</summary>
    void Swap(Part a, Part b, long since, Piece p)
    {
        since = Math.Max(since, Math.Max(a.First, b.First));
        for (var f = since; f < p.Until; f++)
        {
            var slot = (int)(f % History);
            var (x, y) = (a.Trace, b.Trace);
            (x.At[slot], y.At[slot], x.Power[slot], y.Power[slot]) = (y.At[slot], x.At[slot], y.Power[slot], x.Power[slot]);
            Span<float> one = x.Sound.AsSpan(slot * Frame, Frame), two = y.Sound.AsSpan(slot * Frame, Frame);
            for (var i = 0; i < Frame; i++) (one[i], two[i]) = (two[i], one[i]);
        }
        Undo(a, since);
        Undo(b, since);
    }

    /// <summary>What somebody got since that frame was not theirs.</summary>
    void Undo(Part q, long since)
    {
        if (q.Given <= since) return;
        TakenBack?.Invoke(q.Turn.Target, (int)(q.Given - since) * Frame);
        q.Trace.Given = q.Given = since;
        Unsee(q.Turn, since);
        Unteach(q);
        if (_live)
        {
            var n = Math.Min(q.Turn.Words.Count, q.Said.Count(f => f >= since) * Frame);
            q.Turn.Words.RemoveRange(q.Turn.Words.Count - n, n);
        }
        else Cut(q.Turn, since, q.Said);
        q.Said.RemoveAll(f => f >= since);
    }

    /// <summary>Passes on what was found, except where it is only an echo of the others.</summary>
    void Pass(Piece p, Part q)
    {
        for (var f = q.Given; f < Math.Min(p.To, q.End); f++)
        {
            var slot = (int)(f % History);
            var open = p.Runs.Count > 0 && Heard(q.Trace, f, p.Until);
            if (open || q.Open)
            {
                var sound = q.Trace.Sound.AsSpan(slot * Frame, Frame);
                for (var i = 0; i < Frame; i++)
                {
                    var gain = open && q.Open ? 1 : open ? (i + .5f) / Frame : 1 - (i + .5f) / Frame;
                    _out[i] = (short)Math.Clamp(sound[i] * gain * 32768f, short.MinValue, short.MaxValue);
                }
            }
            else Array.Clear(_out);
            q.Open = open;
            var loud = open && q.Trace.Power[slot] > Loud * Loud;
            q.Quiet = loud ? 0 : q.Quiet + 1;
            if (loud) q.Said.Add(f);
            if (loud && _live) { Keep(q.Turn.Words, _out, 100); Study(q, f); } else if (loud) Hear(q.Turn, f, _out);
            _turns[slot] = Shared;
            VoiceReceived?.Invoke(q.Turn.Target, _out);
        }
        q.Trace.Given = q.Given = Math.Max(q.Given, p.To);
    }

    static readonly Turn Shared = new();

    /// <summary>
    /// Some people only ever speak while others do. As long as little is known of a voice, what was found of it teaches
    /// something as well. It counts for less than what was heard alone.
    /// </summary>
    void Study(Part q, long frame)
    {
        if (q.Turn.Owner is not { } who || !who.Signs[frame % History]) return;
        who.Found.AddRange(_out);
        if (who.Found.Count < 45 * Frame) return;
        var heard = (prints.Certain(who.Id)?.Worth ?? 0) - (q.Learned?.Worth ?? 0) < 4 ? prints.Hear(CollectionsMarshal.AsSpan(who.Found), true) : null;
        who.Found.Clear();
        // It may be an echo of one of the others. But somebody who only sounds a little like them has to be learned all the more.
        if (heard == null || _crowd.Exists(o => o != q && o.Turn.Owner is { } other && prints.Same(other.Id, heard) > Math.Max(8, prints.Same(who.Id, heard)))) return;
        heard = prints.Likeness.Longer(q.Learned, heard);
        Unteach(q);
        prints.Learn(who.Id, q.Learned = heard);
        q.Turn.Taught = new Heard(q.Turn.Taught ?? prints.Likeness.Nothing).Add(heard);
    }

    /// <summary>This voice was not found right.</summary>
    void Unteach(Part q)
    {
        q.Turn.Owner?.Found.Clear();
        if (q is not { Learned: { } wrong, Turn: { Owner: { } who, Taught: { } taught } turn }) return;
        prints.Unlearn(who.Id, wrong);
        turn.Taught = taught.Worth > wrong.Worth * 1.1f ? new Heard(taught).Add(wrong, -1) : null;
        q.Learned = null;
    }

    /// <summary>Whether a voice was really there around that frame, measured against everything that was heard.</summary>
    bool Heard(Trace trace, long frame, long until)
    {
        float own = 0, all = 0;
        for (var f = Math.Max(0, frame - 4); f < Math.Min(until, frame + 5); f++)
        {
            var slot = f % History;
            if (trace.At[slot] == f) own += trace.Power[slot];
            all += _power[slot];
        }
        return own > all * .01f && own > 9 * 40 * 40;
    }

    /// <summary>Without signs: gives names to the voices, and sees when one of them has fallen silent.</summary>
    void Settle(Piece p)
    {
        foreach (var q in _crowd) if (!(q.Turn.Settled && q.Turn.Owner != null) && q.Turn.Length >= q.Turn.NextCheck) Judge(q.Turn);
        // Of two people one name is enough.
        if (_crowd is [var a, var b] && (a.Turn.Owner == null) != (b.Turn.Owner == null))
        {
            var (named, unnamed) = a.Turn.Owner != null ? (a, b) : (b, a);
            if (unnamed.Turn.Length >= 8 && _people.Where(v => v != named.Turn.Owner).ToList() is [{ Stranger: false } only]) Name(unnamed.Turn, only);
        }
        if (_news) Reconsider();
        // The network took somebody else for one of them, and by now it is clear since when.
        foreach (var q in _crowd.ToArray())
        {
            if (p.Runs.Count == 0 || Joint(q.Turn, Math.Max(q.First, Oldest + 3)) is not { Whose: { } who } joint) continue;
            q.Since = joint.From;
            if (Together(q.Turn.Bits.TakeWhile(b => b != joint)) is { } before) q.Since = Changed(q, p, before);
            Replace(q, p, who);
            Pass(p, _crowd[^1]);
        }
        var calm = Several(p.To - 15, Counted) <= 2;
        foreach (var q in _crowd.ToArray())
        {
            if (q.Quiet < (calm && _crowd.Exists(o => o.Quiet < q.Quiet) ? 15 : TurnEnd)) continue;
            if (q.Turn.Owner == null) Judge(q.Turn, true);
            if (q.Turn.Owner != null) _previous = q.Turn.Owner;
            Leave(q);
            Remember(q.Turn);
        }
        // What a program plays until somebody speaks again belongs to whoever spoke last.
        if (program && _crowd.Count == 0 && _people.Count > 1 && _said.LastOrDefault() is { } spoke) (_turn, spoke.Over) = (spoke, true);
    }
}
