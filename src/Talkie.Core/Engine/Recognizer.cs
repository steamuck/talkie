using System.Diagnostics;
using Talkie.Native;

namespace Talkie.Engine;

/// <summary>
/// Holds a model of its own for every group of languages: a small live one for Turkish, one for Russian and English, a
/// strong one for all European languages, and one each for Chinese, Japanese and Korean. Only those expected are loaded.
/// </summary>
sealed class Recognizer : IDisposable, IListeners
{
    /// <summary>Folders below "models".</summary>
    public const string Turkish = "asr-tr", Pair = "asr-ru-en", Europe = "asr-eu", Chinese = "asr-zh", Japanese = "asr-ja", Korean = "asr-ko", Check = "asr-tr-check", Card = "asr-big.gguf", Tongue = "language.gguf";

    readonly TurkishModel? _turkish;
    readonly List<LiveEar> _ears = [];
    readonly List<Rival> _rivals = [];
    readonly LanguageEar? _tongue;
    readonly TextLanguage _letters;

    /// <summary>How many speakers can be heard at the same time, each on a thread of its own.</summary>
    public int Listeners { get; }

    /// <summary>Part of the computer that one speaker keeps busy.</summary>
    public double Load { get; }

    public SecondHearing Second { get; }
    ISecondListener IListeners.Second => Second;

    /// <summary>The model that hears a language when these are expected.</summary>
    public static string Home(string language, IEnumerable<string> expected, bool strong) => language switch
    {
        "tr" => Turkish, "zh" => Chinese, "ja" => Japanese, "ko" => Korean,
        "ru" or "en" when !strong && !expected.Any(l => l is not ("tr" or "ru" or "en" or "zh" or "ja" or "ko")) => Pair,
        _ => Europe,
    };

    public Recognizer(EngineSettings s)
    {
        // Library calls take file names in the old Windows alphabet; short relative ones survive any folder name.
        Environment.CurrentDirectory = Path.Combine(s.Root, "models");
        Listeners = s.Pace.Listeners;
        _letters = new(Path.Combine(s.Root, "assets", "languages.bin"));
        // The small model for Russian and English does until the strong one has been downloaded.
        var strong = s.Strong && (Directory.Exists(Europe) || !Directory.Exists(Pair));
        var homes = s.Expected.Distinct().GroupBy(l => Home(l, s.Expected, strong)).ToArray();
        // Several files are read at once: the first word must not wait for the last model.
        var loads = homes.Select(h => Task.Run(() => Read(h.Key, s))).ToArray();
        var tongue = homes.Length > 1 && File.Exists(Tongue) ? Task.Run(() => { var t = new LanguageEar(Tongue, Math.Min(2, s.ListenThreads), s.Card); t.Judge(new float[16000], ["tr", "en"]); return t; }) : null;
        try
        {
            for (var i = 0; i < homes.Length; i++)
            {
                string[] languages = [.. homes[i]];
                var (offset, slope, limit) = Fit(homes[i].Key);
                if (loads[i].GetAwaiter().GetResult() is { } ear)
                {
                    var live = new LiveEar(ear, s.Pace);
                    _ears.Add(live);
                    _rivals.Add(new(languages, live.Open, offset, slope, limit, false));
                }
                else
                {
                    _turkish = new TurkishModel(Turkish);
                    _rivals.Add(new(languages, _turkish.Open, offset, slope, limit, true));
                }
            }
            _tongue = tongue?.GetAwaiter().GetResult();
        }
        catch { Task.WaitAll([.. loads, tongue ?? Task.CompletedTask], 0); throw; }
        Second = new(_letters);
        Load = Measure();
    }

    /// <summary>Calls the second Turkish listener. Nobody's first word has to wait for it.</summary>
    public void CallTurkish(EngineSettings s)
    {
        if (s.CheckThreads > 0 && s.Expected.Contains("tr") && Directory.Exists(Check)) Second.CallTurkish(() => ReadCheck(s));
    }

    public bool CallCard() => Second.CallCard(ReadCard);

    static IEar? Read(string folder, EngineSettings s)
    {
        if (!Directory.Exists(folder)) throw new EngineException(Trouble.ModelMissing, folder);
        IEar? ear = folder switch
        {
            Turkish => null,
            Japanese or Korean => new TransducerModel(folder, s.ListenThreads),
            Chinese => new SherpaEar(folder, "transducer", s.ListenThreads),
            _ => new SherpaEar(folder, "nemo_transducer", s.ListenThreads),
        };
        // The first hearing sets up memory; nobody should wait for that in their first sentence.
        ear?.Hear(Noise(3));
        return ear;
    }

    static TurkishCheck? ReadCheck(EngineSettings s)
    {
        try
        {
            var c = new TurkishCheck(Check, Path.Combine(NativeRuntime.ListenFolder, "balbal_ops.dll"), s.CheckThreads);
            c.Listen(Noise(3), out _);
            return c;
        }
        catch (Exception e) when (e is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException) { return null; }
    }

    static CardEar? ReadCard()
    {
        try
        {
            var c = new CardEar(Card);
            c.Hear(Noise(3), "en");
            return c;
        }
        // The first listener does well on its own.
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>How much each model's own opinion of its text is worth, measured with speech of all 13 languages.</summary>
    static (float Offset, float Slope, float Limit) Fit(string folder) => folder switch
    {
        Turkish => (6.5f, 10.5f, -.95f),
        Pair => (4.1f, 8.6f, -.75f),
        Europe => (5.3f, 11.6f, -.75f),
        Chinese => (3.6f, 11.8f, -.8f),
        Japanese => (4.6f, 32, -.5f),
        _ => (4, 15.3f, -.7f),
    };

    static float[] Noise(int seconds)
    {
        var random = new Random(1);
        var noise = new float[16000 * seconds];
        for (var i = 0; i < noise.Length; i++) noise[i] = (random.NextSingle() - .5f) * .02f;
        return noise;
    }

    /// <param name="language">Null = find out.</param>
    /// <param name="usual">What this speaker spoke before.</param>
    /// <param name="known">More than a word or two says so.</param>
    public ISpeechStream Open(string? language, string? usual = null, bool known = true)
    {
        if (language != null && _rivals.FirstOrDefault(r => r.Languages.Contains(language)) is { } only) return new Contest([only with { Languages = [language] }], null, _letters, language);
        return new Contest(_rivals, _tongue, _letters, usual, known);
    }

    double Measure()
    {
        var noise = Noise(3);
        if (_ears.Count > 0)
        {
            var t0 = Stopwatch.GetTimestamp();
            _ears[0].Hear(noise);
            return Stopwatch.GetElapsedTime(t0).TotalSeconds / 3;
        }
        using var stream = _turkish!.Open();
        long begin = 0;
        for (var i = 0; i < 9; i++)
        {
            if (i == 4) begin = Stopwatch.GetTimestamp();
            stream.Push(noise.AsSpan(i * 5120, 5120));
            while (stream.Next() != null) { }
        }
        return Stopwatch.GetElapsedTime(begin).TotalMilliseconds / (5 * 320.0);
    }

    public void Dispose()
    {
        Second.Dispose();
        _turkish?.Dispose();
        foreach (var e in _ears) e.Dispose();
        _tongue?.Dispose();
    }
}
