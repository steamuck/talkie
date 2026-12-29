namespace Talkie.Engine;

/// <param name="Language">Null while nobody knows.</param>
/// <param name="Fixed">Leading characters of <paramref name="Text"/> that no later result of this stream changes.</param>
/// <param name="Sure">Above 0 when the model seems to understand what it hears, far below when it guesses.</param>
/// <param name="Times">At which sample some of the characters were said, in order.</param>
public readonly record struct AsrResult(string Text, bool IsFinal, string? Language, int Fixed, float Sure = 0, IReadOnlyList<(int Char, int Sample)>? Times = null);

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
