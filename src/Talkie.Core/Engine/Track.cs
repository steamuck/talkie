using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Talkie.Engine;

/// <summary>What the recognition thread learned; the engine turns it into captions.</summary>
interface ITrackSink
{
    void Speaking(Track track, bool active);
    /// <summary>The open sentence grew. <paramref name="settled"/> is the part whose last word is known to be complete.</summary>
    void Open(Track track, long id, string? language, string text, string settled, long stamp);
    /// <param name="checking">The second listener is still at it; the same sentence is closed once more when it is done.</param>
    void Closed(Track track, long id, string? language, string text, long stamp, bool checking);
    void Withdrawn(Track track, long id);
    /// <summary>The second listener has an answer for this speaker.</summary>
    void Wake();
}

/// <summary>
/// One speaker. Runs entirely on the recognition thread, except <see cref="Enqueue"/>. Silence only costs a voice
/// detector step; the recogniser sees nothing but speech, with a fresh stream for every utterance.
/// </summary>
sealed class Track(int id, TrackSettings settings, IVoiceDetector vad, IReadOnlyList<string> expected, ITrackSink sink) : IDisposable
{
    const int Frame = VadModel.FrameSamples, Rate = 16000;
    const int PreRollFrames = 20, EndQuiet = Rate * 48 / 100, Breath = Rate * 19 / 100;
    /// <summary>Endless speech is cut at a breath first, later at any gap, and at last anywhere.</summary>
    const int BreathLimit = Rate * 10, GapLimit = Rate * 18, HardLimit = Rate * 30;
    static readonly long MergeWindow = Stopwatch.Frequency, Patience = Stopwatch.Frequency * 4;
    /// <summary>However many words are said to be on their way: for longer than this nobody waits for them.</summary>
    const int LongestHold = Rate * 4;
    const int MergeWords = 12;
    static long _nextCaption;

    /// <param name="Prefix">What the caption said before this utterance continued it.</param>
    sealed record Part(long Id, string Prefix, string Text);
    /// <summary>Captions that were finished together, and their sound.</summary>
    /// <param name="Before">The unfinished sentence the first of them continued.</param>
    /// <param name="Start">When the sound began, and when the last word was over.</param>
    sealed record Past(List<Part> Parts, Unfinished? Before, string? Language, float[] Audio, long Start, long End);

    sealed class Utterance
    {
        public required ISpeechStream Stream;
        public readonly List<float> Audio = [];
        public string Text = "", Prefix = "";
        public int SegmentStart, Quiet;
        public long CaptionId;
        /// <summary>When the first sample was heard.</summary>
        public long Start;
        /// <summary>Leading characters that stay as they are.</summary>
        public int Fixed;
        public float Sure;
        public bool Unchanged, Shown, Paused;
        public string? Language;
        public IReadOnlyList<(int Char, int Sample)> Times = [];
        /// <summary>Samples at the beginning whose captions are finished.</summary>
        public int Closed;
        /// <summary>The unfinished sentence this utterance continues.</summary>
        public Unfinished? Before;
        public Check? Check;
        /// <summary>The captions just closed, and what the first of them continued.</summary>
        public readonly List<Part> Parts = [];
        public Unfinished? Origin;
    }

    /// <param name="Back">Not sound, but how much of the sound before is taken back.</param>
    /// <param name="Anew">Not sound either: from here on somebody else speaks.</param>
    readonly record struct Arrival(float[] Samples, long Stamp, int Back = 0, bool Anew = false);
    sealed record Unfinished(long Id, string Text, string? Language, long At);
    sealed record Waiting(Check Check, List<Part> Parts, string? Language, long Stamp, long Since);

    readonly Lock _gate = new();
    readonly Queue<Arrival> _inbox = new();
    readonly float[] _frame = new float[Frame];
    readonly float[][] _preRoll = [.. Enumerable.Range(0, PreRollFrames).Select(_ => new float[Frame])];
    readonly float[] _silence = new float[Frame];
    readonly List<Waiting> _waiting = [];
    /// <summary>What was finished in the last seconds, in case some of the words were somebody else's.</summary>
    readonly List<Past> _past = [];
    /// <summary>Samples heard so far.</summary>
    long _time;
    long _lastArrival, _silenceFed;
    int _fill, _preCount, _preNext, _speechFrames, _queued;
    long _stamp;
    readonly float[] _louder = new float[Frame];
    float _level = .001f;
    Utterance? _now;
    volatile bool _expecting;
    /// <summary>The language of this speaker, and whether more than a word or two says so.</summary>
    string? _usual = settings.Likely is { } l && expected.Contains(l) ? l : null;
    bool _known = true;
    Unfinished? _carry;

    public int Id => id;
    public TrackSettings Settings { get; set; } = settings;
    public bool Closing { get; set; }
    volatile bool _held;
    /// <summary>More words are on their way, so nothing that is missing counts as a pause.</summary>
    public bool Held { get => _held; set => _held = value; }
    public bool IsSpeaking => _now != null;
    /// <summary>A sentence is still with the second listener.</summary>
    public bool Pending => _waiting.Count > 0;
    int _claimed;
    /// <summary>One thread at a time works on a speaker. A track that was disposed of is never given back.</summary>
    public bool Claim() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;
    public void Release() => Volatile.Write(ref _claimed, 0);
    public int QueuedSamples => Volatile.Read(ref _queued);

    public void Enqueue(float[] samples)
    {
        lock (_gate) _inbox.Enqueue(new(samples, Stopwatch.GetTimestamp()));
        Interlocked.Add(ref _queued, samples.Length);
    }

    /// <summary>The last samples are not to count.</summary>
    public void TakeBack(int samples) { lock (_gate) _inbox.Enqueue(new([], 0, samples)); }

    /// <summary>What follows is said by somebody else: another language, and never the end of the sentence before.</summary>
    public void Renew() { lock (_gate) _inbox.Enqueue(new([], 0, Anew: true)); }

    /// <summary>Forgets the detected language: the user changed the settings, or now it is known who speaks.</summary>
    public void Relearn() => (_usual, _known, _expecting) = (Settings.Likely is { } l && expected.Contains(l) ? l : null, true, true);

    /// <summary>Handles everything that arrived. Returns false when there was nothing to do.</summary>
    public bool Pump(IListeners asr)
    {
        if (_waiting.Count > 0) Improve(asr);
        var worked = false;
        if (_expecting) { _expecting = false; if (Settings.Language == null) _now?.Stream.Expect(_usual); }
        while (true)
        {
            Arrival item;
            lock (_gate) if (!_inbox.TryDequeue(out item)) break;
            worked = true;
            if (item.Back > 0) { Forget(asr, item.Back); continue; }
            if (item.Anew) { Restart(asr); continue; }
            _stamp = _lastArrival = item.Stamp;
            _silenceFed = 0;
            Feed(asr, item.Samples);
            Interlocked.Add(ref _queued, -item.Samples.Length);
        }
        // Applications and voice channels send nothing at all while quiet, so the pause has to be filled in here.
        if (!worked && _now != null)
        {
            var missing = (Stopwatch.GetTimestamp() - _lastArrival) * Rate / Stopwatch.Frequency;
            while (_now != null && missing > (_held ? LongestHold : Rate / 5) && _silenceFed + Frame <= missing) { _silenceFed += Frame; worked = true; Feed(asr, _silence); }
        }
        if (worked && _now != null) Decode(asr);
        if (Closing && _now != null) End(asr);
        return worked;
    }

    void Feed(IListeners asr, ReadOnlySpan<float> span)
    {
        while (span.Length > 0)
        {
            var n = Math.Min(Frame - _fill, span.Length);
            span[..n].CopyTo(_frame.AsSpan(_fill));
            span = span[n..];
            if ((_fill += n) < Frame) break;
            _fill = 0;
            OnFrame(asr);
        }
    }

    void Restart(IListeners asr)
    {
        if (_now != null) End(asr);
        (_carry, _fill, _preCount, _speechFrames, _silenceFed) = (null, 0, 0, 0, 0);
        _past.Clear();
        Relearn();
    }

    /// <summary>Goes back to where everything was before the last samples came.</summary>
    void Forget(IListeners asr, int samples)
    {
        // What was filled in for the pause since then goes as well, and is filled in again.
        samples += (int)_silenceFed;
        _silenceFed = 0;
        var part = Math.Min(_fill, samples);
        _fill -= part;
        samples -= part;
        if (samples == 0) return;
        _time -= samples;
        if (_now is { } u)
        {
            u.Check?.Cancel();
            u.Stream.Dispose();
            var rest = CollectionsMarshal.AsSpan(u.Audio)[u.Closed..];
            Again(asr, rest[..Math.Max(0, rest.Length - samples)], u.Start + u.Closed, u.Language, u.CaptionId, u.Before, u.Shown);
        }
        else for (_speechFrames = 0; samples > 0 && _preCount > 0; samples -= Frame, _preCount--) _preNext = (_preNext + PreRollFrames - 1) % PreRollFrames;
        // Finished captions that lose some of their words are open once more, with those that are left.
        while (_past.Count > 0 && _past[^1] is var p && p.End > _time)
        {
            _past.RemoveAt(_past.Count - 1);
            if (_waiting.Find(w => w.Parts == p.Parts) is { } w) { w.Check.Cancel(); _waiting.Remove(w); }
            foreach (var x in p.Parts.Skip(1)) sink.Withdrawn(this, x.Id);
            Again(asr, p.Audio.AsSpan(0, (int)Math.Clamp(_time - p.Start, 0, p.Audio.Length)), p.Start, p.Language, p.Parts[0].Id, p.Before, true);
        }
    }

    /// <summary>Begins once more with what is left of an utterance, or forgets that it ever was.</summary>
    void Again(IListeners asr, ReadOnlySpan<float> rest, long start, string? language, long caption, Unfinished? before, bool shown)
    {
        _preCount = _speechFrames = 0;
        var (was, usual) = (_now != null, language ?? _usual);
        // Nothing of it was theirs.
        if (rest.Length < Rate / 10)
        {
            (_now, _carry) = (null, before);
            if (shown && before is { } b) sink.Closed(this, b.Id, b.Language, b.Text, _stamp, false);
            else if (shown) sink.Withdrawn(this, caption);
            if (was) sink.Speaking(this, false);
            return;
        }
        _carry = null;
        _now = new Utterance { Stream = asr.Open(Settings.Language, usual, _known && usual == _usual), Language = language, CaptionId = caption, Prefix = before?.Text ?? "", Before = before, Shown = shown, Start = start };
        _now.Stream.Push(rest);
        _now.Audio.AddRange(rest);
        if (!was) sink.Speaking(this, true);
    }

    void OnFrame(IListeners asr)
    {
        _time += Frame;
        var peak = 0f;
        foreach (var x in _frame) peak = Math.Max(peak, Math.Abs(x));
        // People with a quiet microphone are easily taken for silence, so the detector hears everybody at a similar volume.
        _level = Math.Max(peak, _level * .978f);
        var gain = Math.Clamp(.2f / _level, 1, 8);
        for (var i = 0; i < Frame; i++) _louder[i] = _frame[i] * gain;
        // Digital silence needs no neural network.
        var p = peak < .0008f ? 0 : vad.Process(_louder);
        if (_now == null)
        {
            _frame.CopyTo(_preRoll[_preNext], 0);
            _preNext = (_preNext + 1) % PreRollFrames;
            _preCount = Math.Min(_preCount + 1, PreRollFrames);
            _speechFrames = p > .5f ? _speechFrames + 2 : p > .25f && _speechFrames > 0 ? _speechFrames + 1 : 0;
            if (_speechFrames >= 3) Begin(asr);
            return;
        }
        Append(_frame);
        var u = _now;
        if (p > .5f) u.Quiet = 0;
        else if (p < .35f) u.Quiet += Frame;
        // Listening to the sentence now, while waiting whether it goes on, makes the finished text appear without delay.
        if (p >= .35f && u.Paused) { u.Paused = false; u.Check?.Cancel(); u.Check = null; }
        else if (p < .35f && u.Quiet >= Breath && !u.Paused)
        {
            u.Paused = true;
            u.Stream.Pause();
            Decode(asr);
            u.Check = asr.Second.Start(CollectionsMarshal.AsSpan(u.Audio)[u.Closed..], u.Language, sink.Wake);
        }
        var length = u.Audio.Count;
        if (u.Quiet >= EndQuiet || length > BreathLimit && u.Quiet >= Breath || length > GapLimit && u.Quiet >= Frame * 3 || length > HardLimit) End(asr);
    }

    void Begin(IListeners asr)
    {
        _now = new Utterance { Stream = asr.Open(Settings.Language, _usual, _known), Language = Settings.Language, CaptionId = Interlocked.Increment(ref _nextCaption) };
        if (_carry is { } c && Stopwatch.GetTimestamp() - c.At < MergeWindow && !Settings.Speak)
        {
            _now.CaptionId = c.Id;
            _now.Prefix = c.Text;
            _now.Before = c;
        }
        _carry = null;
        _now.Start = _time - _preCount * Frame;
        for (var i = 0; i < _preCount; i++) Append(_preRoll[(_preNext - _preCount + i + PreRollFrames) % PreRollFrames]);
        _preCount = _speechFrames = 0;
        sink.Speaking(this, true);
    }

    void Append(float[] frame)
    {
        _now!.Stream.Push(frame);
        _now.Audio.AddRange(frame);
    }

    void Decode(IListeners asr)
    {
        var u = _now!;
        var decoded = false;
        while (u.Stream.Next() is { } r) { Take(u, r); decoded = true; }
        if (!decoded) return;
        Publish(u, false, asr.Second.Knows(u.Language));
        if (u.Parts.Count == 0) return;
        // Sentences that ended while the speaker went on are heard again right away.
        var end = Gap(u);
        var check = asr.Second.Start(CollectionsMarshal.AsSpan(u.Audio)[u.Closed..end], u.Language, sink.Wake);
        if (check == null) foreach (var p in u.Parts) sink.Closed(this, p.Id, u.Language, Join(p.Prefix, p.Text, u.Language), _stamp, false);
        Keep(u, end, check);
        u.Closed = end;
        // What is listened to since the pause still begins with these sentences, and would bring them a second time.
        if (u.Check == null) return;
        u.Check.Cancel();
        u.Check = asr.Second.Start(CollectionsMarshal.AsSpan(u.Audio)[end..], u.Language, sink.Wake);
    }

    static void Take(Utterance u, AsrResult r)
    {
        u.Unchanged = r.Text == u.Text;
        u.Text = r.Text;
        u.Fixed = r.Fixed;
        u.Sure = r.Sure;
        u.Times = r.Times ?? [];
        u.Language = r.Language ?? u.Language;
    }

    /// <summary>Remembers the captions just closed until the second listener has heard them, and for the case that some of the words are taken back.</summary>
    /// <param name="end">Where their words end.</param>
    void Keep(Utterance u, int end, Check? check)
    {
        if (u.Parts.Count == 0) return;
        List<Part> parts = [.. u.Parts];
        u.Parts.Clear();
        _past.RemoveAll(p => p.End < _time - Rate * 10);
        _past.Add(new(parts, u.Origin, u.Language, CollectionsMarshal.AsSpan(u.Audio)[u.Closed..end].ToArray(), u.Start + u.Closed, u.Start + end));
        if (check != null) _waiting.Add(new(check, parts, u.Language, _stamp, Stopwatch.GetTimestamp()));
    }

    /// <summary>The middle of the pause between the last word that is finished and the next one.</summary>
    static int Gap(Utterance u)
    {
        int from = u.Closed, to = u.Audio.Count;
        for (var i = 0; i < u.Times.Count; i++)
        {
            var (at, sample) = u.Times[i];
            if (at >= u.SegmentStart) { to = Math.Min(to, sample + Rate / 10); break; }
            // A full stop is often written down only together with the next word, so its moment says nothing.
            var end = i + 1 < u.Times.Count ? Math.Min(u.Times[i + 1].Char, u.Text.Length) : u.Text.Length;
            for (var k = at; k < end; k++) if (char.IsLetterOrDigit(u.Text[k])) { from = Math.Max(from, sample); break; }
        }
        // Streaming models name the moment a little late.
        from = Math.Max(u.Closed, from - Rate / 5);
        return Pause(CollectionsMarshal.AsSpan(u.Audio), from, to);
    }

    /// <summary>The middle of the longest quiet stretch. The silence inside a "k" or a "t" is shorter than that between two sentences.</summary>
    internal static int Pause(ReadOnlySpan<float> audio, int from, int to)
    {
        const int window = Rate / 20, step = window / 4;
        List<float> power = [];
        for (var i = from; i + window <= to; i += step)
        {
            var sum = 0f;
            foreach (var x in audio.Slice(i, window)) sum += x * x;
            power.Add(sum);
        }
        if (power.Count == 0) return Math.Clamp(to, 0, audio.Length);
        var quiet = Math.Max(power.Min() * 4, power.Max() * .001f);
        var (longest, last) = (0, 0);
        for (int i = 0, run = 0; i < power.Count; i++)
        {
            run = power[i] <= quiet ? run + 1 : 0;
            if (run > longest) (longest, last) = (run, i);
        }
        return from + (2 * last - longest + 1) * step / 2 + window / 2;
    }

    /// <summary>Joins a sentence interrupted by a breath; the recogniser starts every stream with a capital letter.</summary>
    static string Join(string prefix, string rest, string? language)
    {
        if (prefix.Length == 0 || rest.Length == 0) return prefix + rest;
        if (Languages.Unspaced(language)) return prefix + rest;
        var first = rest.Split(' ', 2)[0];
        // German nouns keep their capitals anyway, and nobody can tell which first word is one.
        var keep = language == "de" || first is "I" || first.StartsWith("I'", StringComparison.Ordinal) || first.Length > 1 && char.IsUpper(first[1]);
        return prefix + " " + (keep ? rest : char.ToLower(rest[0], language == "tr" ? TurkishModel.Turkish : CultureInfo.InvariantCulture) + rest[1..]);
    }

    void Publish(Utterance u, bool ended, bool checking)
    {
        var language = Settings.Language ?? u.Language ?? _usual;
        // Somebody else, or the same person in another language, is not continuing the previous sentence.
        if (u.Before is { } b && u.Language is { } now && b.Language != null && now != b.Language)
        {
            if (u.Shown) sink.Closed(this, b.Id, b.Language, b.Text, _stamp, false);
            (u.Before, u.Prefix, u.Shown, u.CaptionId) = (null, "", false, Interlocked.Increment(ref _nextCaption));
        }
        while (true)
        {
            var open = u.Text[Math.Min(u.SegmentStart, u.Text.Length)..];
            var cut = Segmenter.NextCut(open);
            if (cut == 0 || !ended && u.SegmentStart + cut > u.Fixed) break;
            Close(u, open[..cut].Trim(), language, checking);
            u.SegmentStart += cut;
            (u.Prefix, u.Before, u.Shown, u.CaptionId) = ("", null, false, Interlocked.Increment(ref _nextCaption));
        }
        var rest = u.Text[Math.Min(u.SegmentStart, u.Text.Length)..].Trim();
        if (rest.Length == 0) return;
        if (!ended)
        {
            var full = Join(u.Prefix, rest, language);
            u.Shown = true;
            sink.Open(this, u.CaptionId, language, full, u.Unchanged || Segmenter.EndsSentence(full) ? full : Segmenter.WithoutLastWord(full), _stamp);
            return;
        }
        var text = Close(u, rest, language, checking);
        if (!Segmenter.EndsSentence(text) && Segmenter.Words(text) <= MergeWords) _carry = new(u.CaptionId, text, language, Stopwatch.GetTimestamp());
    }

    string Close(Utterance u, string text, string? language, bool checking)
    {
        if (u.Parts.Count == 0) u.Origin = u.Before;
        u.Parts.Add(new(u.CaptionId, u.Prefix, text));
        var full = Join(u.Prefix, text, language);
        sink.Closed(this, u.CaptionId, language, full, _stamp, checking);
        return full;
    }

    void End(IListeners asr)
    {
        var u = _now!;
        _now = null;
        try
        {
            u.Stream.Finish(u.Paused);
            while (u.Stream.Next() is { } r) { Take(u, r); if (r.IsFinal) break; }
            // A short word in another language does not mean that somebody speaks it from now on.
            var much = u.Audio.Count > Rate * 2;
            if (u.Language != null && u.Text.Length > 0 && u.Sure > 0 && (much || !_known || _usual == null)) (_usual, _known) = (u.Language, much);
            var rest = u.Text[Math.Min(u.SegmentStart, u.Text.Length)..].Trim();
            if (rest.Length == 0)
            {
                u.Check?.Cancel();
                if (!u.Shown) return;
                if (u.Before is { } b) sink.Closed(this, b.Id, b.Language, b.Text, _stamp, false);
                else sink.Withdrawn(this, u.CaptionId);
                return;
            }
            if (u.Check != null && u.Check.Language != u.Language) { u.Check.Cancel(); u.Check = null; }
            u.Check ??= asr.Second.Start(CollectionsMarshal.AsSpan(u.Audio)[u.Closed..], u.Language, sink.Wake);
            if (u.Check is { Done: true })
            {
                u.Text = u.Text[..Math.Min(u.SegmentStart, u.Text.Length)] + asr.Second.Improve(u.Check, rest);
                u.Check = null;
            }
            Publish(u, true, u.Check != null);
            Keep(u, Math.Max(u.Closed, u.Audio.Count - u.Quiet), u.Check);
        }
        finally
        {
            u.Stream.Dispose();
            _preCount = _speechFrames = 0;
            sink.Speaking(this, false);
        }
    }

    /// <summary>Puts the better text of the second listener into the captions that are already there.</summary>
    void Improve(IListeners asr)
    {
        for (var i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            if (!w.Check.Done && Stopwatch.GetTimestamp() - w.Since < Patience) continue;
            _waiting.RemoveAt(i--);
            string[] texts = [.. w.Parts.Select(p => p.Text)];
            if (w.Check.Done)
            {
                var better = Words.Distribute(texts, asr.Second.Improve(w.Check, Whole(texts, w.Language)));
                if (better.All(t => t.Length > 0)) texts = better;
            }
            for (var k = 0; k < texts.Length; k++)
            {
                var id = w.Parts[k].Id;
                var full = Join(w.Parts[k].Prefix, texts[k], w.Language);
                if (_carry?.Id == id) _carry = _carry with { Text = full };
                for (var j = 0; j < _past.Count; j++) if (_past[j].Before is { } was && was.Id == id) _past[j] = _past[j] with { Before = was with { Text = full } };
                // The speaker already went on with this sentence, so its next version brings the better words along.
                if (_now?.Before is { } b && b.Id == id) { (_now.Before, _now.Prefix) = (b with { Text = full }, full); continue; }
                var later = _waiting.FirstOrDefault(x => x.Parts.Any(p => p.Id == id));
                if (later != null) { for (var j = 0; j < later.Parts.Count; j++) if (later.Parts[j].Id == id) later.Parts[j] = later.Parts[j] with { Prefix = full }; continue; }
                sink.Closed(this, id, w.Language, full, w.Stamp, false);
            }
        }
    }

    static string Whole(string[] texts, string? language) => string.Join(Languages.Unspaced(language) ? "" : " ", texts);

    public void Dispose()
    {
        _now?.Stream.Dispose();
        _now = null;
        vad.Dispose();
    }
}
