using System.Globalization;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;

namespace Talkie.Engine;

/// <summary>
/// Tells from its letters which language a text is in. The table holds how typical 32768 kinds of letter groups are for
/// each language; it was counted in 150,000 example sentences per language from Tatoeba (CC BY 2.0).
/// </summary>
sealed class TextLanguage
{
    static readonly string[] Known = ["en", "tr", "de", "fr", "es", "pt", "ru", "uk", "it", "pl"];
    const int Kinds = 32768;
    readonly float _scale;
    readonly sbyte[] _table;

    public TextLanguage(string file)
    {
        var bytes = File.ReadAllBytes(file);
        _scale = MemoryMarshal.Read<float>(bytes);
        _table = MemoryMarshal.Cast<byte, sbyte>(bytes.AsSpan(4)).ToArray();
    }

    /// <summary>How likely each of the languages is, as logarithms whose highest is 0. Languages in other letters get -99. Null for a text without letters.</summary>
    public float[]? Judge(string text, IReadOnlyList<string> languages)
    {
        int latin = 0, cyrillic = 0, hangul = 0, kana = 0, han = 0;
        foreach (var c in text)
            switch (c)
            {
                case >= '\u0400' and <= '\u04FF': cyrillic++; break;
                case >= '\uAC00' and <= '\uD7A3' or >= '\u1100' and <= '\u11FF': hangul++; break;
                case >= '\u3040' and <= '\u30FF': kana++; break;
                case >= '\u4E00' and <= '\u9FFF': han++; break;
                default: if (char.IsLetter(c)) latin++; break;
            }
        if (latin + cyrillic + hangul + kana + han == 0) return null;
        // One foreign name does not make a text foreign: a sign of Asian writing counts as three letters.
        var most = Math.Max(Math.Max(latin, cyrillic), Math.Max(hangul, kana + han) * 3);
        var result = new float[languages.Count];
        Array.Fill(result, -99);
        if (most == Math.Max(hangul, kana + han) * 3)
        {
            for (var i = 0; i < result.Length; i++)
                result[i] = (languages[i], hangul >= kana + han, kana > 0) switch { ("ko", true, _) or ("ja", false, true) or ("zh", false, false) => 0, ("ja", false, false) => -2, _ => -99 };
        }
        else
        {
            var sums = Sum(text);
            for (var i = 0; i < result.Length; i++)
                if (Array.IndexOf(Known, languages[i]) is var k and >= 0 && languages[i] is "ru" or "uk" == cyrillic > latin) result[i] = sums[Array.IndexOf(Known, languages[i])] * _scale;
        }
        var best = TensorPrimitives.Max(result);
        if (best <= -99) return null;
        for (var i = 0; i < result.Length; i++) if (result[i] > -99) result[i] -= best;
        return result;
    }

    int[] Sum(string text)
    {
        var sums = new int[Known.Length];
        void Add(ReadOnlySpan<char> group, bool word)
        {
            var x = 2166136261u;
            if (word) x = (x ^ '#') * 16777619;
            foreach (var c in group) x = (x ^ c) * 16777619;
            var row = (int)((x ^ x >> 15) % Kinds) * Known.Length;
            for (var i = 0; i < sums.Length; i++) sums[i] += _table[row + i];
        }
        Span<char> word = stackalloc char[66];
        word[0] = ' ';
        var n = 1;
        foreach (var raw in text.Replace("İ", "i").ToLower(CultureInfo.InvariantCulture) + " ")
        {
            var c = raw == '’' ? '\'' : raw;
            if (char.IsLetter(c) || c == '\'' || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) { if (n < 65) word[n++] = c; continue; }
            if (n == 1) continue;
            word[n++] = ' ';
            Add(word[..n], true);
            for (var size = 2; size <= 4; size++) for (var i = 0; i + size <= n; i++) Add(word.Slice(i, size), false);
            n = 1;
        }
        return sums;
    }
}
