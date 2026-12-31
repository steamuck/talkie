using System.Collections.Concurrent;
using System.Diagnostics;
using Talkie.Native;

namespace Talkie.Engine;

/// <summary>
/// Speech in, captions out. Separate workers keep the stages independent: recognition never waits for translation, and
/// live translation never waits for the slower rewrite of finished sentences.
/// </summary>
public sealed class EngineCore : ITrackSink, IDisposable
{
    sealed class Line
    {
        public required Track Track;
        public required TrackSettings Settings;
        public required long Id;
        public string? Language;
        public string Source = "", Settled = "", Translated = "", Translation = "", Working = "";
        /// <summary>The further languages: what was translated, from which language, and how it reads.</summary>
        public readonly Dictionary<string, (string From, string Language, string Text)> More = [];
        /// <summary>The further languages these words still have to be translated into.</summary>
        public IEnumerable<string> Others => Settings.More?.Where(t => t != Settings.Target && t != Language) ?? [];
        public (string Language, string Target) TranslatedFrom;
        public int Stable, Latency;
        public long Stamp, LiveAt;
        public CaptionStage Stage;
        /// <summary>The second listener may still improve the sentence, so nothing slow or loud is done with it yet.</summary>
        public bool Checking;
        /// <summary>The speaker has finished it, and it still waits for its translation.</summary>
        public bool Over, Due;
        /// <summary>It turned out that these words are somebody else's.</summary>
        public bool Gone;
        public CancellationTokenSource? Running;
    }

    readonly EngineSettings _settings;
    readonly Recognizer _ears;
    readonly VadModel _vad;
    readonly ITranslator _fast;
    readonly Lock _qualityUse = new();
    volatile QualityTranslator? _quality;
    volatile bool _crowded;
    readonly SpeechSynthesizer? _voice;
    readonly Glossary _glossary;
    readonly TextLanguage _letters;
    readonly ConcurrentDictionary<int, Track> _tracks = new();
    readonly SemaphoreSlim _audio = new(0);
    readonly CancellationTokenSource _stop = new();
    readonly List<Thread> _threads = [];

    readonly Lock _gate = new();
    readonly Dictionary<long, Line> _lines = [];
    readonly Queue<Line> _finals = new();
    readonly Dictionary<int, Line> _live = [];
    readonly SemaphoreSlim _translate = new(0), _polishSignal = new(0);
    readonly LinkedList<(Line Line, string Source, string Language, string Target, string Draft)> _polish = new();
    readonly BlockingCollection<(Line Line, string Text)> _speech = [];
    long _listening;
    double _asrBusy, _translateMs = 150, _polishMs;

    public event Action<Caption>? CaptionReady;
    public event Action<int, long>? CaptionWithdrawn;
    public event Action<int, bool>? SpeakingChanged;
    public event Action<EngineStats>? StatsReady;
    public event Action<int, long, float[], int>? SpeechReady;
    public event Action<Trouble, string>? Fault;
    /// <summary>One of the helpers has joined or left.</summary>
    public event Action? Joined;

    public EngineReport Report => new(_settings.Level, _ears.Load, _ears.Second.Turkish, _ears.Second.Card, _quality != null, _voice != null, _crowded);

    /// <param name="progress">Is told how many of how many parts are ready.</param>
    public EngineCore(EngineSettings settings, Action<int, int>? progress = null)
    {
        _settings = settings;
        // On the lowest level the game comes first.
        FullSpeed.Ask(settings.Level != PowerLevel.Light);
        var models = Path.Combine(settings.Root, "models");
        NativeRuntime.Initialize(Path.Combine(settings.Root, "native"), settings.Graphics != Extra.Off);
        var voicePath = Path.Combine(models, "tts");
        var voice = settings.Speech && Directory.Exists(voicePath);
        var (done, total) = (0, voice ? 3 : 2);
        progress?.Invoke(0, total);
        T Part<T>(Func<T> load) { var r = load(); progress?.Invoke(Interlocked.Increment(ref done), total); return r; }

        // What the first word needs loads at once, the rest comes later: see Complete.
        var ears = Task.Run(() => Part(() => new Recognizer(settings)));
        var fast = Task.Run(() => Part(() => { var f = new FastTranslator(Path.Combine(models, "fast"), Path.Combine(settings.Root, "assets", "words.bin"), settings.TranslatorThreads); f.Translate("Hello", "en", "tr"); return f; }));
        var speaker = voice ? Task.Run(() => Part(() => new SpeechSynthesizer(voicePath, Math.Max(2, settings.TranslatorThreads)))) : null;
        _vad = new VadModel(Path.Combine(settings.Root, "assets", "vad.onnx"));
        _letters = new(Path.Combine(settings.Root, "assets", "languages.bin"));
        _glossary = Glossary.Load(Path.Combine(settings.Root, "assets", "glossary.json"));
        _ears = ears.GetAwaiter().GetResult();
        if (_ears.Load > 1.5) throw new EngineException(Trouble.TooSlow);
        try { _fast = fast.GetAwaiter().GetResult(); }
        catch (Exception e) when (e is not EngineException) { throw new EngineException(Trouble.ModelBroken, e.Message); }
        _voice = speaker?.GetAwaiter().GetResult();
        _ears.Second.Trouble += t => Fault?.Invoke(Trouble.Worker, t);
        _ears.Second.Joined += () => Joined?.Invoke();

        for (var i = 0; i < _ears.Listeners; i++) { var first = i == 0; Start("Talkie ASR", () => Recognize(first), ThreadPriority.AboveNormal); }
        Start("Talkie MT", TranslateLoop, ThreadPriority.Normal);
        if (_voice != null) Start("Talkie TTS", SpeakLoop, ThreadPriority.Normal);
    }

    /// <summary>For tests: only what becomes of words that were understood already.</summary>
    internal EngineCore(EngineSettings settings, ITranslator fast)
    {
        (_settings, _fast, _ears, _vad, _letters) = (settings, fast, null!, null!, null!);
        _glossary = Glossary.Load(Path.Combine(settings.Root, "assets", "glossary.json"));
        Start("Talkie MT", TranslateLoop, ThreadPriority.Normal);
    }

    /// <summary>To be called once somebody listens to the events: fetches everything that the first word can do without.</summary>
    public void Complete()
    {
        AddWords();
        _ears.CallTurkish(_settings);
        if (_settings.QualityGpu >= 0) Start("Talkie Polish", PolishLoop, ThreadPriority.BelowNormal);
        if (_settings.Card || _settings.QualityGpu >= 0) Start("Talkie Card", MindCard, ThreadPriority.BelowNormal);
    }

    /// <summary>Brings the helpers onto the graphics card one after the other, and takes them away again while a game needs the room.</summary>
    void MindCard()
    {
        var models = Path.Combine(_settings.Root, "models");
        string ear = Path.Combine(models, Recognizer.Card), quality = Path.Combine(models, "quality.gguf");
        var polite = _settings.Level != PowerLevel.Max && _settings.Graphics != Extra.On;
        var waiting = new LinkedList<(long Size, bool Polite, Func<bool> Come, Action Go)>();
        if (_settings.Card && File.Exists(ear)) waiting.AddLast((Hardware.CardEarMemory, polite, _ears.CallCard, _ears.Second.DismissCard));
        if (_settings.QualityGpu >= 0 && File.Exists(quality)) waiting.AddLast((Hardware.PolishMemory, polite && _settings.Polish != Extra.On, () => CallQuality(quality), DismissQuality));
        // Who was asked for by name stays, whatever else is going on.
        foreach (var h in waiting.Where(h => !h.Polite).ToArray()) { waiting.Remove(h); if (h.Come()) Joined?.Invoke(); }

        using var usage = new CardUsage();
        var room = new CardRoom(_settings.CardMemory);
        var here = new Stack<(long Size, bool Polite, Func<bool> Come, Action Go)>();
        while (waiting.Count + here.Count > 0)
        {
            var advice = room.Look(Math.Max(0, usage.Read()), here.Count > 0, waiting.First?.Value.Size ?? 0);
            var crowded = _crowded;
            if (advice == CardRoom.Advice.Come)
            {
                var h = waiting.First!.Value;
                waiting.RemoveFirst();
                if (h.Come()) here.Push(h);
            }
            else if (advice == CardRoom.Advice.Leave)
            {
                var h = here.Pop();
                h.Go();
                waiting.AddFirst(h);
            }
            _crowded = waiting.Count > 0 && advice != CardRoom.Advice.Come;
            if (advice != CardRoom.Advice.Stay || crowded != _crowded) Joined?.Invoke();
            if (_stop.Token.WaitHandle.WaitOne(advice == CardRoom.Advice.Come ? 0 : 2000)) return;
        }
    }

    bool CallQuality(string path)
    {
        QualityTranslator? q = null;
        try { q = new QualityTranslator(path, _settings.QualityGpu, 4); q.Translate("Hello", "en", "tr", [], "Merhaba"); }
        catch (InvalidOperationException) { q?.Dispose(); return false; }
        _quality = q;
        return true;
    }

    void DismissQuality()
    {
        lock (_qualityUse)
        {
            var q = _quality;
            _quality = null;
            q?.Dispose();
        }
    }

    /// <summary>Adds the user's own words, which count more than the list that comes along. A mistake in them stops nothing.</summary>
    void AddWords()
    {
        var own = Path.Combine(_settings.Root, "data", "sozluk.json");
        if (!File.Exists(own)) return;
        try { _glossary.Add(File.ReadAllText(own), true); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or IOException) { Fault?.Invoke(Trouble.Glossary, e.Message); }
    }

    void Start(string name, Action body, ThreadPriority priority)
    {
        var t = new Thread(() =>
        {
            // One sentence that something goes wrong with must not silence all that follow.
            while (!_stop.IsCancellationRequested)
                try { body(); return; }
                catch (OperationCanceledException) { return; }
                catch (Exception e)
                {
                    Fault?.Invoke(Trouble.Worker, $"{name}: {e.Message}");
                    _stop.Token.WaitHandle.WaitOne(300);
                }
        }) { IsBackground = true, Name = name, Priority = priority };
        _threads.Add(t);
        t.Start();
    }

    // ---- input -------------------------------------------------------------------------------------------------

    /// <param name="anew">Somebody else speaks there from now on.</param>
    public void OpenTrack(int id, TrackSettings settings, bool anew = false)
    {
        if (_tracks.TryGetValue(id, out var t) && !t.Closing)
        {
            var changed = (t.Settings.Language, t.Settings.Likely) != (settings.Language, settings.Likely);
            t.Settings = settings;
            if (anew) { t.Renew(); _audio.Release(); }
            else if (changed) t.Relearn();
        }
        else _tracks[id] = new Track(id, settings, _vad.CreateState(), _settings.Expected, this);
    }

    public void CloseTrack(int id)
    {
        if (_tracks.TryGetValue(id, out var t)) { t.Closing = true; _audio.Release(); }
    }

    /// <summary>More words of this speaker follow later than usual. Until they are here, nothing that is missing counts as a pause.</summary>
    public void HoldTrack(int id, bool on) { if (_tracks.TryGetValue(id, out var t)) t.Held = on; }

    /// <summary>Forgets the last samples of this speaker: they were somebody else's, or come once more without the voices of others.</summary>
    public void TakeBack(int id, int samples)
    {
        if (samples <= 0 || !_tracks.TryGetValue(id, out var t) || t.Closing) return;
        t.TakeBack(samples);
        _audio.Release();
    }

    /// <summary>16 kHz mono samples of one speaker.</summary>
    public void Push(int track, float[] samples)
    {
        if (samples.Length == 0 || !_tracks.TryGetValue(track, out var t) || t.Closing) return;
        t.Enqueue(samples);
        _audio.Release();
    }

    // ---- recognition thread --------------------------------------------------------------------------------------

    void Recognize(bool reports)
    {
        var windowStart = Stopwatch.GetTimestamp();
        while (!_stop.IsCancellationRequested)
        {
            _audio.Wait(_tracks.Values.Any(t => t.IsSpeaking) ? 100 : 500, _stop.Token);
            while (_audio.CurrentCount > 0 && _audio.Wait(0)) { }
            // Whoever holds a speaker looks once more after letting go, so audio that came in between is never left lying.
            foreach (var t in _tracks.Values) while (t.Claim() && Listen(t) && t.QueuedSamples > 0) { }
            if (!reports) continue;
            var window = Stopwatch.GetTimestamp() - windowStart;
            if (window < Stopwatch.Frequency) continue;
            _asrBusy = (double)Interlocked.Exchange(ref _listening, 0) / window / _ears.Listeners;
            windowStart = Stopwatch.GetTimestamp();
            StatsReady?.Invoke(new(_tracks.Count, _tracks.Values.Count(t => t.IsSpeaking), _asrBusy, _tracks.Values.Select(t => t.QueuedSamples).DefaultIfEmpty().Max() / 16.0, _translateMs, _polishMs));
        }
    }

    /// <summary>Returns whether the speaker was given back.</summary>
    bool Listen(Track t)
    {
        var t0 = Stopwatch.GetTimestamp();
        try
        {
            t.Pump(_ears);
            // The same number may already belong to somebody new.
            if (t.Closing && t.QueuedSamples == 0 && !t.Pending) { _tracks.TryRemove(new(t.Id, t)); t.Dispose(); return false; }
            t.Release();
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Fault?.Invoke(Trouble.Worker, e.Message);
            _tracks[t.Id] = new Track(t.Id, t.Settings, _vad.CreateState(), _settings.Expected, this);
            t.Dispose();
            return false;
        }
        finally { Interlocked.Add(ref _listening, Stopwatch.GetTimestamp() - t0); }
    }

    void ITrackSink.Speaking(Track track, bool active) => SpeakingChanged?.Invoke(track.Id, active);

    void ITrackSink.Withdrawn(Track track, long id)
    {
        lock (_gate)
        {
            if (_lines.Remove(id, out var line)) { (line.Stage, line.Gone, line.Due) = (CaptionStage.Polished, true, false); line.Running?.Cancel(); }
            if (_live.TryGetValue(track.Id, out var l) && l.Id == id) _live.Remove(track.Id);
        }
        CaptionWithdrawn?.Invoke(track.Id, id);
    }

    void ITrackSink.Open(Track track, long id, string? language, string text, string settled, long stamp) => Update(track, id, language, text, settled, stamp, CaptionStage.Live, false);
    void ITrackSink.Closed(Track track, long id, string? language, string text, long stamp, bool checking) => Update(track, id, language, text, text, stamp, CaptionStage.Final, checking);
    void ITrackSink.Wake() => _audio.Release();

    void Update(Track track, long id, string? language, string text, string settled, long stamp, CaptionStage stage, bool checking)
    {
        lock (_gate)
        {
            if (!_lines.TryGetValue(id, out var line))
            {
                _lines[id] = line = new Line { Track = track, Id = id, Settings = track.Settings };
                foreach (var old in _lines.Keys.Where(k => k < id - 200).ToList()) _lines.Remove(old);
            }
            var final = stage == CaptionStage.Final;
            line.Settings = track.Settings;
            line.Checking = checking;
            // The second listener agrees with the first: what is on the screen stays.
            if (final && line.Stage == CaptionStage.Final && line.Source == text && line.Translated == text && line.TranslatedFrom == (language, line.Settings.Target))
            {
                if (!checking) Finish(line);
                return;
            }
            if (line.Language != language)
            {
                // What was translated, or still is, was taken for another language.
                line.Running?.Cancel();
                (line.Translated, line.TranslatedFrom) = ("", default);
                if (line.Language == line.Settings.Target) line.Translation = "";
            }
            line.Language = language;
            line.Source = text;
            line.Settled = settled;
            line.Stamp = stamp;
            // A line that was finished may reopen when the speaker carries on after a breath.
            line.Stage = CaptionStage.Live;
            (line.Over, line.Due) = (final, false);
            if (language == line.Settings.Target || language == null && final)
            {
                line.Translation = text;
                line.More.Clear();
                line.Stable = final ? text.Length : settled.Length;
                if (final) line.Stage = CaptionStage.Polished;
                line.Latency = (int)Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                _live.Remove(track.Id);
                Emit(line);
                return;
            }
            Emit(line);
            if (final)
            {
                if (_live.TryGetValue(track.Id, out var l) && l == line) _live.Remove(track.Id);
                // Often the finished sentence is already being translated since the speaker paused.
                if (line.Working != text) line.Running?.Cancel();
                line.Due = true;
                _finals.Enqueue(line);
            }
            else if (language != null && settled.Length > 3 && settled != line.Translated) _live[track.Id] = line;
            else return;
        }
        _translate.Release();
    }

    void Emit(Line l) { if (!l.Gone) CaptionReady?.Invoke(new(l.Track.Id, l.Id, l.Language, l.Source, l.Translation, l.Stable, l.Stage, l.Latency, string.Join('\n', l.Others.Select(t => l.More.GetValueOrDefault(t).Text).Where(t => !string.IsNullOrEmpty(t))))); }

    // ---- live translation thread -----------------------------------------------------------------------------------

    void TranslateLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            _translate.Wait(_stop.Token);
            while (Next(out var line, out var text, out var language, out var final, out var wait))
            {
                if (wait > 0)
                {
                    // Something finished may arrive meanwhile and must not wait for the pause.
                    _translate.Wait(wait, _stop.Token);
                    continue;
                }
                var cancel = line!.Running!;
                try
                {
                    var t0 = Stopwatch.GetTimestamp();
                    var target = line.Settings.Target;
                    var known = final && line.Translated == text && line.TranslatedFrom == (language, target) && line.Translation.Length > 0;
                    var result = known ? line.Translation : _fast.Translate(_glossary.ToPlain(text, language), language, target, cancel.Token, _settings.Familiar);
                    var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (!known) _translateMs += (ms - _translateMs) * .1;
                    Publish(line, text, language, target, result, final);
                    TranslateMore(line, text, language, final, cancel.Token);
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { }
                catch (NotSupportedException) { }
                finally { lock (_gate) { if (line.Running == cancel) (line.Running, line.Working) = (null, ""); } cancel.Dispose(); }
            }
        }
    }

    bool Next(out Line? line, out string text, out string language, out bool final, out int wait)
    {
        lock (_gate)
        {
            wait = 0;
            // Whoever carried on, or turned out to speak the user's language, is still in the queue.
            while ((final = _finals.TryDequeue(out line)) && !line!.Due) { }
            if (final) line!.Due = false;
            else
            {
                line = _live.Values.MinBy(l => l.LiveAt);
                if (line != null)
                {
                    // Bounds the load: live updates use at most about two thirds of one worker, however slow the machine is.
                    var due = line.LiveAt + (long)(Math.Max(160, _translateMs * 1.5 * (1 + line.Others.Count())) * Stopwatch.Frequency / 1000);
                    wait = (int)Math.Max(0, (due - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency);
                    if (wait == 0) { _live.Remove(line.Track.Id); line.LiveAt = Stopwatch.GetTimestamp(); }
                }
            }
            text = line == null ? "" : final ? line.Source : line.Settled;
            language = line?.Language ?? "";
            if (line != null && wait == 0) line.Working = text;
            if (line != null && wait == 0) line.Running = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            return line != null;
        }
    }

    void Publish(Line line, string text, string language, string target, string result, bool final)
    {
        lock (_gate)
        {
            if (line.Language != language) return;
            (line.Translated, line.TranslatedFrom) = (text, default);
            if (final && (line.Source != text || !line.Over)) return;
            if (!final) result = Segmenter.OpenEnd(text, result);
            // Half a word may have no translation yet. What stands there is better than nothing.
            if (!final && result.Length == 0) return;
            line.TranslatedFrom = (language, target);
            line.Stable = final ? result.Length : Segmenter.StablePrefix(line.Translation, result);
            line.Translation = result;
            line.Latency = (int)Stopwatch.GetElapsedTime(line.Stamp).TotalMilliseconds;
            if (final) line.Stage = CaptionStage.Final;
            Emit(line);
            if (final && !line.Checking) Finish(line);
        }
    }

    /// <summary>A sentence nobody will change any more is rewritten where that is possible, and read out.</summary>
    void Finish(Line line)
    {
        if (_quality == null) { Speak(line, line.Translation); return; }
        PolishLater(line, line.Source, line.Language!, line.Settings.Target, line.Translation);
        foreach (var target in line.Others)
            if (line.More.TryGetValue(target, out var m) && (m.From, m.Language) == (line.Source, line.Language!) && m.Text.Length > 0) PolishLater(line, line.Source, line.Language!, target, m.Text);
    }

    void PolishLater(Line line, string text, string language, string target, string draft)
    {
        _polish.AddLast((line, text, language, target, draft));
        // Falling behind helps nobody: the oldest waiting lines keep their good first translation.
        while (_polish.Count > Math.Max(4, 1 + line.Others.Count()))
        {
            var skipped = _polish.First!.Value;
            _polish.RemoveFirst();
            if (skipped.Target == skipped.Line.Settings.Target) Speak(skipped.Line, skipped.Draft);
        }
        _polishSignal.Release();
    }

    /// <summary>For listeners of another language than the first. Never delays a finished sentence of somebody else.</summary>
    void TranslateMore(Line line, string text, string language, bool final, CancellationToken cancel)
    {
        string[] targets;
        // In the meantime it may have turned out to be another language. Then the others are not the same either.
        lock (_gate) if (line.Language == language) targets = [.. line.Others]; else return;
        foreach (var target in targets)
        {
            string? result = null;
            lock (_gate)
            {
                if (!final && _finals.Count > 0) return;
                if (line.More.TryGetValue(target, out var m) && (m.From, m.Language) == (text, language) && m.Text.Length > 0) result = m.Text;
            }
            var known = result != null;
            result ??= _fast.Translate(_glossary.ToPlain(text, language), language, target, cancel, _settings.Familiar);
            lock (_gate)
            {
                if (line.Language != language || final && (line.Source != text || !line.Over)) return;
                line.More[target] = (text, language, final ? result : Segmenter.OpenEnd(text, result));
                Emit(line);
                // What was there already is waiting for its polish since the first language was finished.
                if (final && !known && _quality != null && !line.Checking) PolishLater(line, text, language, target, result);
            }
        }
    }

    // ---- rewriting thread ------------------------------------------------------------------------------------------

    void PolishLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            _polishSignal.Wait(_stop.Token);
            (Line Line, string Source, string Language, string Target, string Draft) job;
            lock (_gate)
            {
                if (_polish.Count == 0) continue;
                job = _polish.First!.Value;
                _polish.RemoveFirst();
            }
            var (target, first) = (job.Target, job.Target == job.Line.Settings.Target);
            var t0 = Stopwatch.GetTimestamp();
            var result = job.Draft;
            var (plain, terms) = _glossary.Explain(job.Source, job.Language, target);
            lock (_qualityUse) if (_quality is { } q) result = q.Translate(plain, job.Language, target, terms, job.Draft, _stop.Token, _settings.Familiar);
            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _polishMs = _polishMs == 0 ? ms : _polishMs + (ms - _polishMs) * .1;
            if (!Trustworthy(job.Source, job.Language, job.Draft, result, target, _letters)) result = job.Draft;
            lock (_gate)
            {
                if (!first)
                {
                    if (job.Line.Source != job.Source || job.Line.Stage == CaptionStage.Live || !job.Line.Others.Contains(target)) continue;
                    job.Line.More[target] = (job.Source, job.Language, result);
                    Emit(job.Line);
                    continue;
                }
                if (job.Line.Source == job.Source && job.Line.Language == job.Language && job.Line.Stage == CaptionStage.Final)
                {
                    job.Line.Translation = result;
                    job.Line.Stable = result.Length;
                    job.Line.Stage = CaptionStage.Polished;
                    Emit(job.Line);
                }
                Speak(job.Line, result);
            }
        }
    }

    /// <summary>The small language model sometimes answers in another language or starts chatting; the plain translation then stays.</summary>
    internal static bool Trustworthy(string source, string language, string draft, string result, string target, TextLanguage letters)
    {
        if (string.IsNullOrWhiteSpace(result) || Size(result) > Math.Max(60, Math.Max(Size(draft), Size(source)) * 5 / 2)) return false;
        if (source.Length > 12 && string.Equals(source, result, StringComparison.OrdinalIgnoreCase)) return false;
        // Letters of another script are left-overs, except in names that the plain translation kept too.
        if (Foreign(result, target) > Foreign(draft, target)) return false;
        string[] among = [.. new[] { target, language, "en" }.Distinct()];
        return letters.Judge(result, among) is not { } l || l[0] > -6 || letters.Judge(draft, among) is { } d && l[0] >= d[0];
    }

    /// <summary>A Chinese sign says more than a letter.</summary>
    static int Size(string text) => text.Length + text.Count(Segmenter.Dense);

    static int Foreign(string text, string target) => text.Count(c => char.IsLetter(c) && Script(c) != target switch { "ru" or "uk" => 1, "zh" or "ja" => 2, "ko" => 3, _ => 0 });
    static int Script(char c) => c is >= '\u0400' and <= '\u04FF' ? 1 : Segmenter.Dense(c) ? 2 : c is >= '\uAC00' and <= '\uD7A3' ? 3 : 0;

    // ---- speech ------------------------------------------------------------------------------------------------------

    void Speak(Line line, string text)
    {
        if (_voice != null && line.Settings.Speak && !line.Gone && text.Length > 0 && _speech.Count < 6) _speech.Add((line, text));
    }

    void SpeakLoop()
    {
        foreach (var (line, text) in _speech.GetConsumingEnumerable(_stop.Token))
            if (!line.Gone) foreach (var pcm in _voice!.Speak(text, line.Settings.Target, line.Settings.Voice))
                SpeechReady?.Invoke(line.Track.Id, line.Id, pcm, _voice.SampleRate);
    }

    /// <summary>Speaks arbitrary text, used for the voice preview.</summary>
    public void Say(int track, string text, string language, int voice)
    {
        if (_voice == null) return;
        var t = new Track(track, new TrackSettings("", language, language, true, voice), _vad.CreateState(), _settings.Expected, this);
        _speech.Add((new Line { Track = t, Settings = t.Settings, Id = 0 }, text));
    }

    public void Dispose()
    {
        _stop.Cancel();
        var until = Environment.TickCount64 + 5000;
        foreach (var t in _threads) t.Join((int)Math.Max(0, until - Environment.TickCount64));
        // Taking a model away from a thread that still uses it would crash; the end of the process frees it anyway.
        if (_threads.Any(t => t.IsAlive)) return;
        foreach (var t in _tracks.Values) t.Dispose();
        _fast.Dispose();
        _quality?.Dispose();
        _voice?.Dispose();
        _ears?.Dispose();
        _vad?.Dispose();
    }
}
