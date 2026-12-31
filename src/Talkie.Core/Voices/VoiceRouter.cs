using System.Runtime.InteropServices;

namespace Talkie.Voices;

public delegate void VoiceHandler(ulong user, ReadOnlySpan<short> pcm);

/// <summary>
/// Hands mixed sound to the person who is speaking. While Discord's window shows who that is, the answer comes from there
/// and every voice is learned on the side. When the window is covered or minimised it stops telling, and the voices
/// themselves are recognised instead, while the words are already on their way (VoiceRouter.Guess.cs). The sound of a
/// program never comes with an answer (VoiceRouter.Program.cs). Several people at once are taken apart
/// (VoiceRouter.Crowd.cs). Not safe for several threads: whoever uses it holds a lock on it.
/// </summary>
/// <param name="program">The sound of a program, not of a call: there is something to hear between the words as well.</param>
public sealed partial class VoiceRouter(VoicePrints prints, Apart? apart = null, bool program = false)
{
    const int Frame = 320, History = 400;                 // 20 ms each, eight seconds are kept
    const int Hold = 15;
    const ulong Slot = 1UL << 62;
    const double Loud = 80;                               // about -52 dB; Discord is digitally silent between words

    sealed class Voice(ulong id)
    {
        public ulong Id = id;
        public bool Active, Stranger;
        /// <summary>The user has said about some words that they are theirs.</summary>
        public bool Meant;
        /// <summary>A makeshift name of which others know already.</summary>
        public bool Announced;
        /// <summary>Their sign came with a voice, so this is not the user under another name.</summary>
        public bool Audible;
        public long Since, Until = -1;
        public int Lessons, Alone;
        /// <summary>Speech that certainly is this person's and has not been learned yet. The second was taken out of that of others.</summary>
        public readonly List<short> Lesson = [], Found = [];
        /// <summary>Whether the sign was there, for the frames that are kept.</summary>
        public readonly bool[] Signs = new bool[History];
    }

    /// <summary>Speech from one pause to the next, and how it sounded.</summary>
    sealed class Bit(long from, Heard voice)
    {
        public readonly long From = from;
        public readonly Heard Voice = voice;
        /// <summary>
        /// Those that seem to be from one person have the same voice here. That can be somebody of whom too little was heard
        /// so far to give them a name; until then it is shown as said by whoever is most alike.
        /// </summary>
        public Voice? Set, Whose;
        /// <summary>It is a part of <see cref="VoicePrints.Believe"/> of this one.</summary>
        public Voice? Counted;
    }

    /// <summary>What one person says until somebody else begins or everybody is quiet.</summary>
    sealed class Turn
    {
        public Voice? Owner;
        /// <summary>Where the words go: a person, or a line whose name follows. Zero between sentences.</summary>
        public ulong Target;
        /// <summary>Speech that is not part of <see cref="Voice"/> yet, and the last of it, without the silence inside.</summary>
        public readonly List<short> Words = [], Recent = [];
        /// <summary>The <see cref="Words"/> had to be taken out of those of others.</summary>
        public bool Found;
        /// <summary>The frame in which they begin.</summary>
        public long Fresh;
        /// <summary>Every frame in which something was said without a sign.</summary>
        public readonly List<long> Said = [];
        /// <summary>The same in pieces, and how the voice sounded in all of those that are the owner's.</summary>
        public readonly List<Bit> Bits = [];
        public Heard? Voice;
        /// <summary>The first frame that can be taken back, because nobody else has spoken as well since.</summary>
        public long Solo;
        /// <summary>What the signs taught about its owner meanwhile.</summary>
        public Heard? Taught;
        /// <summary>What the window showed while these words were said.</summary>
        public readonly List<Glance> Seen = [];
        /// <summary>Frames of speech until now, and after how many the voice is looked at again.</summary>
        public int Length, NextCheck;
        public bool Settled;
        /// <summary>The signs or the user said whose words these are. Everything else is only a good guess.</summary>
        public bool Sure;
        /// <summary>The words are over, but what a program plays meanwhile still goes there.</summary>
        public bool Over;
        /// <summary>Frames: its beginning, and the first and the last one with speech.</summary>
        public long From, First = -1, Last = -1;
        /// <summary>Whose it was when the user put something else right and left this as it is.</summary>
        public Voice? Left;
        /// <summary>On the <see cref="Clock"/>.</summary>
        public long Began, Ended = long.MaxValue;
    }

    readonly List<Voice> _people = program ? [new(1) { Stranger = true, Announced = true }] : [];
    /// <summary>Shown as speaking, yet there is no sound: the user under a nickname, or somebody they have muted.</summary>
    readonly List<Voice> _silent = [];
    readonly short[][] _pcm = [.. Enumerable.Range(0, History).Select(_ => new short[Frame])];
    readonly float[] _power = new float[History];
    readonly bool[] _loud = new bool[History];
    /// <summary>To whom every frame was given.</summary>
    readonly Turn?[] _turns = new Turn?[History];
    /// <summary>What was said lately. More of it may show whose it was, and the user can correct it.</summary>
    readonly Queue<Turn> _said = new();
    /// <summary>Something was said since all of it was looked at together.</summary>
    bool _news;
    /// <summary>The first frame of this call.</summary>
    long _begun;
    int _fill, _quiet;
    /// <summary>The last frame there is, and the one that is being decided on. In a program the second one is a little behind.</summary>
    long _newest = -1, _now = -1;
    long _alone, _resumed = -1, _lastLoud = -1000;
    /// <summary>The first word of whoever has the floor, if it certainly was theirs already, and since when there have been signs.</summary>
    long _first = long.MaxValue, _shown;
    ulong _strangers = program ? 1UL : 0, _uses;
    /// <summary>Who has the floor.</summary>
    Turn _turn = new();
    Voice? _previous;
    /// <summary>The last moment did not sound like whoever has the floor, and since when.</summary>
    bool _odd;
    long _oddSince;
    bool _live, _closed;

    /// <summary>Is this what somebody says whose name is announced by <see cref="Named"/>, rather than a person? Every time it is another number.</summary>
    public static bool IsSlot(ulong id) => id >> 62 == 1;
    /// <summary>No more than four of them are written down at the same time, so they share as many lines.</summary>
    public const int Lines = 4;
    public static int Line(ulong slot) => (int)(slot % Lines);

    public event VoiceHandler? VoiceReceived;
    /// <summary>So many of the last samples given to this person or slot were somebody else's, or come once more without the others.</summary>
    public event Action<ulong, int>? TakenBack;
    /// <summary>The words in a slot belong to this person. Zero when somebody new starts to speak there. The name of older words can change as well.</summary>
    public event Action<ulong, ulong>? Named;
    /// <summary>A voice that belongs to nobody in the list.</summary>
    public event Action<ulong>? StrangerHeard;
    public event Action<ulong, bool>? SilentChanged;
    /// <summary>The first turned out to be the second.</summary>
    public event Action<ulong, ulong>? Recognised;

    /// <summary>Milliseconds. Tests play their sound faster than it lasts, so they set another one.</summary>
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
    /// <summary>When that was, seen from the frame that is being decided on.</summary>
    long Ago(long frames) => Clock() - 20 * (_newest - _now + frames);

    /// <summary>Whether <see cref="Speaking"/> can be trusted at the moment.</summary>
    public bool Live
    {
        get => _live;
        set
        {
            if (_live == value) return;
            _live = value;
            foreach (var p in _people.Concat(_silent)) p.Active = false;
            _glances.Clear();
            // Whoever has the floor keeps it across the change.
            if (value)
            {
                _shown = _now + 1;
                Finish();
                End(_turn);
                if (_previous != null && _quiet < Hold && _people.Contains(_previous)) (_turn, _previous.Until) = (Known(_previous), _now + Hold);
            }
            else (_turn.Settled, _turn.NextCheck) = (true, _turn.Length + 30);
            (_resumed, _quiet) = (-1, 0);
            if (!value) { _people.AddRange(_silent.Where(p => p.Lessons > 0)); _silent.RemoveAll(p => p.Lessons > 0); }
            // Even a single short word is better than not knowing the voice at all.
            foreach (var p in _people)
            {
                if (!value && p.Lesson.Count >= (prints.Knows(p.Id) ? 40 : 15) * Frame) Teach(p);
                if (!value && p.Found.Count >= 15 * Frame && !prints.Knows(p.Id)) prints.Learn(p.Id, prints.Hear(CollectionsMarshal.AsSpan(p.Found), true));
                p.Found.Clear();
            }
            Change();
        }
    }

    /// <summary>Sound within the last second and a half.</summary>
    public bool Busy => _now - _lastLoud < 75;

    public void Place(ulong id) { if (!_people.Concat(_silent).Any(p => p.Id == id)) _people.Add(new Voice(id)); }

    public void Remove(ulong id)
    {
        _people.RemoveAll(p => p.Id == id);
        _silent.RemoveAll(p => p.Id == id);
        if (_turn.Owner?.Id == id) (_turn.Owner, _turn.Target) = (null, _turn.Target == id ? 0 : _turn.Target);
        if (_previous?.Id == id) _previous = null;
        foreach (var q in _crowd) if (q.Turn.Owner?.Id == id) q.End = Math.Min(q.End, _now + 1);
        foreach (var b in Lately().SelectMany(t => t.Bits)) (b.Set, b.Whose, b.Counted) = (Still(b.Set), Still(b.Whose), Still(b.Counted));

        Voice? Still(Voice? who) => who?.Id == id ? null : who;
    }

    /// <summary>The call is over. Everybody goes, but what was learned about their voices stays.</summary>
    public void Clear()
    {
        foreach (var q in _crowd.ToArray()) { Leave(q); Remember(q.Turn); }
        End(_turn);
        _people.Clear();
        _silent.Clear();
        _traces.Clear();
        _glances.Clear();
        (_previous, _odd, _resumed, _quiet, _begun) = (null, false, -1, 0, _newest + 1);
        Array.Clear(_turns);
    }

    /// <summary>Nothing more is done, although a piece of sound may still be on its way back.</summary>
    public void Close()
    {
        Clear();
        _closed = true;
        _ears?.Dispose();
        _restEars?.Dispose();
    }

    public void Speaking(ulong id, bool active)
    {
        if (_people.Concat(_silent).FirstOrDefault(p => p.Id == id) is not { } p || p.Active == active) return;
        p.Active = active;
        if (active) p.Since = _now;
        else p.Until = _now + Hold;
    }

    public void Push(ReadOnlySpan<short> mono)
    {
        while (mono.Length > 0 && !_closed)
        {
            var n = Math.Min(mono.Length, Frame - _fill);
            mono[..n].CopyTo(_pcm[(int)((_newest + 1) % History)].AsSpan(_fill));
            mono = mono[n..];
            if ((_fill += n) < Frame) return;
            _fill = 0;
            var slot = (int)(++_newest % History);
            double power = 0;
            foreach (var s in _pcm[slot]) power += s * s;
            _power[slot] = (float)(power / Frame);
            _turns[slot] = null;
            _several[slot] = false;
            if (program) { Listen(slot); continue; }
            _now = _newest;
            _loud[slot] = Math.Sqrt(power / Frame) > Loud;
            foreach (var p in _people) p.Signs[slot] = p.Active;
            if (_loud[slot]) _lastLoud = _now;
            if (_crowd.Count > 0) Crowded(); else if (_live) Told(); else Guessed();
        }
    }

    /// <summary>The oldest frame that is still there.</summary>
    long Oldest => Math.Max(0, _newest - History + 1);

    // ---- Discord says who speaks ------------------------------------------------------------------------------------

    void Told()
    {
        Sift();
        if (Meets()) { Crowded(); return; }
        Voice? next = null;
        var speaking = 0;
        foreach (var p in _people) if (p.Active) { speaking++; if (next == null || (Audible(p) != Audible(next) ? Audible(p) : p.Since < next.Since)) next = p; }
        if (_turn.Owner is { Active: false } gone && (next != null || _now > gone.Until)) End(_turn);
        // A sign that never came with a voice may be the user's, and gives way.
        if (_turn.Owner is { } unheard && next != null && !Audible(unheard) && Audible(next)) End(_turn);
        if (speaking != 1) (_alone, _first) = (_now, long.MaxValue);
        if (_turn.Owner == null && next != null)
        {
            (_turn, _alone) = (Known(next), _now);
            var (since, sure) = Onset(next);
            if (sure) TakeBack(since);
            for (var i = since; i < _now; i++) Give(_turn, i);
            // When no other sign was there, the words between a pause and the sign can only be from the same person.
            var alone = sure && speaking == 1 && since >= _shown;
            for (var i = since; alone && i <= _now; i++) alone = !_people.Exists(p => p != next && p.Signs[i % History]);
            _first = alone ? since : long.MaxValue;
        }
        if (_turn.Owner is not { } o) return;
        _turn.Target = o.Id;
        Give(_turn, _now);

        if (!o.Active || _now - _alone < 15) return;
        var before = o.Lesson.Count;
        for (var i = _now - _alone == 15 ? Math.Max(Math.Min(_first, _now), Oldest) : _now; i <= _now; i++) if (_turns[i % History] == _turn && _loud[i % History]) o.Lesson.AddRange(_pcm[i % History]);
        if (o.Lesson.Count == before) return;
        o.Audible = true;
        // Quick at first, seldom once the voice is well known.
        if (o.Lesson.Count < (o.Lessons < 4 ? 45 : 90) * Frame) return;
        if (o.Lessons++ < 12 || o.Lessons % 6 == 0) Teach(o); else o.Lesson.Clear();
    }

    /// <summary>This speech was theirs for certain.</summary>
    void Teach(Voice who)
    {
        var heard = prints.Hear(CollectionsMarshal.AsSpan(who.Lesson));
        who.Lesson.Clear();
        if (_turn.Owner == who)
        {
            // Another part of the same sentence.
            if (_turn.Taught is { } before) prints.Unlearn(who.Id, before);
            heard = _turn.Taught = prints.Likeness.Longer(_turn.Taught, heard);
        }
        prints.Learn(who.Id, heard);
        foreach (var s in _people.Where(p => p.Stranger && prints.Same(p.Id, heard) > 4).ToList()) Merge(s.Id, who.Id);
    }

    /// <summary>The signs say that this person speaks.</summary>
    Turn Known(Voice who) => new() { Owner = who, Target = who.Id, Sure = true, From = _now, Began = Ago(0) };

    /// <summary>A makeshift name was a member all along.</summary>
    public void Merge(ulong stranger, ulong user)
    {
        if (_people.Find(p => p.Id == stranger) is not { Stranger: true } s || _people.Concat(_silent).FirstOrDefault(p => p.Id == user) is not { } known || s == known) return;
        prints.Move(stranger, user);
        foreach (var t in Lately())
        {
            if (t.Owner == s) t.Owner = known;
            if (t.Target == stranger) t.Target = user;
            foreach (var b in t.Bits) (b.Set, b.Whose, b.Counted) = (Who(b.Set), Who(b.Whose), Who(b.Counted));
        }
        if (_previous == s) _previous = known;
        Remove(stranger);
        Recognised?.Invoke(stranger, user);
        // One voice without a name, one name without a voice.
        var unheard = _people.Where(p => !p.Stranger && !prints.Knows(p.Id)).ToList();
        if (unheard.Count == 1 && _people.Where(p => p.Stranger).ToList() is [var other]) Merge(other.Id, unheard[0].Id);

        Voice? Who(Voice? p) => p == s ? known : p;
    }

    /// <summary>Everything that was said in the last minutes or is being said now.</summary>
    Turn[] Lately() => [.. _said.Append(_turn).Concat(_crowd.Select(q => q.Turn)).Distinct()];

    /// <summary>Puts people whose sign never comes with sound aside, and brings them back when it does.</summary>
    void Sift()
    {
        for (var i = _people.Count - 1; i >= 0; i--)
        {
            var p = _people[i];
            // Those who have been heard may also just be thinking.
            var patience = p.Lessons == 0 ? 50 : 120;
            if (!p.Active || _now - p.Since < patience || _now - _lastLoud < patience) continue;
            _people.RemoveAt(i);
            _silent.Add(p);
            (p.Alone, p.Audible) = (0, false);
            if (_turn.Owner == p) _turn = new();
            if (p.Lessons == 0) SilentChanged?.Invoke(p.Id, true);
        }
        for (var i = _silent.Count - 1; i >= 0; i--)
        {
            var p = _silent[i];
            // Whoever was heard before had only been thinking. Their next sign counts again, and so does this one as soon as there are two voices.
            if (!(p.Lessons > 0 && (!p.Active || _loud[_now % History] && Second())))
            {
                if (!p.Active || !_loud[_now % History] || _people.Exists(o => o.Active)) { if (!p.Active) p.Alone = 0; continue; }
                if (++p.Alone < (p.Lessons == 0 ? 25 : 8)) continue;
            }
            _silent.RemoveAt(i);
            _people.Add(p);
            if (p.Lessons == 0) SilentChanged?.Invoke(p.Id, false);
        }
    }

    /// <summary>
    /// First frame of what is being said now, because Discord's sign comes a little later than the sound, and whether a
    /// pause shows that it is.
    /// </summary>
    (long, bool) Onset(Voice who)
    {
        long start = _now, oldest = Math.Max(0, _now - 45);
        int quiet = 0, words = 0;
        for (var i = _now; ; i--)
        {
            // Somebody else's words without a pause in between: the sign is a fifth of a second late.
            if (words > 25 || words > 0 && i < oldest) return (Math.Max(oldest, _now - 10), false);
            if (i < oldest) break;
            var slot = i % History;
            var taken = _loud[slot] && _turns[slot] is { } t && t.Owner != who;
            // Before a pause it was not this person any more, unless nobody has claimed those words.
            if (quiet >= 3 && (start != _now || taken)) break;
            if (!_loud[slot]) { quiet++; continue; }
            if (taken || words > 0) words++;
            (start, quiet) = (i, 0);
        }
        var early = start;
        while (early > oldest && early > start - 3 && !_loud[(early - 1) % History]) early--;
        return (early, true);
    }

    // ---- where the words go -----------------------------------------------------------------------------------------

    /// <summary>What was given to somebody since that frame was not theirs, or comes once more.</summary>
    void TakeBack(long since)
    {
        for (var i = Math.Max(since, Oldest); i <= _newest;)
        {
            if (_turns[i % History] is not { } t || t == Shared) { i++; continue; }
            var from = i;
            for (; i <= _newest && _turns[i % History] == t; i++) _turns[i % History] = null;
            Unsee(t, from);
            TakenBack?.Invoke(t.Target, (int)(i - from) * Frame);
        }
    }

    void Give(Turn turn, long frame)
    {
        var slot = frame % History;
        _turns[slot] = turn;
        // While the signs tell who speaks, only the last two seconds are kept, for the case that the user corrects it.
        if (_live && _loud[slot]) { Keep(turn.Words, _pcm[slot], 100); (turn.First, turn.Last) = (turn.First < 0 ? frame : turn.First, frame); }
        VoiceReceived?.Invoke(turn.Target, _pcm[slot]);
    }

    /// <summary>The last so many frames.</summary>
    static void Keep(List<short> speech, ReadOnlySpan<short> pcm, int most)
    {
        if (speech.Count >= (most + 25) * Frame) speech.RemoveRange(0, 25 * Frame);
        speech.AddRange(pcm);
    }

    /// <summary>These words are over.</summary>
    void End(Turn turn)
    {
        if (!turn.Over) Remember(turn);
        if (_turn == turn) _turn = new();
    }

    /// <summary>Keeps in mind how these words sounded.</summary>
    void Remember(Turn turn)
    {
        if (turn == _all) { turn.Words.Clear(); return; }
        Weigh(turn, 10);
        turn.Words.Clear();
        turn.Recent.Clear();
        if (turn.Target == 0) return;
        turn.Ended = Ago(0);
        if (!turn.Sure && turn is { Owner: { Stranger: false } who, Voice: { } voice } && Proven(turn, who))
        {
            (turn.Sure, turn.Taught, who.Audible, _news) = (true, voice, true, true);
            prints.Learn(who.Id, voice);
        }
        Add(turn);
        if (!_live && _news) Reconsider();
    }

    void Add(Turn turn)
    {
        _said.Enqueue(turn);
        if (_said.Count > 400) _said.Dequeue();
        // Whoever has no name has nothing but these words, so they are not forgotten when others take their place.
        if (_said.Count > Compared && _said.ElementAt(_said.Count - 1 - Compared) is { Sure: false, Taught: null, Voice: { } voice, Owner: { Stranger: true } who } old) prints.Learn(who.Id, old.Taught = voice);
        _news |= turn.Bits.Count > 0;
    }

    /// <param name="later">So many of the last frames have to wait.</param>
    void Weigh(Turn turn, int least, int later = 0)
    {
        if (turn.Words.Count < least * Frame) return;
        var n = turn.Words.Count - later * Frame;
        var heard = prints.Hear(CollectionsMarshal.AsSpan(turn.Words)[..n], turn.Found);
        turn.Voice = prints.Likeness.Longer(turn.Voice, heard);
        turn.Bits.Add(new(turn.Fresh, heard));
        (turn.Fresh, _news) = (turn.Last - later, true);
        turn.Words.RemoveRange(0, n);
    }

    /// <summary>What was said since that frame was somebody else's.</summary>
    /// <param name="said">The frames of this turn in which something was said, as far as they are known.</param>
    void Cut(Turn turn, long since, IReadOnlyCollection<long> said)
    {
        var all = said.Count(f => f >= since);
        if (all == 0) return;
        turn.Last = said.Where(f => f < since).DefaultIfEmpty(Math.Max(turn.First, since - 1)).Max();
        turn.Said.RemoveAll(f => f >= since);
        turn.Length = Math.Max(0, turn.Length - all);
        Drop(turn.Words, said.Count(f => f >= Math.Max(since, turn.Fresh)));
        Drop(turn.Recent, all);
        // A piece counts for whom most of it was.
        var (bits, end) = (turn.Bits.Count, turn.Fresh);
        for (var i = bits - 1; i >= 0 && (turn.Bits[i].From + end) / 2 >= since; i--) { end = turn.Bits[i].From; turn.Bits.RemoveAt(i); }
        if (turn.Bits.Count < bits) turn.Voice = Together(turn.Bits);

        static void Drop(List<short> words, int frames) => words.RemoveRange(Math.Max(0, words.Count - frames * Frame), Math.Min(words.Count, frames * Frame));
    }

    Heard? Together(IEnumerable<Bit> bits) => bits.Aggregate((Heard?)null, (sum, b) => prints.Likeness.Longer(sum, b.Voice));

    // ---- what the user knows better -----------------------------------------------------------------------------------

    /// <summary>The user says who a makeshift name is. What sounds like the rest of it is certain from now on.</summary>
    public void Identify(ulong stranger, ulong user)
    {
        if (_closed) return;
        var theirs = Array.FindAll(Lately(), t => t.Owner?.Id == stranger);
        Merge(stranger, user);
        foreach (var t in theirs)
        {
            if (t.Sure || t.Owner?.Id != user || t.Voice is not { } voice || prints.Same(user, voice) < 0) continue;
            if (t.Taught == null) prints.Learn(user, voice);
            (t.Sure, t.Taught) = (true, voice);
        }
        if (_people.Find(p => p.Id == user) is { } real) Agree(real);
        Reconsider();
    }

    /// <summary>Whoever puts one name right has seen the others as well, and would have said so if they were wrong.</summary>
    void Agree(Voice meant)
    {
        meant.Meant = true;
        foreach (var t in Lately()) t.Left = t.Owner;
    }

    /// <summary>
    /// The user says that this was the second person. From now on both voices are known better, and other words may find
    /// their owner through it as well.
    /// </summary>
    /// <param name="from">A slot, or somebody who seemed to speak more or less between those two moments of <see cref="Environment.TickCount64"/>.</param>
    /// <param name="to">Zero for a voice that was not noticed yet.</param>
    /// <returns>Whose it is now. Zero if nobody knows any more how it sounded.</returns>
    public ulong Correct(ulong from, ulong to, long since, long until)
    {
        if (_closed) return 0;
        long Length(Turn t) => Math.Min(t.Ended, Clock()) - t.Began;
        long Common(Turn t) => Math.Min(until, t.Began + Length(t)) - Math.Max(since, t.Began);
        var wrong = Array.FindAll(Lately(), t => t != _all && (IsSlot(from) ? t.Target == from : t.Target != 0 && t.Owner?.Id == from));
        if (!IsSlot(from) && wrong.Length > 0)
        {
            var near = wrong.MaxBy(Common)!;
            wrong = Array.FindAll(wrong, t => t == near ? Common(t) > -1500 : 2 * Common(t) > Math.Min(until - since, Length(t)));
        }
        if (to == 0)
        {
            if (wrong.Length == 0) return 0;
            _people.Add(new(to = ++_strangers) { Stranger = true, Announced = true });
            StrangerHeard?.Invoke(to);
        }
        if (_people.Concat(_silent).FirstOrDefault(p => p.Id == to) is not { } right)
        {
            // They have left the call. A voice that a program has not played for minutes is back, though.
            right = new(to) { Stranger = program, Announced = true };
            if (program) { _people.Add(right); _strangers = Math.Max(_strangers, to); }
        }
        foreach (var t in wrong)
        {
            if (t.Ended == long.MaxValue) Weigh(t, 10);
            // What the signs or the user said before was taken for certain.
            if (t.Taught != null && t.Owner != null) prints.Unlearn(t.Owner.Id, t.Taught);
            var heard = t.Taught ?? Together(t.Bits) ?? t.Voice;
            if (heard != null) prints.Learn(to, heard);
            Name(t, right);
            (t.Sure, t.Settled, t.Taught) = (true, true, heard);
        }
        Agree(right);
        Reconsider();
        return to;
    }
}
