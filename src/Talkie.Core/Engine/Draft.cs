namespace Talkie.Engine;

/// <summary>An earlier translation that tells what probably comes next in the new one.</summary>
sealed class Draft(List<int> pieces)
{
    /// <summary>How many guesses are worth their price: each costs a third of finding a piece without a guess.</summary>
    public const int Most = 4;
    int _place;

    /// <summary>What follows in the draft after the pieces written so far. The less certain the place is, the less is given.</summary>
    public List<int> Next(List<int> written, int most = Most)
    {
        if (pieces.Count == 0 || most <= 0) return [];
        if (written.Count > 0)
        {
            // Words may have been put in, left out or changed: go on where the draft has the same as was written last.
            var (best, alike) = (-1, 0);
            for (var end = 0; end < pieces.Count; end++)
            {
                var n = 0;
                while (n < Most && n <= end && n < written.Count && pieces[end - n] == written[^(n + 1)]) n++;
                if (n > alike || n == alike && n > 0 && Math.Abs(end - _place) < Math.Abs(best - _place)) (best, alike) = (end, n);
            }
            if (alike == 0) return [];
            _place = best + 1;
            if (alike < written.Count) most = Math.Min(most, alike);
        }
        return pieces.GetRange(_place, Math.Min(most, pieces.Count - _place));
    }
}
