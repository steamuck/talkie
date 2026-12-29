namespace Talkie.Engine;

/// <summary>
/// Whether the helpers on the graphics card have to make room for a game, or may come back. Asked every two seconds.
/// Windows would let both stay and carry their memory to and fro, which costs the game a quarter of its pictures.
/// </summary>
sealed class CardRoom(long total)
{
    public enum Advice { Stay, Come, Leave }

    const long Reserve = 1L << 29;
    const int Sure = 3;
    int _tight, _roomy, _patience = 1;

    /// <param name="used">What all programs together use, Talkie included.</param>
    /// <param name="here">Whether there is a helper that could leave.</param>
    /// <param name="next">What the next helper would need, 0 = nobody is waiting.</param>
    public Advice Look(long used, bool here, long next)
    {
        var free = total - used;
        _tight = here && free < Reserve ? _tight + 1 : 0;
        // Whoever left once needs more room and more time to come back, or both sides would keep giving way to each other.
        _roomy = next > 0 && free > next + (_patience > 1 ? 2 * Reserve : Reserve) ? _roomy + 1 : 0;
        if (_tight >= Sure)
        {
            (_tight, _roomy, _patience) = (0, 0, Math.Min(300, _patience == 1 ? 20 : _patience * 2));
            return Advice.Leave;
        }
        if (_roomy < _patience) return Advice.Stay;
        _roomy = 0;
        return Advice.Come;
    }
}
