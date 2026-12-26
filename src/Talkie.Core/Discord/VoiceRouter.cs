using System.Runtime.InteropServices;

namespace Talkie.Discord;

/// <summary>
/// Hands Discord's mixed sound to the person who is speaking. While Discord's window shows who that is, the answer comes
/// from there and every voice is learned on the side. When the window is covered or minimised it stops telling, and the
/// voices themselves are recognised instead, while the words are already on their way.
/// </summary>
public sealed class VoiceRouter(VoicePrints prints)
{
    const int Frame = 320, History = 75;                  // 20 ms each, one and a half seconds are kept
    const int Hold = 15, TurnEnd = 30;
    const ulong Slot = 1UL << 62;
    const double Loud = 80;                               // about -52 dB; Discord is digitally silent between words

    sealed class Voice(ulong id)
    {
        public readonly ulong Id = id;
        public bool Active, Stranger;
        public long Since, Until = -1;
        public int Lessons, Alone;
        /// <summary>Speech that certainly is this person's and has not been learned yet.</summary>
        public readonly List<short> Lesson = [];
    }

    readonly List<Voice> _people = [];
    /// <summary>Shown as speaking, yet there is no sound: the user under a nickname, or somebody they have muted.</summary>
    readonly List<Voice> _silent = [];
    readonly short[][] _pcm = [.. Enumerable.Range(0, History).Select(_ => new short[Frame])];
    readonly bool[] _loud = new bool[History];
    readonly ulong[] _givenTo = new ulong[History];
    readonly List<short> _words = [];
    int _fill, _quiet, _nextCheck;
    long _now = -1, _alone = 0, _resumed = -1;
    ulong _strangers;
    /// <summary>Who has the floor.</summary>
    Voice? _owner, _previous, _suspect;
    long _suspectSince;
    /// <summary>Where the words go: a person, or a line whose name follows. Zero between sentences.</summary>
    ulong _target;
    int _slot;
    bool _taught, _holding, _longGap, _settled;
    /// <summary>The signs stopped in the middle of this speech, so its owner is still certain.</summary>
    bool _certain;
    bool _live;

    /// <summary>Is this a line whose owner is announced by <see cref="Named"/>, rather than a person?</summary>
    public static bool IsSlot(ulong id) => id >> 62 == 1;
    /// <summary>The three slots there are.</summary>
    public static IEnumerable<ulong> Slots => [Slot, Slot + 1, Slot + 2];

    public event VoiceHandler? VoiceReceived;
    /// <summary>The words in a slot belong to this person. Zero when somebody new starts to speak there.</summary>
    public event Action<ulong, ulong>? Named;
    /// <summary>A voice that belongs to nobody in the list.</summary>
    public event Action<ulong>? StrangerHeard;
    public event Action<ulong, bool>? SilentChanged;
    /// <summary>The first turned out to be the second.</summary>
    public event Action<ulong, ulong>? Recognised;

    /// <summary>Whether <see cref="Speaking"/> can be trusted at the moment.</summary>
    public bool Live
    {
        get => _live;
        set
        {
            if (_live == value) return;
            _live = value;
            foreach (var p in _people.Concat(_silent)) p.Active = false;
            if (value) Finish();
            // Whoever has the floor keeps it across the change.
            if (_owner != null) (_owner.Until, _target) = (_now + Hold, value ? 0 : _owner.Id);
            (_resumed, _quiet, _nextCheck, _settled, _certain) = (-1, 0, 30, true, !value && _owner != null);
            _words.Clear();
            if (!value) { _people.AddRange(_silent.Where(p => p.Lessons > 0)); _silent.RemoveAll(p => p.Lessons > 0); }
            // Even a single short sentence is better than not knowing the voice at all.
            foreach (var p in _people)
                if (!value && !prints.Knows(p.Id) && p.Lesson.Count >= 20 * Frame) { prints.Learn(p.Id, prints.Print(CollectionsMarshal.AsSpan(p.Lesson))); p.Lesson.Clear(); }
        }
    }

    /// <summary>Sound within the last second and a half.</summary>
    public bool Busy => _now - _lastLoud < 75;
    long _lastLoud = -1000;

    public void Place(ulong id) { if (!_people.Concat(_silent).Any(p => p.Id == id)) _people.Add(new Voice(id)); }

    public void Remove(ulong id)
    {
        _people.RemoveAll(p => p.Id == id);
        _silent.RemoveAll(p => p.Id == id);
        if (_owner?.Id == id) _owner = null;
        if (_previous?.Id == id) _previous = null;
        if (_target == id) _target = 0;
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
        while (mono.Length > 0)
        {
            var n = Math.Min(mono.Length, Frame - _fill);
            mono[..n].CopyTo(_pcm[(int)((_now + 1) % History)].AsSpan(_fill));
            mono = mono[n..];
            if ((_fill += n) < Frame) return;
            _fill = 0;
            var slot = (int)(++_now % History);
            double power = 0;
            foreach (var s in _pcm[slot]) power += s * s;
            _loud[slot] = Math.Sqrt(power / Frame) > Loud;
            _givenTo[slot] = 0;
            if (_loud[slot]) _lastLoud = _now;
            if (_live) Told(); else Guessed();
        }
    }

    // ---- Discord says who speaks ------------------------------------------------------------------------------------

    void Told()
    {
        Sift();
        Voice? next = null;
        var speaking = 0;
        foreach (var p in _people) if (p.Active) { speaking++; if (next == null || p.Since < next.Since) next = p; }
        if (_owner is { Active: false } gone && (next != null || _now > gone.Until)) _owner = null;
        if (speaking != 1) _alone = _now;
        if (_owner == null && next != null)
        {
            (_owner, _alone) = (next, _now);
            for (var i = Onset(next); i < _now; i++) Give(next, i);
        }
        if (_owner is not { } o) return;
        Give(o, _now);

        if (!o.Active || _now - _alone < 15 || !_loud[_now % History]) return;
        o.Lesson.AddRange(_pcm[_now % History]);
        // Quick at first, seldom once the voice is well known.
        if (o.Lesson.Count < (o.Lessons < 4 ? 45 : 90) * Frame) return;
        if (o.Lessons++ < 12 || o.Lessons % 6 == 0)
        {
            var print = prints.Print(CollectionsMarshal.AsSpan(o.Lesson));
            prints.Learn(o.Id, print);
            foreach (var s in _people.Where(p => p.Stranger && prints.Score(p.Id, print) > .5f).ToList()) Merge(s.Id, o.Id);
        }
        o.Lesson.Clear();
    }

    /// <summary>A makeshift name was a member all along.</summary>
    public void Merge(ulong stranger, ulong user)
    {
        if (_people.Find(p => p.Id == stranger) is not { Stranger: true } s || _people.Find(p => p.Id == user) is not { } known) return;
        prints.Move(stranger, user);
        if (_owner == s) _owner = known;
        if (_previous == s) _previous = known;
        if (_target == stranger) _target = user;
        Remove(stranger);
        Recognised?.Invoke(stranger, user);
        // One voice without a name, one name without a voice.
        var unheard = _people.Where(p => !p.Stranger && !prints.Knows(p.Id)).ToList();
        if (unheard.Count == 1 && _people.Where(p => p.Stranger).ToList() is [var other]) Merge(other.Id, unheard[0].Id);
    }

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
            p.Alone = 0;
            if (_owner == p) _owner = null;
            if (p.Lessons == 0) SilentChanged?.Invoke(p.Id, true);
        }
        for (var i = _silent.Count - 1; i >= 0; i--)
        {
            var p = _silent[i];
            if (!p.Active || !_loud[_now % History] || _people.Exists(o => o.Active)) { if (!p.Active) p.Alone = 0; continue; }
            if (++p.Alone < (p.Lessons == 0 ? 25 : 8)) continue;
            _silent.RemoveAt(i);
            _people.Add(p);
            if (p.Lessons == 0) SilentChanged?.Invoke(p.Id, false);
        }
    }

    /// <summary>First frame of what is being said now. Discord's sign comes a little later than the sound.</summary>
    long Onset(Voice who)
    {
        long start = _now, oldest = Math.Max(0, _now - 45);
        int quiet = 0, words = 0;
        var taken = false;
        for (var i = _now; i >= oldest; i--)
        {
            var slot = i % History;
            if (_loud[slot])
            {
                if (_givenTo[slot] != 0 && _givenTo[slot] != who.Id) taken = true;
                // Somebody else's words without a pause in between: the sign is a fifth of a second late.
                if (taken && ++words > 25) return Math.Max(oldest, _now - 10);
                (start, quiet) = (i, 0);
            }
            else if (start != _now && ++quiet >= 3) break;
        }
        var early = start;
        while (early > oldest && early > start - 3 && !_loud[(early - 1) % History]) early--;
        return early;
    }

    void Give(Voice who, long frame) => Give(who.Id, frame);

    void Give(ulong target, long frame)
    {
        _givenTo[frame % History] = target;
        VoiceReceived?.Invoke(target, _pcm[frame % History]);
    }

    // ---- nobody says who speaks -------------------------------------------------------------------------------------

    /// <summary>
    /// Words are passed on at once, on a line without a name; the name follows as soon as the voice is recognised, and
    /// can still be corrected. After a short pause inside a sentence somebody else may have taken over: that is checked
    /// before the words are added to the open line.
    /// </summary>
    void Guessed()
    {
        var (loud, gap) = (_loud[_now % History], _quiet);
        _quiet = loud ? 0 : _quiet + 1;
        if (gap >= 3) _certain = false;
        if (_target == 0) { if (loud && _loud[(_now + History - 1) % History]) Begin(); return; }

        if (loud && gap >= 3 && _resumed < 0 && _owner != null && _people.Count > 1)
        {
            // Tiny gaps are part of ordinary words, so nothing waits for them.
            (_resumed, _holding, _longGap, _nextCheck) = (_now, gap >= 6, gap >= 15, 12);
            _words.Clear();
        }
        if (loud) _words.AddRange(_pcm[_now % History]);
        if (_resumed < 0 || !_holding) Give(_target, _now);
        var last = _quiet >= TurnEnd;
        if (_resumed >= 0) { if (last || _words.Count >= _nextCheck * Frame || _now - _resumed > 60) Resume(last || _now - _resumed > 60); }
        else if (loud && _words.Count >= _nextCheck * Frame) { if (_settled && _owner != null) Doubt(_owner); else Judge(false); }
        if (last) { Finish(); (_owner, _target) = (null, 0); }
    }

    void Begin()
    {
        _words.Clear();
        (_owner, _taught, _settled, _resumed, _nextCheck) = (null, false, false, -1, 14);
        // Only one other person: no question who it is.
        if (_people.Count == 1) (_owner, _target) = (_people[0], _people[0].Id); else Unnamed();
        for (var i = Math.Max(0, _now - 4); i <= _now; i++)
        {
            Give(_target, i);
            if (_loud[i % History]) _words.AddRange(_pcm[i % History]);
        }
    }

    void Unnamed()
    {
        _target = Slot + (ulong)(_slot = (_slot + 1) % 3);
        _owner = null;
        Named?.Invoke(_target, 0);
    }

    void Name(Voice who)
    {
        if (_owner == who) return;
        _owner = who;
        if (IsSlot(_target)) Named?.Invoke(_target, who.Id); else _target = who.Id;
    }

    /// <summary>Somebody else has been speaking since that frame.</summary>
    void Switch(Voice? who, long since)
    {
        if (who == null) Unnamed(); else (_owner, _target) = (who, who.Id);
        for (var i = Math.Max(since - 2, _now - History + 1); i <= _now; i++) Give(_target, i);
        (_resumed, _suspect, _taught, _settled, _nextCheck) = (-1, null, false, who != null, _words.Count / Frame + (who == null ? 8 : 20));
    }

    void Finish()
    {
        if (_target == 0) return;
        if (_resumed >= 0) Resume(true);
        if (_owner == null) Judge(true);
        if (_owner != null) _previous = _owner;
        _words.Clear();
    }

    (Voice? Best, float Score, float Margin) Rank(float[] print)
    {
        Voice? best = null;
        float first = -1, second = 0;
        foreach (var p in _people)
        {
            var s = prints.Score(p.Id, print);
            if (s > first) (best, second, first) = (s < 0 ? null : p, Math.Max(first, 0), s);
            else if (s > second) second = s;
        }
        return (best, first, first - second);
    }

    /// <summary>Whose voice is it? The more has been said, the less similarity is needed.</summary>
    void Judge(bool last)
    {
        var frames = _words.Count / Frame;
        _nextCheck = frames + (frames < 32 ? 6 : 14);
        if (frames < 8) return; // a click, not a word
        var print = prints.Print(CollectionsMarshal.AsSpan(_words));
        var (best, score, margin) = Rank(print);
        var unheard = _people.Where(p => !p.Stranger && !prints.Knows(p.Id)).ToList();
        // Measured on 25 voices: half a second names 95 % correctly and nobody wrongly. While somebody's voice is still
        // unknown, a faint likeness may just as well be theirs, so more is asked for.
        var (enough, apart) = unheard.Count == 0 ? frames < 26 ? (.3f, .1f) : (.25f, .05f) : frames < 45 ? (.35f, .12f) : (.4f, .15f);
        if (best != null && score > enough && margin > apart && (_owner == null || score - Math.Max(0, prints.Score(_owner.Id, print)) > .08f)) Name(best);
        if (_owner == best && score > .5f && margin > .2f && frames >= 40 && !_taught)
        {
            _taught = true;
            prints.Learn(best!.Id, print);
            // With more to compare, a voice without a name may turn out to be a member's.
            if (best.Stranger && _people.Find(p => !p.Stranger && prints.Alike(p.Id, best.Id) > .4f) is { } known) Merge(best.Id, known.Id);
        }
        if (frames >= 75) _settled = _owner != null;
        if (_owner != null && (frames < 75 || score > .05f)) return;
        if (!last && frames < 75) return;

        if (unheard.Count == 0 && _people.Exists(p => !p.Stranger) && (frames < 60 || score > .05f)) { if ((best ?? _previous) is { } likely) Name(likely); return; }
        // Too little to tell a new voice from a mumble.
        if (frames < 60) { if (score > .2f && margin > .05f) Name(best!); else if (unheard.Count == 1) Name(unheard[0]); return; }
        // A voice like nobody's: a member who has not been heard yet, or somebody who came after Discord was covered.
        if (unheard.Count == 1) { prints.Learn(unheard[0].Id, print); Name(unheard[0]); return; }
        var who = new Voice(++_strangers) { Stranger = true };
        prints.Learn(who.Id, print);
        _people.Add(who);
        StrangerHeard?.Invoke(who.Id);
        Name(who);
    }

    /// <summary>Speech goes on after a short pause. Still the same person?</summary>
    void Resume(bool last)
    {
        var frames = _words.Count / Frame;
        var since = _resumed;
        if (frames >= 8)
        {
            var print = prints.Print(CollectionsMarshal.AsSpan(_words));
            var (best, score, _) = Rank(print);
            var same = prints.Score(_owner!.Id, print);
            var (enough, apart) = _longGap ? (.25f, .05f) : frames < 26 ? (.4f, .2f) : (.3f, .12f);
            if (best != null && best != _owner && score > enough && score - Math.Max(0, same) > apart) { Switch(best, since); return; }
            var known = prints.Knows(_owner.Id);
            // Not clearly the same person after a real pause: the words get a line of their own, the name follows.
            if (known && same < .2f && frames >= (_longGap ? 20 : 28)) { Switch(null, since); return; }
            // People mostly go on themselves, the more so the shorter the pause.
            if (!last && known && frames < 28 && (best != _owner || same < (_longGap ? .25f : .15f))) { _nextCheck = frames + 4; return; }
        }
        _resumed = -1;
        if (_holding) for (var i = Math.Max(since, _now - History + 1); i <= _now; i++) Give(_target, i);
        (_nextCheck, _settled, _suspect) = (frames + 20, true, null);
    }

    /// <summary>Somebody else may have taken over without any pause.</summary>
    void Doubt(Voice current)
    {
        _nextCheck = _words.Count / Frame + 15;
        var recent = CollectionsMarshal.AsSpan(_words);
        recent = recent[Math.Max(0, recent.Length - 35 * Frame)..];
        var print = prints.Print(recent);
        if (_certain) { prints.Learn(current.Id, print); return; }
        var (best, score, _) = Rank(print);
        if (best == null || best == current || score < .33f || score - Math.Max(0, prints.Score(current.Id, print)) < .15f) { _suspect = null; return; }
        // One odd moment happens in every voice; two in a row do not.
        if (_suspect != best) { (_suspect, _suspectSince, _nextCheck) = (best, _now - 15, _words.Count / Frame + 12); return; }
        _suspect = null;
        Switch(best, _suspectSince);
    }
}
