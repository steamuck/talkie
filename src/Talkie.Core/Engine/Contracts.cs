namespace Talkie.Engine;

public enum CaptionStage { Live, Final, Polished }

/// <summary>One line on screen. The same id is sent again and again while the sentence grows and gets translated.</summary>
/// <param name="Stable">Leading characters of <paramref name="Translation"/> that survived the last update.</param>
/// <param name="More">The same words in the further languages, each under the other.</param>
/// <param name="LatencyMs">Time from the newest audio in this text until the caption was ready.</param>
public sealed record Caption(int Track, long Id, string? Language, string Source, string Translation, int Stable, CaptionStage Stage, int LatencyMs, string More = "");

/// <param name="Language">Fixed language code, or null to detect among <see cref="EngineSettings.Expected"/>.</param>
/// <param name="Target">Language the speech is translated into.</param>
/// <param name="More">Further languages the speech is translated into, right after the first.</param>
/// <param name="Speak">Synthesise the finished translations.</param>
/// <param name="Voice">Voice number of the synthesiser.</param>
/// <param name="Likely">What this speaker spoke last time. Tried first, but not taken for granted.</param>
public sealed record TrackSettings(string Name, string? Language, string Target, bool Speak = false, int Voice = 0, string? Likely = null, IReadOnlyList<string>? More = null);

/// <summary>How much of the computer Talkie may use. Every level translates with the same model.</summary>
public enum PowerLevel { Auto, Light, Balanced, High, Max }

/// <summary>Whether an extra is used: where it fits, always, or never.</summary>
public enum Extra { Auto, On, Off }

public sealed record EngineSettings
{
    public required string Root { get; init; }
    public PowerLevel Level { get; init; }
    /// <summary>Whether the graphics card may help.</summary>
    public Extra Graphics { get; init; }
    /// <summary>Whether finished sentences are rewritten by a language model on the graphics card.</summary>
    public Extra Polish { get; init; }
    public bool Speech { get; init; }
    /// <summary>Translations address one person the way friends do.</summary>
    public bool Familiar { get; init; } = true;
    public IReadOnlyList<string> Expected { get; init; } = ["tr", "ru", "en"];

    // The rest is decided by Hardware.Choose.

    public Pace Pace { get; init; } = new(.9f, .32f, 1.5f, 2);
    /// <summary>Processor threads for one hearing.</summary>
    public int ListenThreads { get; init; } = 1;
    /// <summary>Processor threads for the second Turkish listener, 0 = none.</summary>
    public int CheckThreads { get; init; }
    public int TranslatorThreads { get; init; } = 2;
    /// <summary>The model of many languages also hears Russian and English, which a smaller one could do as well.</summary>
    public bool Strong { get; init; }
    /// <summary>The second listener for other languages runs on the graphics card.</summary>
    public bool Card { get; init; }
    /// <summary>Graphics card for the rewriting, -1 = off.</summary>
    public int QualityGpu { get; init; } = -1;
    /// <summary>Bytes on that card.</summary>
    public long CardMemory { get; init; }
}

/// <summary>What the engine runs with on this computer.</summary>
/// <param name="Load">Part of the computer that one speaker keeps busy.</param>
/// <param name="Crowded">A helper stays away from the graphics card because its memory is full.</param>
public sealed record EngineReport(PowerLevel Level, double Load, bool TurkishCheck, bool Card, bool Polish, bool Voice, bool Crowded = false);

public sealed record EngineStats(int Tracks, int Speaking, double AsrLoad, double BacklogMs, double TranslateMs, double PolishMs);
