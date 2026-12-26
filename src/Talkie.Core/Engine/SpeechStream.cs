namespace Talkie.Engine;

/// <param name="Fixed">Leading characters of <paramref name="Text"/> that no later result of this stream changes.</param>
/// <param name="Sure">Average log-probability of the pieces the text is made of: about -0.4 when the model understands, below -1 when it guesses.</param>
public readonly record struct AsrResult(string Text, bool IsFinal, string? Language, int Fixed, float Sure = 0);

/// <summary>One utterance being recognised. Driven by a single thread.</summary>
public interface ISpeechStream : IDisposable
{
    void Push(ReadOnlySpan<float> samples);

    /// <summary>The speaker paused; the sentence may be over.</summary>
    void Pause() { }

    /// <summary>No more audio follows. The next result is final.</summary>
    /// <param name="silent">Nothing was said since <see cref="Pause"/>.</param>
    void Finish(bool silent = false);

    /// <summary>The newest text, or null when nothing changed.</summary>
    AsrResult? Next();
}
