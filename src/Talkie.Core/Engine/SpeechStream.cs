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

    /// <summary>Now it is known who speaks, and so what they usually speak.</summary>
    void Expect(string? language) { }

    /// <summary>The newest text, or null when nothing changed.</summary>
    AsrResult? Next();
}

/// <summary>Everybody who listens to the speakers.</summary>
interface IListeners
{
    /// <param name="language">Null = find out.</param>
    /// <param name="usual">What this speaker spoke before.</param>
    /// <param name="known">More than a word or two says so.</param>
    ISpeechStream Open(string? language, string? usual, bool known);
    ISecondListener Second { get; }
}

/// <summary>Hears finished sentences once more.</summary>
interface ISecondListener
{
    bool Knows(string? language);
    /// <param name="done">Called from another thread when the answer is there.</param>
    Check? Start(ReadOnlySpan<float> audio, string? language, Action done);
    /// <summary>The better text for a sentence that the first listener wrote down as <paramref name="first"/>.</summary>
    string Improve(Check check, string first);
}

/// <summary>Tells the speech of one speaker from everything else, frame by frame.</summary>
interface IVoiceDetector : IDisposable
{
    float Process(ReadOnlySpan<float> frame);
}
