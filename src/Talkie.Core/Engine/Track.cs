using System.Diagnostics;

namespace Talkie.Engine;

/// <summary>What the recognition thread learned; the engine turns it into captions.</summary>
interface ITrackSink
{
    void Speaking(Track track, bool active);
    /// <summary>The open sentence grew. <paramref name="settled"/> is the part whose last word is known to be complete.</summary>
    void Open(Track track, long id, string? language, string text, string settled, long stamp);
    void Closed(Track track, long id, string? language, string text, long stamp);
    void Withdrawn(Track track, long id);
}

/// <summary>
/// One speaker. Runs entirely on the recognition thread, except <see cref="Enqueue"/>. Silence only costs a voice
/// detector step; the recogniser sees nothing but speech, with a fresh stream for every utterance.
/// </summary>
sealed class Track(int id, TrackSettings settings, VadModel vad, IReadOnlyList<string> expected, ITrackSink sink) : IDisposable
{
    const int Frame = VadModel.FrameSamples, Rate = 16000;
    const int PreRollFrames = 20, EndQuiet = Rate * 48 / 100, Breath = Rate * 19 / 100, SoftLimit = Rate * 25, HardLimit = Rate * 40, ReplayLimit = Rate * 12;
    static readonly long MergeWindow = Stopwatch.Frequency;
    const int MergeWords = 12;
    /// <summary>Below this the recogniser only made something up from noise or mumbling; nothing is better than nonsense.</summary>
    const float Nonsense = -.95f;
    static long _nextCaption;

    sealed class Utterance
    {
        public required ISpeechStream Stream;
        /// <summary>Language the stream was opened with; null = automatic.</summary>
        public string? Language;
        public List<float>? Audio = [];
        public string Text = "", Prefix = "";
        public int SegmentStart, Samples, Voiced, Quiet, Restarts, Probes, ProbeAt = Rate * 5 / 4;
        public long CaptionId;
        /// <summary>Leading characters that stay as they are.</summary>
        public int Fixed;
        public float Sure;
        public bool Unchanged, Shown, Paused;
        /// <summary>A model made for this one language does not understand what it hears.</summary>
        public bool Lost => Unsure(Language, Sure);
        public static bool Unsure(string? language, float sure) => sure < (language == "tr" ? -.72f : -.42f);
        public string? Tag;
        /// <summary>The recogniser itself found out what <see cref="Tag"/> says.</summary>
        public bool Decided;
        /// <summary>The unfinished sentence this utterance continues.</summary>
        public (long Id, string Text, string? Language, long At)? Before;
        /// <summary>Far fewer letters than anybody speaks: the sign of a wrong language prompt, which mumbles instead of failing.</summary>
        public bool Thin => LanguageGuess.Letters(Text) < (Voiced - Rate * 6 / 10) * 5 / Rate;
    }

    readonly Lock _gate = new();
    readonly Queue<(float[] Samples, long Stamp)> _inbox = new();
    readonly VadModel.State _vad = vad.CreateState();
    readonly float[] _frame = new float[Frame];
    readonly float[][] _preRoll = [.. Enumerable.Range(0, PreRollFrames).Select(_ => new float[Frame])];
    readonly float[] _silence = new float[Frame];
    long _lastArrival, _silenceFed;
    int _fill, _preCount, _preNext, _speechFrames, _queued;
    long _stamp;
    readonly float[] _louder = new float[Frame];
    float _level = .001f;
    Utterance? _now;
    string? _locked;
    (long Id, string Text, string? Language, long At)? _carry;

    public int Id => id;
    public TrackSettings Settings { get; set; } = settings;
    public bool Closing { get; set; }
    public bool IsSpeaking => _now != null;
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
    public void Relearn() => _locked = Settings.Likely is { } l && expected.Contains(l) ? l : null;

    /// <summary>Handles everything that arrived. Returns false when there was nothing to do.</summary>
    public bool Pump(Recognizer asr)
    {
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
        if (p > .5f) { _now.Quiet = 0; _now.Voiced += Frame; }
        else if (p < .35f) _now.Quiet += Frame;
        // Listening to the sentence now, while waiting whether it goes on, makes the finished text appear without delay.
        if (p >= .35f) _now.Paused = false;
        else if (_now.Quiet >= Breath && !_now.Paused) { _now.Paused = true; _now.Stream.Pause(); }
        if (_now.Quiet >= EndQuiet || _now.Samples > SoftLimit && _now.Quiet >= Frame * 3 || _now.Samples > HardLimit) End(asr);
    }

    void Begin(Recognizer asr)
    {
        var language = Settings.Language ?? (asr.Decides ? null : _locked);
        _now = new Utterance { Stream = asr.Open(language, _locked), Language = language, Decided = asr.Decides && Settings.Language == null, CaptionId = Interlocked.Increment(ref _nextCaption), Voiced = Frame * 2 };
        if (_carry is { } c && Stopwatch.GetTimestamp() - c.At < MergeWindow && !Settings.Speak)
        {
            _now.CaptionId = c.Id;
            _now.Prefix = c.Text + " ";
            _now.Before = c;
        }
        _carry = null;
        for (var i = 0; i < _preCount; i++) Append(_preRoll[(_preNext - _preCount + i + PreRollFrames) % PreRollFrames]);
        _preCount = _speechFrames = 0;
        sink.Speaking(this, true);
    }

    void Append(float[] frame)
    {
        var u = _now!;
        u.Stream.Push(frame);
        u.Samples += Frame;
        if (u.Audio != null)
        {
            u.Audio.AddRange(frame);
            if (u.Audio.Count > ReplayLimit) u.Audio = null;
        }
    }

    void Decode(Recognizer asr)
    {
        var u = _now!;
        var decoded = false;
        while (u.Stream.Next() is { } r) { Take(u, r); decoded = true; }
        if (!decoded) return;
        if (CheckLanguage(asr, u)) while (u.Stream.Next() is { } r) Take(u, r);
        Publish(u, false);
    }

    static void Take(Utterance u, AsrResult r)
    {
        u.Unchanged = r.Text == u.Text;
        u.Text = r.Text;
        u.Fixed = r.Fixed;
        u.Sure = r.Sure;
        u.Tag = r.Language ?? u.Tag;
    }

    /// <summary>
    /// The recogniser is most accurate when told the language, and goes silent when told the wrong one. Both cases are
    /// repaired by replaying the buffered speech, which runs many times faster than real time.
    /// </summary>
    bool CheckLanguage(Recognizer asr, Utterance u)
    {
        if (asr.Decides || Settings.Language != null || u.Audio == null || u.SegmentStart > 0 || u.Restarts >= 2) return false;
        var heard = LanguageGuess.Detect(u.Text, expected);
        // The speaker was recognised in the middle of the sentence, and with them the language they usually speak.
        if (u.Language == null && heard == null && _locked is { } usual && u.Restarts == 0) return Restart(asr, u, usual);
        // Either automatic mode is still guessing, or the speaker switched languages and the locked prompt hears nothing.
        if ((heard == null && u.Language == null || u.Thin || u.Lost || LanguageGuess.Doubtful(u.Text)) && u.Voiced >= u.ProbeAt && u.Probes < 2)
        {
            u.ProbeAt = u.Voiced * 5 / 2;
            return Probe(asr, u, false);
        }
        if (heard != null)
        {
            var before = u.Language;
            _locked = heard;
            if (before == heard) return false;
            // Automatic mode already transcribes English as well as the fixed prompt does.
            if (before == null && heard == "en") { u.Language = heard; return false; }
            return Restart(asr, u, heard);
        }
        return false;
    }

    bool Restart(Recognizer asr, Utterance u, string? language)
    {
        Replace(u, Replay(asr, u, language), language);
        u.Restarts++;
        return true;
    }

    static ISpeechStream Replay(Recognizer asr, Utterance u, string? language)
    {
        var stream = asr.Open(language);
        stream.Push(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(u.Audio));
        return stream;
    }

    static void Replace(Utterance u, ISpeechStream stream, string? language)
    {
        u.Stream.Dispose();
        (u.Stream, u.Language, u.Text, u.Tag) = (stream, language, "", null);
    }

    /// <summary>
    /// Lets the expected languages compete on the same audio. With the wrong prompt the recogniser stays almost silent,
    /// so the one that wrote most, preferably in words of its own language, is the one being spoken.
    /// </summary>
    bool Probe(Recognizer asr, Utterance u, bool finish)
    {
        u.Probes++;
        if (expected.Count > 5) return u.Language != null && Restart(asr, u, null);
        ISpeechStream? winner = null;
        string? language = null;
        var (best, text, sure) = (0, "", false);
        foreach (var candidate in expected)
        {
            var stream = Replay(asr, u, candidate);
            var last = "";
            var surety = 0f;
            string? tag = null;
            if (finish) stream.Finish();
            while (stream.Next() is { } r) { (last, surety, tag) = (r.Text, r.Sure, r.Language); if (r.IsFinal) break; }
            var heard = LanguageGuess.Detect(last, expected);
            var letters = LanguageGuess.Letters(last);
            // Russian and English share a model, which decides by itself in which of them it writes.
            var lost = Utterance.Unsure(candidate, surety) || Recognizer.Special(candidate) && tag != null && tag != candidate;
            var fits = heard == candidate && !lost && !LanguageGuess.Doubtful(last);
            var score = letters + (fits ? 15 : lost || heard != null && heard != candidate ? -15 : 0);
            if (letters > 0 && score > best)
            {
                winner?.Dispose();
                (winner, language, best, text, sure) = (stream, candidate, score, last, fits);
            }
            else stream.Dispose();
        }
        if (winner == null) return false;
        Replace(u, winner, language);
        u.Text = text;
        if (sure) _locked = language;
        return true;
    }

    string? LanguageOf(Utterance u, string text)
    {
        if (Settings.Language != null) return Settings.Language;
        if (u.Language != null) return u.Language;
        if (u.Decided) return LanguageGuess.Script(text, u.Tag) is { } script && expected.Contains(script) ? script : _locked;
        if (LanguageGuess.Detect(text, expected) is { } heard) return heard;
        if (Languages.Find(u.Tag) is { } tagged && expected.Contains(tagged.Code)) return tagged.Code;
        return _locked;
    }

    /// <summary>Joins a sentence interrupted by a breath; the recogniser starts every stream with a capital letter.</summary>
    static string Join(string prefix, string rest, string? language)
    {
        if (prefix.Length == 0 || rest.Length == 0) return prefix + rest;
        var first = rest.Split(' ', 2)[0];
        return prefix + (first is "I" || first.StartsWith("I'") || first.Length > 1 && char.IsUpper(first[1]) ? rest : char.ToLower(rest[0], language == "tr" ? TurkishModel.Turkish : System.Globalization.CultureInfo.InvariantCulture) + rest[1..]);
    }

    void Publish(Utterance u, bool ended)
    {
        // Somebody else, or the same person in another language, is not continuing the previous sentence.
        if (u.Before is { } b && (u.Decided ? u.Tag : LanguageGuess.Detect(u.Text, expected)) is { } now && b.Language != null && now != b.Language)
        {
            if (u.Shown) sink.Closed(this, b.Id, b.Language, b.Text, _stamp);
            (u.Before, u.Prefix, u.Shown, u.CaptionId) = (null, "", false, Interlocked.Increment(ref _nextCaption));
        }
        while (true)
        {
            var open = u.Text[Math.Min(u.SegmentStart, u.Text.Length)..];
            var cut = Segmenter.NextCut(open);
            if (cut == 0 || !ended && u.SegmentStart + cut > u.Fixed) break;
            var sentence = Join(u.Prefix, open[..cut].Trim(), u.Tag ?? u.Language);
            sink.Closed(this, u.CaptionId, LanguageOf(u, sentence) ?? LanguageGuess.Best(sentence, expected), sentence, _stamp);
            u.SegmentStart += cut;
            u.Prefix = "";
            u.Before = null;
            u.Audio = null;
            u.Shown = false;
            u.CaptionId = Interlocked.Increment(ref _nextCaption);
        }
        var rest = u.Text[Math.Min(u.SegmentStart, u.Text.Length)..].Trim();
        if (rest.Length == 0) return;
        var full = Join(u.Prefix, rest, u.Tag ?? u.Language);
        var language = LanguageOf(u, full);
        if (!ended)
        {
            u.Shown = true;
            sink.Open(this, u.CaptionId, language, full, u.Unchanged || Segmenter.EndsSentence(full) ? full : Segmenter.WithoutLastWord(full), _stamp);
            return;
        }
        sink.Closed(this, u.CaptionId, language ?? LanguageGuess.Best(full, expected), full, _stamp);
        if (!Segmenter.EndsSentence(full) && full.Count(c => c == ' ') < MergeWords) _carry = (u.CaptionId, full, language, Stopwatch.GetTimestamp());
    }

    void End(Recognizer asr)
    {
        var u = _now!;
        _now = null;
        try
        {
            Drain(u);
            if (u.Sure < Nonsense && u.SegmentStart == 0) u.Text = "";
            if (asr.Decides) { if (u.Tag != null && u.Text.Length > 0 && u.Sure > -.6f) _locked = u.Tag; }
            else if (Settings.Language == null && u.Audio != null && u.SegmentStart == 0)
            {
                var heard = LanguageGuess.Detect(u.Text, expected);
                var unsure = heard == null && u.Voiced > Rate * 4 / 10 && (u.Language == null || string.IsNullOrWhiteSpace(u.Text) || u.Voiced > Rate * 8 / 10 && u.Samples < Rate * 6 && LanguageGuess.Best(u.Text, expected) != u.Language) || (u.Thin || u.Lost || LanguageGuess.Doubtful(u.Text)) && u.Probes < 2 && u.Samples < Rate * 6;
                if (unsure || heard != null && heard != u.Language && !(u.Language == null && heard == "en"))
                {
                    if (unsure) Probe(asr, u, true);
                    else if (Restart(asr, u, heard)) Drain(u);
                    heard = LanguageGuess.Detect(u.Text, expected);
                }
                if (heard != null) _locked = heard;
            }
            if (string.IsNullOrWhiteSpace(u.Text) && u.Shown)
            {
                if (u.Before is { } b) sink.Closed(this, b.Id, b.Language, b.Text, _stamp);
                else sink.Withdrawn(this, u.CaptionId);
            }
            Publish(u, true);
        }
        finally
        {
            u.Stream.Dispose();
            _preCount = _speechFrames = 0;
            sink.Speaking(this, false);
        }
    }

    static void Drain(Utterance u)
    {
        u.Stream.Finish(u.Paused);
        while (u.Stream.Next() is { } r) { Take(u, r); if (r.IsFinal) break; }
    }

    public void Dispose()
    {
        _now?.Stream.Dispose();
        _now = null;
        _vad.Dispose();
    }
}
