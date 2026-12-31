namespace Talkie.Discord;

/// <summary>
/// Whether a page behind other windows still shows everything at once. Most are brought up to date only about once a second
/// then, together with their clock: somebody may begin and finish in between without a sign. On a page that is alive the
/// signs change at any time between two ticks of the clock.
/// </summary>
public sealed class Pulse
{
    const int Enough = 3;
    long _last = long.MinValue / 2;
    int _quick;
    bool _late;

    /// <summary>The signs come in time.</summary>
    public bool Quick => _quick >= Enough;

    /// <summary>Until now there was no question about it.</summary>
    public void Reset() => (_last, _quick, _late) = (long.MinValue / 2, 0, false);

    /// <summary>Something on the page has changed.</summary>
    /// <param name="now">Milliseconds.</param>
    /// <param name="signs">Not only the clock, but somebody's sign.</param>
    public void Beat(long now, bool signs)
    {
        var pause = now - _last;
        _last = now;
        if (pause < 700) _quick = Math.Min(_quick + 1, Enough);
        // Nothing for a whole second before and after a sign: only the next look at the clock had brought it along.
        else if (_late && pause > 900) _quick = 0;
        _late = signs && pause > 900;
    }
}
