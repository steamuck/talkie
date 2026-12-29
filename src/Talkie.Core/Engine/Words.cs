using System.Globalization;
using System.Text;

namespace Talkie.Engine;

/// <summary>Compares two writings of the same speech word by word. In Chinese and Japanese every sign counts as a word.</summary>
static class Words
{
    /// <summary>Words <c>A0..A1</c> of one text stand where the other has <c>B0..B1</c>.</summary>
    public readonly record struct Part(bool Same, int A0, int A1, int B0, int B1);

    /// <summary>Where the words of a text begin.</summary>
    public static List<int> Starts(string text)
    {
        var starts = new List<int>();
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i])) continue;
            var dense = Segmenter.Dense(text[i]);
            if (i == 0 || char.IsWhiteSpace(text[i - 1]) || dense || Segmenter.Dense(text[i - 1]) && char.IsLetterOrDigit(text[i])) starts.Add(i);
        }
        return starts;
    }

    public static string[] Split(string text)
    {
        var starts = Starts(text);
        return [.. starts.Select((s, i) => text[s..(i + 1 < starts.Count ? starts[i + 1] : text.Length)].TrimEnd())];
    }

    /// <summary>A word without punctuation and capitals.</summary>
    public static string Plain(string word, CultureInfo culture) => string.Concat(word.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLower(culture);

    /// <summary>The parts both texts have in common and what stands between them, in order.</summary>
    public static List<Part> Compare(string[] a, string[] b, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        string[] x = [.. a.Select(w => Plain(w, culture))], y = [.. b.Select(w => Plain(w, culture))];
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = x[i] == y[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        var parts = new List<Part>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            var (i0, j0) = (i, j);
            while (i < a.Length && j < b.Length && x[i] == y[j]) { i++; j++; }
            if (i > i0) { parts.Add(new(true, i0, i, j0, j)); continue; }
            while ((i < a.Length || j < b.Length) && !(i < a.Length && j < b.Length && x[i] == y[j]))
                if (j == b.Length || i < a.Length && common[i + 1, j] >= common[i, j + 1]) i++; else j++;
            parts.Add(new(false, i0, i, j0, j));
        }
        return parts;
    }

    /// <summary>Cuts a better writing of several sentences at the places where the first writing was cut.</summary>
    public static string[] Distribute(IReadOnlyList<string> sentences, string better)
    {
        if (sentences.Count == 1) return [better.Trim()];
        string[][] first = [.. sentences.Select(Split)];
        var second = Split(better);
        var starts = Starts(better);
        var parts = Compare([.. first.SelectMany(w => w)], second);
        var cuts = new int[sentences.Count + 1];
        cuts[^1] = second.Length;
        for (int s = 1, at = first[0].Length; s < sentences.Count; at += first[s++].Length)
        {
            int low = second.Length, high = 0;
            foreach (var p in parts)
            {
                if (at < p.A0 || at > p.A1) continue;
                var here = p.Same || at == p.A0 || at == p.A1 ? 0 : 1;
                int from = p.Same ? p.B0 + at - p.A0 : at == p.A0 && p.A0 < p.A1 ? p.B0 : p.B0 + here, to = p.Same ? from : at == p.A1 && p.A0 < p.A1 ? p.B1 : p.B1 - here;
                (low, high) = (Math.Min(low, Math.Max(p.B0, from)), Math.Max(high, Math.Min(p.B1, to)));
            }
            if (low > high) low = high;
            var cut = high;
            // The better text usually ends a sentence at the same place, give or take a word. No sentence loses all of its words that way.
            for (var d = 0; d <= 2; d++)
            {
                if (low - d > cuts[s - 1] && Ends(low - d)) { cut = low - d; break; }
                if (d < first[s].Length && Ends(high + d)) { cut = high + d; break; }
            }
            cuts[s] = Math.Clamp(cut, cuts[s - 1], second.Length);
        }
        bool Ends(int word) => word > 0 && word < second.Length && Segmenter.EndsSentence(second[word - 1]);
        int Place(int word) => word >= starts.Count ? better.Length : starts[word];
        return [.. sentences.Select((_, i) => better[Place(cuts[i])..Place(cuts[i + 1])].Trim())];
    }
}
