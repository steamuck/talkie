namespace Talkie.Engine;

/// <summary>Cuts the growing transcript of one utterance into sentences worth translating as a unit.</summary>
static class Segmenter
{
    const int MinWords = 3, MaxWords = 28;

    /// <summary>Length of the first finished sentence in <paramref name="s"/>, or 0 while it is still open.</summary>
    public static int NextCut(string s)
    {
        int words = 0, comma = 0, commaWords = 0, lastSpace = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c))
            {
                if (i > 0 && !char.IsWhiteSpace(s[i - 1])) words++;
                if (words >= MaxWords) return commaWords >= MaxWords / 3 ? comma : i;
                lastSpace = i;
                continue;
            }
            if (c is ',' or ';' or ':' or '،' or '、') { comma = i + 1; commaWords = words; }
            var full = c is '。' or '？' or '！';
            if (!full && c is not ('.' or '?' or '!' or '…' or '؟' or '।')) continue;
            // The sentence only counts as finished once something follows it.
            if (i + 1 >= s.Length || !full && !char.IsWhiteSpace(s[i + 1])) continue;
            if (full ? i < 6 : words + 1 < MinWords) continue;
            if (c == '.' && IsAbbreviation(s.AsSpan(lastSpace, i - lastSpace).Trim())) continue;
            if (s.AsSpan(i + 1).Trim().Length > 0) return i + 1;
        }
        return 0;
    }

    static bool IsAbbreviation(ReadOnlySpan<char> w) =>
        w.Length <= 1 || w is "Dr" or "Mr" or "Mrs" or "Ms" or "St" or "vs" or "vb" or "Av" or "No" or "Prof" || int.TryParse(w, out _) && w.Length <= 2;

    /// <summary>Text without its last word, which the recogniser may still be spelling out.</summary>
    public static string WithoutLastWord(string s)
    {
        s = s.TrimEnd();
        var cut = s.LastIndexOf(' ');
        return cut <= 0 ? "" : s[..cut].TrimEnd();
    }

    public static bool EndsSentence(string s) => s.TrimEnd() is [.., '.' or '?' or '!' or '…' or '。' or '？' or '！' or '؟' or '।'];

    /// <summary>Characters of <paramref name="now"/> covered by the leading words it shares with <paramref name="before"/>.</summary>
    public static int StablePrefix(string before, string now)
    {
        int n = Math.Min(before.Length, now.Length), i = 0, stable = 0;
        while (i < n && before[i] == now[i]) { i++; if (i == now.Length || char.IsWhiteSpace(now[i])) stable = i; }
        return i == n && before.Length > n && !char.IsWhiteSpace(before[n]) && stable == n ? now.LastIndexOf(' ', Math.Max(0, n - 1)) is var k and > 0 ? k : 0 : stable;
    }

    /// <summary>The translators close every fragment with a full stop; an open sentence should not look finished.</summary>
    public static string OpenEnd(string source, string translation) =>
        EndsSentence(source) ? translation : translation.TrimEnd().TrimEnd('.', '…', '。', '।').TrimEnd();
}
