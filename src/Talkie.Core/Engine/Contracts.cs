namespace Talkie.Engine;

public enum CaptionStage { Live, Final, Polished }

/// <summary>One line on screen. The same id is sent again and again while the sentence grows and gets translated.</summary>
/// <param name="Stable">Leading characters of <paramref name="Translation"/> that survived the last update.</param>
/// <param name="Second">The same words in the second language, when the listeners speak two.</param>
/// <param name="LatencyMs">Time from the newest audio in this text until the caption was ready.</param>
public sealed record Caption(int Track, long Id, string? Language, string Source, string Translation, int Stable, CaptionStage Stage, int LatencyMs, string Second = "");

/// <param name="Name">Shown to the quality model as the speaker of earlier lines.</param>
/// <param name="Language">Fixed language code, or null to detect among <see cref="EngineSettings.Expected"/>.</param>
/// <param name="Target">Language the speech is translated into.</param>
/// <param name="Second">Another language the speech is translated into, right after the first.</param>
/// <param name="Speak">Synthesise the finished translations.</param>
/// <param name="Voice">Voice number of the synthesiser.</param>
/// <param name="Likely">What this speaker spoke last time. Tried first, but not taken for granted.</param>
public sealed record TrackSettings(string Name, string? Language, string Target, bool Speak = false, int Voice = 0, string? Likely = null, string? Second = null);

public sealed record EngineSettings
{
    public required string Root { get; init; }
    public DeviceChoice Device { get; init; }
    public PolishChoice Polish { get; init; }
    /// <summary>GPU for the model of all languages but Turkish, Russian and English, -1 = CPU. Those three never need one.</summary>
    public int AsrGpu { get; init; } = -1;
    /// <summary>GPU for the quality translator, -1 = off.</summary>
    public int QualityGpu { get; init; } = -1;
    /// <summary>Look-ahead of that model in 80 ms frames.</summary>
    public int RightContext { get; init; } = 3;
    /// <summary>How many people are listened to at the same time.</summary>
    public int Listeners { get; init; } = 2;
    /// <summary>Processor threads for one Russian or English sentence.</summary>
    public int ListenThreads { get; init; } = 1;
    public int TranslatorThreads { get; init; } = 2;
    public bool Speech { get; init; }
    public IReadOnlyList<string> Expected { get; init; } = ["tr", "ru", "en"];
}

public sealed record EngineStats(int Tracks, int Speaking, double AsrLoad, double BacklogMs, double TranslateMs, double PolishMs);
