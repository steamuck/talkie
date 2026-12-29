namespace Talkie.Engine;

/// <summary>Cuts the growing transcript of one utterance into sentences worth translating as a unit.</summary>
static class Segmenter
{
    const int MinWords = 3, MaxWords = 28;

    /// <summary>A sign of Chinese or Japanese, which are written without spaces. Two of them say about as much as one word.</summary>
    public static bool Dense(char c) => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or '々';

    /// <summary>Length of the first finished sentence in <paramref name="s"/>, or 0 while it is still open.</summary>
    public static int NextCut(string s)
    {
        int halves = 0, comma = 0, commaHalves = 0, lastSpace = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (Dense(c)) halves++;
            else if (char.IsWhiteSpace(c))
            {
                if (i > 0 && !char.IsWhiteSpace(s[i - 1]) && !Dense(s[i - 1])) halves += 2;
                lastSpace = i;
            }
            if (halves >= MaxWords * 2 && (char.IsWhiteSpace(c) || Dense(c))) return commaHalves >= MaxWords * 2 / 3 ? comma : i;
            if (c is ',' or ';' or ':' or '、' or '，' or '；') { comma = i + 1; commaHalves = halves; }
            var full = c is '。' or '？' or '！' || c is '?' or '!' && i > 0 && Dense(s[i - 1]);
            if (!full && c is not ('.' or '?' or '!' or '…')) continue;
            // The sentence only counts as finished once something follows it.
            if (i + 1 >= s.Length || !full && !char.IsWhiteSpace(s[i + 1])) continue;
            if (full ? halves < 6 : halves + 2 < MinWords * 2) continue;
            if (c == '.' && IsAbbreviation(s.AsSpan(lastSpace, i - lastSpace).Trim())) continue;
            if (s.AsSpan(i + 1).Trim().Length > 0) return i + 1;
        }
        return 0;
    }

    static bool IsAbbreviation(ReadOnlySpan<char> w) =>
        w.Length <= 1 || w is "Dr" or "Mr" or "Mrs" or "Ms" or "St" or "vs" or "vb" or "Av" or "No" or "Prof" or "Sr" or "Sra" or "bzw" or "usw" or "ca" or "etc" || int.TryParse(w, out _) && w.Length <= 2;

    public static int Words(string s) => (s.Count(Dense) + 1) / 2 + s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => !w.Any(Dense));

    /// <summary>Text without its last word, which the recogniser may still be spelling out.</summary>
    public static string WithoutLastWord(string s)
    {
        s = s.TrimEnd();
        if (s.Length > 0 && Dense(s[^1])) return s.Length <= 2 ? "" : s[..^2].TrimEnd();
        var cut = s.LastIndexOf(' ');
        return cut <= 0 ? "" : s[..cut].TrimEnd();
    }

    public static bool EndsSentence(string s) => s.TrimEnd() is [.., '.' or '?' or '!' or '…' or '。' or '？' or '！'];

    /// <summary>Characters of <paramref name="now"/> covered by the leading words it shares with <paramref name="before"/>.</summary>
    public static int StablePrefix(string before, string now)
    {
        int n = Math.Min(before.Length, now.Length), i = 0, stable = 0;
        if (n == 0) return 0;
        while (i < n && before[i] == now[i]) { i++; if (i == now.Length || char.IsWhiteSpace(now[i]) || Dense(now[i - 1])) stable = i; }
        return i == n && before.Length > n && !char.IsWhiteSpace(before[n]) && !Dense(before[n - 1]) && stable == n ? now.LastIndexOf(' ', Math.Max(0, n - 1)) is var k and > 0 ? k : 0 : stable;
    }

    /// <summary>The translators close every fragment with a full stop; an open sentence should not look finished.</summary>
    public static string OpenEnd(string source, string translation) =>
        EndsSentence(source) ? translation : translation.TrimEnd().TrimEnd('.', '…', '。').TrimEnd();
}
