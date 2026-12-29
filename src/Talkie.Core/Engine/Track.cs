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
sealed class Track(int id, TrackSettings settings, VadModel vad, IReadOnlyList<string> expected, ITrackSink sink) : IDisposable
{
    const int Frame = VadModel.FrameSamples, Rate = 16000;
    const int PreRollFrames = 20, EndQuiet = Rate * 48 / 100, Breath = Rate * 19 / 100;
    /// <summary>Endless speech is cut at a breath first, later at any gap, and at last anywhere.</summary>
    const int BreathLimit = Rate * 10, GapLimit = Rate * 18, HardLimit = Rate * 30;
    static readonly long MergeWindow = Stopwatch.Frequency, Patience = Stopwatch.Frequency * 4;
    const int MergeWords = 12;
    static long _nextCaption;

    /// <param name="Prefix">What the caption said before this utterance continued it.</param>
    sealed record Part(long Id, string Prefix, string Text);

    sealed class Utterance
    {
        public required ISpeechStream Stream;
        public readonly List<float> Audio = [];
        public string Text = "", Prefix = "";
        public int SegmentStart, Quiet;
        public long CaptionId;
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
        public readonly List<Part> Parts = [];
    }

    sealed record Unfinished(long Id, string Text, string? Language, long At);
    sealed record Waiting(Check Check, List<Part> Parts, string? Language, long Stamp, long Since);

    readonly Lock _gate = new();
    readonly Queue<(float[] Samples, long Stamp)> _inbox = new();
    readonly VadModel.State _vad = vad.CreateState();
    readonly float[] _frame = new float[Frame];
    readonly float[][] _preRoll = [.. Enumerable.Range(0, PreRollFrames).Select(_ => new float[Frame])];
    readonly float[] _silence = new float[Frame];
    readonly List<Waiting> _waiting = [];
    long _lastArrival, _silenceFed;
    int _fill, _preCount, _preNext, _speechFrames, _queued;
    long _stamp;
    readonly float[] _louder = new float[Frame];
    float _level = .001f;
    Utterance? _now;
    string? _usual = settings.Likely is { } l && expected.Contains(l) ? l : null;
    Unfinished? _carry;

    public int Id => id;
    public TrackSettings Settings { get; set; } = settings;
    public bool Closing { get; set; }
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
        lock (_gate) _inbox.Enqueue((samples, Stopwatch.GetTimestamp()));
        Interlocked.Add(ref _queued, samples.Length);
    }

    /// <summary>Forgets the detected language, for example after the user changed the settings or somebody else speaks.</summary>
    public void Relearn() => _usual = Settings.Likely is { } l && expected.Contains(l) ? l : null;

    /// <summary>Handles everything that arrived. Returns false when there was nothing to do.</summary>
    public bool Pump(Recognizer asr)
    {
        if (_waiting.Count > 0) Improve(asr);
        var worked = false;
        while (true)
        {
            (float[] Samples, long Stamp) item;
            lock (_gate) if (!_inbox.TryDequeue(out item)) break;
            worked = true;
            _stamp = _lastArrival = item.Stamp;
            _silenceFed = 0;
            Feed(asr, item.Samples);
            Interlocked.Add(ref _queued, -item.Samples.Length);
        }
        // Applications and voice channels send nothing at all while quiet, so the pause has to be filled in here.
        if (!worked && _now != null)
        {
            var missing = (Stopwatch.GetTimestamp() - _lastArrival) * Rate / Stopwatch.Frequency;
            while (_now != null && missing > Rate / 5 && _silenceFed + Frame <= missing) { _silenceFed += Frame; worked = true; Feed(asr, _silence); }
        }
        if (worked && _now != null) Decode(asr);
        if (Closing && _now != null) End(asr);
        return worked;
    }

    void Feed(Recognizer asr, ReadOnlySpan<float> span)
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

    void OnFrame(Recognizer asr)
    {
        var peak = 0f;
        foreach (var x in _frame) peak = Math.Max(peak, Math.Abs(x));
        // People with a quiet microphone are easily taken for silence, so the detector hears everybody at a similar volume.
        _level = Math.Max(peak, _level * .978f);
        var gain = Math.Clamp(.2f / _level, 1, 8);
        for (var i = 0; i < Frame; i++) _louder[i] = _frame[i] * gain;
        // Digital silence needs no neural network.
        var p = peak < .0008f ? 0 : _vad.Process(_louder);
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

    void Begin(Recognizer asr)
    {
        _now = new Utterance { Stream = asr.Open(Settings.Language, _usual), Language = Settings.Language, CaptionId = Interlocked.Increment(ref _nextCaption) };
        if (_carry is { } c && Stopwatch.GetTimestamp() - c.At < MergeWindow && !Settings.Speak)
        {
            _now.CaptionId = c.Id;
            _now.Prefix = c.Text;
            _now.Before = c;
        }
        _carry = null;
        for (var i = 0; i < _preCount; i++) Append(_preRoll[(_preNext - _preCount + i + PreRollFrames) % PreRollFrames]);
        _preCount = _speechFrames = 0;
        sink.Speaking(this, true);
    }

    void Append(float[] frame)
    {
        _now!.Stream.Push(frame);
        _now.Audio.AddRange(frame);
    }

    void Decode(Recognizer asr)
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
        u.Closed = end;
        Wait(u, check);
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

    /// <summary>Remembers the captions just closed until the second listener has heard them.</summary>
    void Wait(Utterance u, Check? check)
    {
        if (check != null) _waiting.Add(new(check, [.. u.Parts], u.Language, _stamp, Stopwatch.GetTimestamp()));
        else foreach (var p in u.Parts) sink.Closed(this, p.Id, u.Language, Join(p.Prefix, p.Text, u.Language), _stamp, false);
        u.Parts.Clear();
    }

    /// <summary>The quietest moment between the last word that is finished and the next one.</summary>
    static int Gap(Utterance u)
    {
        int from = u.Closed, to = u.Audio.Count;
        foreach (var (at, sample) in u.Times)
        {
            if (at < u.SegmentStart) from = Math.Max(from, sample);
            else { to = Math.Min(to, sample + Rate / 10); break; }
        }
        // Streaming models name the moment a little late.
        from = Math.Max(u.Closed, from - Rate / 5);
        var audio = CollectionsMarshal.AsSpan(u.Audio);
        const int window = Rate / 20;
        var (best, least) = (Math.Clamp(to, u.Closed, u.Audio.Count), float.MaxValue);
        for (var i = from; i + window <= to; i += window / 4)
        {
            var sum = 0f;
            foreach (var x in audio.Slice(i, window)) sum += x * x;
            if (sum < least) (least, best) = (sum, i + window / 2);
        }
        return best;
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
        u.Parts.Add(new(u.CaptionId, u.Prefix, text));
        var full = Join(u.Prefix, text, language);
        sink.Closed(this, u.CaptionId, language, full, _stamp, checking);
        return full;
    }

    void End(Recognizer asr)
    {
        var u = _now!;
        _now = null;
        try
        {
            u.Stream.Finish(u.Paused);
            while (u.Stream.Next() is { } r) { Take(u, r); if (r.IsFinal) break; }
            if (u.Language != null && u.Text.Length > 0 && u.Sure > 0) _usual = u.Language;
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
            if (u.Check != null) Wait(u, u.Check);
        }
        finally
        {
            u.Stream.Dispose();
            _preCount = _speechFrames = 0;
            sink.Speaking(this, false);
        }
    }

    /// <summary>Puts the better text of the second listener into the captions that are already there.</summary>
    void Improve(Recognizer asr)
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
        _vad.Dispose();
    }
}
