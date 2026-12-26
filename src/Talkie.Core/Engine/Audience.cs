namespace Talkie.Engine;

/// <summary>Decides into which languages the user's own words go: those the others were heard speaking.</summary>
public static class Audience
{
    /// <summary>More than two translations under each other nobody reads in time.</summary>
    public const int Most = 2;
    /// <summary>A single misheard sentence must not add a language; a source with several people in it may well have two.</summary>
    const double Share = .3;

    /// <param name="mine">What the user speaks.</param>
    /// <param name="usual">Taken as long as nobody is known to need another language.</param>
    /// <param name="others">For everybody else, how much was heard of which language; empty while they have not spoken.</param>
    public static string[] Choose(string mine, string usual, IReadOnlyCollection<IReadOnlyDictionary<string, double>> others)
    {
        var needed = others.SelectMany(o => Main(o).Select(l => (Language: l, Amount: o[l])))
            .Where(x => x.Language != mine).GroupBy(x => x.Language)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(x => x.Amount)).Take(Most).Select(g => g.Key).ToArray();
        if (needed.Length > 0) return needed;
        // Everybody speaks the user's own language: there is nothing to translate.
        if (others.Count > 0 && others.All(o => o.Count > 0)) return [mine];
        return [usual];
    }

    /// <summary>The languages somebody really speaks, most used first.</summary>
    public static IEnumerable<string> Main(IReadOnlyDictionary<string, double> heard)
    {
        var all = heard.Values.Sum();
        return heard.Where(h => h.Value >= all * Share).OrderByDescending(h => h.Value).Select(h => h.Key);
    }

    /// <summary>Counts a finished sentence. Older ones fade, so that somebody switching languages is followed.</summary>
    public static void Hear(Dictionary<string, double> heard, string language, int letters)
    {
        foreach (var l in heard.Keys.ToArray()) if ((heard[l] *= .8) < 1) heard.Remove(l);
        heard[language] = heard.GetValueOrDefault(language) + Math.Clamp(letters, 4, 40);
    }
}
