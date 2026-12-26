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
        public string Source = "", Settled = "", Translated = "", Translation = "", Working = "", Second = "";
        /// <summary>What <see cref="Second"/> translates, and into which language.</summary>
        public (string Text, string Language, string Target) SecondFrom;
        public (string Language, string Target) TranslatedFrom;
        public int Stable, Latency;
        public long Stamp, LiveAt;
        public CaptionStage Stage;
        public CancellationTokenSource? Running;
    }

    readonly EngineSettings _settings;
    readonly Recognizer _ears;
    readonly VadModel _vad;
    readonly FastTranslator _fast;
    readonly QualityTranslator? _quality;
    readonly SpeechSynthesizer? _voice;
    readonly Glossary _glossary;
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
    public event Action<string>? Fault;

    /// <summary>Human-readable summary of what was chosen after measuring this machine.</summary>
    public string Profile { get; }
    public int ChunkMs => 320;

    public EngineCore(EngineSettings settings, Action<string>? progress = null)
    {
        _settings = settings;
        var models = Path.Combine(settings.Root, "models");
        NativeRuntime.Initialize(Path.Combine(settings.Root, "native"), settings.AsrGpu >= 0 || settings.QualityGpu >= 0);
        progress?.Invoke("Konuşma tanıma yükleniyor");
        _vad = new VadModel(Path.Combine(settings.Root, "assets", "vad.onnx"));
        _ears = new Recognizer(settings);
        if (_ears.Load > .9) throw new InvalidOperationException("Bu bilgisayar canlı konuşma tanıma için çok yavaş.");
        progress?.Invoke("Çeviri motoru yükleniyor");
        _fast = new FastTranslator(Path.Combine(models, "fast"), settings.TranslatorThreads);
        _fast.Translate("Merhaba", "tr", "en");
        _glossary = Glossary.Load(Path.Combine(settings.Root, "assets", "glossary.json"));
        if (File.Exists(Path.Combine(settings.Root, "data", "sozluk.json")))
            try { _glossary.Add(File.ReadAllText(Path.Combine(settings.Root, "data", "sozluk.json"))); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or IOException) { progress?.Invoke("sozluk.json okunamadı: " + e.Message); }
        var qualityPath = Path.Combine(models, "quality.gguf");
        if (settings.QualityGpu >= 0 && File.Exists(qualityPath))
        {
            progress?.Invoke("Cilalama modeli yükleniyor");
            try
            {
                _quality = new QualityTranslator(qualityPath, settings.QualityGpu, 4);
                _quality.Translate("Merhaba", "tr", "en", [], "Hello");
            }
            catch (InvalidOperationException) { _quality?.Dispose(); _quality = null; }
        }
        var voicePath = Path.Combine(models, "tts");
        if (settings.Speech && Directory.Exists(voicePath))
        {
            progress?.Invoke("Seslendirme yükleniyor");
            _voice = new SpeechSynthesizer(voicePath, Math.Max(2, settings.TranslatorThreads));
        }
        Profile = $"{(_quality != null ? "GPU + CPU" : "CPU")} · yük %{_ears.Load * 100:0}{(_quality != null ? " · cilalama açık" : "")}";

        for (var i = 0; i < _ears.Listeners; i++) { var first = i == 0; Start("Talkie ASR", () => Recognize(first), ThreadPriority.AboveNormal); }
        Start("Talkie MT", TranslateLoop, ThreadPriority.Normal);
        if (_quality != null) Start("Talkie Polish", PolishLoop, ThreadPriority.BelowNormal);
        if (_voice != null) Start("Talkie TTS", SpeakLoop, ThreadPriority.Normal);
    }

    void Start(string name, Action body, ThreadPriority priority)
    {
        var t = new Thread(() =>
        {
            try { body(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Fault?.Invoke($"{name}: {e.Message}"); }
        }) { IsBackground = true, Name = name, Priority = priority };
        _threads.Add(t);
        t.Start();
    }

    // ---- input -------------------------------------------------------------------------------------------------

    public void OpenTrack(int id, TrackSettings settings)
    {
        if (_tracks.TryGetValue(id, out var t) && !t.Closing)
        {
            var changed = (t.Settings.Language, t.Settings.Likely) != (settings.Language, settings.Likely);
            t.Settings = settings;
            if (changed) t.Relearn();
        }
        else _tracks[id] = new Track(id, settings, _vad, _settings.Expected, this);
    }

    public void CloseTrack(int id)
    {
        if (_tracks.TryGetValue(id, out var t)) { t.Closing = true; _audio.Release(); }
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
            if (t.Closing && t.QueuedSamples == 0) { _tracks.TryRemove(new(t.Id, t)); t.Dispose(); return false; }
            t.Release();
            return true;
        }
        catch (InvalidOperationException e)
        {
            Fault?.Invoke("Konuşma tanıma: " + e.Message);
            _tracks[t.Id] = new Track(t.Id, t.Settings, _vad, _settings.Expected, this);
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
            if (_lines.Remove(id, out var line)) { line.Stage = CaptionStage.Polished; line.Running?.Cancel(); }
            if (_live.TryGetValue(track.Id, out var l) && l.Id == id) _live.Remove(track.Id);
        }
        CaptionWithdrawn?.Invoke(track.Id, id);
    }

    void ITrackSink.Open(Track track, long id, string? language, string text, string settled, long stamp) => Update(track, id, language, text, settled, stamp, CaptionStage.Live);
    void ITrackSink.Closed(Track track, long id, string? language, string text, long stamp) => Update(track, id, language, text, text, stamp, CaptionStage.Final);

    void Update(Track track, long id, string? language, string text, string settled, long stamp, CaptionStage stage)
    {
        lock (_gate)
        {
            if (!_lines.TryGetValue(id, out var line))
            {
                _lines[id] = line = new Line { Track = track, Id = id, Settings = track.Settings };
                foreach (var old in _lines.Keys.Where(k => k < id - 200).ToList()) _lines.Remove(old);
            }
            line.Settings = track.Settings;
            line.Language = language;
            line.Source = text;
            line.Settled = settled;
            line.Stamp = stamp;
            var final = stage == CaptionStage.Final;
            // A line that was finished may reopen when the speaker carries on after a breath.
            line.Stage = CaptionStage.Live;
            if (language == line.Settings.Target || language == null && final)
            {
                line.Translation = text;
                line.Second = "";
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
                _finals.Enqueue(line);
            }
            else if (language != null && settled.Length > 3 && settled != line.Translated) _live[track.Id] = line;
            else return;
        }
        _translate.Release();
    }

    void Emit(Line l) => CaptionReady?.Invoke(new(l.Track.Id, l.Id, l.Language, l.Source, l.Translation, l.Stable, l.Stage, l.Latency, l.Second));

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
                    var result = known ? line.Translation : _fast.Translate(_glossary.ToPlain(text, language), language, target, cancel.Token);
                    var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                    if (!known) _translateMs += (ms - _translateMs) * .1;
                    Publish(line, text, language, target, result, final);
                    TranslateSecond(line, text, language, final, cancel.Token);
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
            final = _finals.TryDequeue(out line);
            if (!final)
            {
                line = _live.Values.MinBy(l => l.LiveAt);
                if (line != null)
                {
                    // Bounds the load: live updates use at most about two thirds of one worker, however slow the machine is.
                    var due = line.LiveAt + (long)(Math.Max(220, _translateMs * (line.Settings.Second == null ? 1.5 : 3)) * Stopwatch.Frequency / 1000);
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
            (line.Translated, line.TranslatedFrom) = (text, (language, target));
            if (final && line.Source != text) return;
            if (!final) result = Segmenter.OpenEnd(text, result);
            line.Stable = final ? result.Length : Segmenter.StablePrefix(line.Translation, result);
            line.Translation = result;
            line.Latency = (int)Stopwatch.GetElapsedTime(line.Stamp).TotalMilliseconds;
            if (final) line.Stage = CaptionStage.Final;
            Emit(line);
            if (!final) return;
            if (_quality != null)
            {
                PolishLater(line, text, language, target, result);
            }
            else Speak(line, result);
        }
    }

    void PolishLater(Line line, string text, string language, string target, string draft)
    {
        _polish.AddLast((line, text, language, target, draft));
        // Falling behind helps nobody: the oldest waiting lines keep their good first translation.
        while (_polish.Count > 4)
        {
            var skipped = _polish.First!.Value;
            _polish.RemoveFirst();
            if (skipped.Target == skipped.Line.Settings.Target) Speak(skipped.Line, skipped.Draft);
        }
        _polishSignal.Release();
    }

    /// <summary>For listeners of another language than the first. Never delays a finished sentence of somebody else.</summary>
    void TranslateSecond(Line line, string text, string language, bool final, CancellationToken cancel)
    {
        var target = line.Settings.Second;
        lock (_gate)
        {
            if (target == null || target == language || target == line.Settings.Target)
            {
                if (line.Second.Length > 0) { line.Second = ""; Emit(line); }
                return;
            }
            if (!final && _finals.Count > 0) return;
        }
        var result = line.SecondFrom == (text, language, target) && line.Second.Length > 0 ? line.Second : _fast.Translate(_glossary.ToPlain(text, language), language, target, cancel);
        lock (_gate)
        {
            if (final && line.Source != text) return;
            line.SecondFrom = (text, language, target);
            line.Second = final ? result : Segmenter.OpenEnd(text, result);
            Emit(line);
            if (final && _quality != null) PolishLater(line, text, language, target, result);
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
            var result = _quality!.Translate(job.Source, job.Language, target, _glossary.Match(job.Source, job.Language, target), job.Draft, _stop.Token);
            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _polishMs = _polishMs == 0 ? ms : _polishMs + (ms - _polishMs) * .1;
            if (!Trustworthy(job.Source, job.Language, job.Draft, result, target)) result = job.Draft;
            lock (_gate)
            {
                if (!first)
                {
                    if (job.Line.Source != job.Source || job.Line.Stage == CaptionStage.Live || job.Line.Settings.Second != target) continue;
                    job.Line.Second = result;
                    Emit(job.Line);
                    continue;
                }
                if (job.Line.Source == job.Source && job.Line.Stage == CaptionStage.Final)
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
    internal static bool Trustworthy(string source, string language, string draft, string result, string target)
    {
        if (string.IsNullOrWhiteSpace(result) || result.Length > Math.Max(60, Math.Max(draft.Length, source.Length) * 5 / 2)) return false;
        if (source.Length > 12 && string.Equals(source, result, StringComparison.OrdinalIgnoreCase)) return false;
        // Letters of the source language are left-overs, except in names that the plain translation kept too.
        var foreign = !Languages.Cyrillic(target);
        if (Foreign(result, foreign) > Foreign(draft, foreign)) return false;
        var heard = LanguageGuess.Detect(result, new[] { target, language, "en" }.Distinct().ToList());
        return heard == null || heard == target;
    }

    static int Foreign(string text, bool cyrillic) => text.Count(c => char.IsLetter(c) && c is >= '\u0400' and <= '\u04FF' == cyrillic);

    // ---- speech ------------------------------------------------------------------------------------------------------

    void Speak(Line line, string text)
    {
        if (_voice != null && line.Settings.Speak && text.Length > 0 && _speech.Count < 6) _speech.Add((line, text));
    }

    void SpeakLoop()
    {
        foreach (var (line, text) in _speech.GetConsumingEnumerable(_stop.Token))
            foreach (var pcm in _voice!.Speak(text, line.Settings.Target, line.Settings.Voice))
                SpeechReady?.Invoke(line.Track.Id, line.Id, pcm, _voice.SampleRate);
    }

    /// <summary>Speaks arbitrary text, used for the voice preview.</summary>
    public void Say(int track, string text, string language, int voice)
    {
        if (_voice == null) return;
        var t = new Track(track, new TrackSettings("", language, language, true, voice), _vad, _settings.Expected, this);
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
        _ears.Dispose();
        _vad.Dispose();
    }
}
