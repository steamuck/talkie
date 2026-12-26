using System.Diagnostics;
using System.Runtime.InteropServices;
using Talkie.Native;

namespace Talkie.Engine;

/// <summary>
/// Chooses the best model for each language: a small live one for Turkish, a strong one for Russian and English, and the
/// broad one, loaded only when somebody needs it, for all others.
/// </summary>
sealed class Recognizer : IDisposable
{
    readonly string _root;
    readonly int _gpu, _context;
    readonly TurkishModel? _turkish;
    readonly PairModel? _pair;
    AsrModel? _broad;

    public IReadOnlyList<string> Expected { get; }

    /// <summary>Whether <see cref="Open"/> tells the expected languages apart by itself.</summary>
    public bool Decides { get; }

    /// <summary>How many speakers can be heard at the same time, each on a thread of its own.</summary>
    public int Listeners { get; }

    /// <summary>Part of one processor core that a Turkish speaker keeps busy.</summary>
    public double Load { get; }

    public Recognizer(EngineSettings settings)
    {
        (_root, _gpu, _context) = (settings.Root, settings.AsrGpu, settings.RightContext);
        Expected = settings.Expected;
        Decides = Expected.All(Special);
        // The broad model runs on one device that several speakers cannot use at once.
        Listeners = Decides ? Math.Max(1, settings.Listeners) : 1;
        // Library calls take file names in the old Windows alphabet; short relative ones survive any folder name.
        Environment.CurrentDirectory = Path.Combine(_root, "models");
        if (Expected.Contains("tr")) _turkish = new TurkishModel("asr-tr");
        if (Expected.Contains("ru") || Expected.Contains("en")) _pair = new PairModel("asr-ru-en", settings.ListenThreads, Listeners);
        if (!Decides) Broad();
        Load = Measure();
    }

    /// <summary>Whether a model of its own exists for the language.</summary>
    public static bool Special(string language) => language is "tr" or "ru" or "en";

    AsrModel Broad()
    {
        if (_broad != null) return _broad;
        var path = Path.Combine(_root, "models", Models.ModelStore.Broad);
        if (!File.Exists(path)) throw new InvalidOperationException("Türkçe, Rusça ve İngilizce dışındaki diller için ek model gerekli. Durdurup yeniden başlatınca indirebilirsin.");
        NativeRuntime.Initialize(Path.Combine(_root, "native"), _gpu >= 0);
        return _broad = new AsrModel(path, _gpu, _context);
    }

    /// <param name="language">Null = find out.</param>
    /// <param name="usual">What this speaker spoke before.</param>
    public ISpeechStream Open(string? language, string? usual = null)
    {
        if (language == null && Decides)
            return _turkish != null && _pair != null ? new DuoStream(_turkish, _pair, Expected, usual) : _turkish != null ? _turkish.Open() : _pair!.Open();
        if (language == "tr" && _turkish != null) return _turkish.Open();
        if (language is "ru" or "en" && _pair != null) return _pair.Open();
        return Broad().Open(Languages.Find(language)?.Locale ?? "auto");
    }

    double Measure()
    {
        var random = new Random(1);
        var noise = new float[16000 * 32 / 100];
        for (var i = 0; i < noise.Length; i++) noise[i] = (random.NextSingle() - .5f) * .02f;
        using var stream = Open(Expected.Contains("tr") ? "tr" : Expected[0]);
        long t0 = 0;
        const int warm = 4, runs = 5;
        for (var i = 0; i < warm + runs; i++)
        {
            if (i == warm) t0 = Stopwatch.GetTimestamp();
            stream.Push(noise);
            while (stream.Next() != null) { }
        }
        var load = Stopwatch.GetElapsedTime(t0).TotalMilliseconds / (runs * 320.0);
        // The first hearing sets up memory; nobody should wait for that in their first sentence.
        _pair?.Hear(noise);
        return load;
    }

    public void Dispose()
    {
        _turkish?.Dispose();
        _pair?.Dispose();
        _broad?.Dispose();
    }
}

/// <summary>
/// Finds out which language is spoken by letting both special models listen: the one that understands is far surer of
/// itself. For somebody who usually speaks Turkish the second one only wakes up when the first gets into trouble; the other
/// way round the Turkish one always listens to the first words, because it costs next to nothing.
/// </summary>
sealed class DuoStream(TurkishModel turkish, PairModel pair, IReadOnlyList<string> expected, string? usual) : ISpeechStream
{
    const int Rate = 16000, Memory = Rate * 12;
    /// <summary>Audio before the first word that every utterance starts with.</summary>
    const int Lead = Rate / 2;
    /// <summary>The Turkish model is this much more modest than the other one.</summary>
    const float Modesty = .3f, Habit = .05f;

    readonly List<float> _audio = [];
    readonly ISpeechStream?[] _streams = new ISpeechStream?[2];
    readonly AsrResult?[] _last = new AsrResult?[2];
    int _length, _chosen = -1;
    bool _finished, _silent, _delivered;
    /// <summary>Text was promised to stay, so the language can no longer change.</summary>
    bool _promised;

    readonly int _usual = usual == "tr" ? 0 : usual != null ? 1 : -1;

    public void Push(ReadOnlySpan<float> samples)
    {
        _length += samples.Length;
        if (_length <= Memory) _audio.AddRange(samples); else _audio.Clear();
        if (_length == samples.Length) { Start(0); if (_usual != 0) Start(1); return; }
        foreach (var s in _streams) s?.Push(samples);
    }

    void Start(int i)
    {
        if (_streams[i] != null || _audio.Count == 0) return;
        _streams[i] = i == 0 ? turkish.Open() : pair.Open();
        _streams[i]!.Push(CollectionsMarshal.AsSpan(_audio));
    }

    public void Pause() { foreach (var s in _streams) s?.Pause(); }

    public void Finish(bool silent = false)
    {
        (_finished, _silent) = (true, silent);
        foreach (var s in _streams) s?.Finish(silent);
    }

    public AsrResult? Next()
    {
        if (_delivered) return null;
        var news = Step(0) | Step(1);
        if (!news && !_finished) return null;
        if (Alone is { } only && !_promised && Score(only) < (_finished ? -.4f : -.45f))
        {
            // The usual language makes no sense here, so perhaps it is not the one being spoken.
            if (!_finished && _length < Lead + Rate * 7 / 10) return null;
            Start(1 - only);
            if (_finished) _streams[1 - only]?.Finish(); else _streams[1 - only]?.Pause();
            Step(1 - only);
        }
        if (_promised) { _delivered = _finished; return Result(_chosen); }
        var best = Score(0) + Bias(0) > Score(1) + Bias(1) ? 0 : 1;
        if (_finished) { _delivered = true; return Result(best); }

        var margin = Score(best) + Bias(best) - Score(1 - best) - Bias(1 - best);
        var speech = (_length - Lead) / (float)Rate;
        // Unsure guesses at the first syllables would show a word in the wrong language and take it back.
        var clear = Score(best) > (best == 1 && speech < 1.5f ? -.5f : -.75f) && margin > .2f && (speech > .9f || best == _usual);
        if (_chosen < 0 && !clear && speech < 2.5f) return null;
        if (_chosen < 0 || best != _chosen && margin > .3f) _chosen = best;
        // Settled: the loser need not listen any longer.
        if (best == _chosen && Alone == null && (speech > 2 && margin > .6f || speech > 6)) Drop(1 - best);
        return Result(_chosen);
    }

    /// <summary>The only model listening, if it is just one.</summary>
    int? Alone => _streams[0] == null ? 1 : _streams[1] == null ? 0 : null;

    void Drop(int i)
    {
        _streams[i]!.Dispose();
        (_streams[i], _last[i]) = (null, null);
    }

    bool Step(int i)
    {
        var any = false;
        while (_streams[i]?.Next() is { } r) { _last[i] = r; any = true; if (r.IsFinal) break; }
        return any;
    }

    /// <summary>How sure a model is, on the scale of the second one. A model that hears nothing scores lowest.</summary>
    float Score(int i)
    {
        if (_last[i] is not { Text.Length: > 0 } r) return -3;
        // Somebody who never speaks Russian here does not do so now.
        if (r.Language != null && !expected.Contains(r.Language)) return r.Sure - 1;
        return i == 0 ? r.Sure + Modesty : r.Sure;
    }

    /// <summary>What was spoken before only counts while there is little to go by.</summary>
    float Bias(int i) => i == _usual && !_finished ? Habit : 0;

    AsrResult? Result(int i)
    {
        if (_last[i] is not { } r) return _finished ? new("", true, usual, 0, -3) : null;
        var settled = Alone != null && _length > Lead + Rate * 5 / 2;
        _promised |= settled && r.Fixed > 0;
        return r with { Language = r.Language ?? usual, IsFinal = _finished, Fixed = _finished || settled ? r.Fixed : 0 };
    }

    public void Dispose() { foreach (var s in _streams) s?.Dispose(); }
}
