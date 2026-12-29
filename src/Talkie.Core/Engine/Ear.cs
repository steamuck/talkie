namespace Talkie.Engine;

/// <summary>A part of a word, when it was said, and how sure the model is of it.</summary>
readonly record struct Piece(string Text, float At, float LogProb);

/// <summary>A recogniser that writes down whole recordings.</summary>
interface IEar : IDisposable
{
    /// <summary>May be called by several threads at once.</summary>
    List<Piece> Hear(ReadOnlySpan<float> audio);
}
