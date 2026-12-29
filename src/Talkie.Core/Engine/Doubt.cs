using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Talkie.Engine;

/// <summary>The words of the free collections and what they are built of (tools/known.py). One wrong answer in 2000.</summary>
sealed class KnownWords
{
    const int Looks = 11, LongestEnding = 12;
    readonly byte[] _bits;
    readonly string _language, _letters;

    KnownWords(string language, byte[] bits) => (_language, _bits, _letters) = (language, bits, Letters(language));

    /// <summary>Nothing for languages where the translator hardly ever invents a word, and if the file is missing.</summary>
    public static KnownWords? Read(string file, string language)
    {
        if (!File.Exists(file)) return null;
        using var s = File.OpenRead(file);
        Span<byte> head = stackalloc byte[6];
        while (s.ReadAtLeast(head, 6, false) == 6)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(head[2..]);
            if (Encoding.ASCII.GetString(head[..2]) != language) { s.Seek(size, SeekOrigin.Current); continue; }
            var bits = new byte[size];
            s.ReadExactly(bits);
            return new(language, bits);
        }
        return null;
    }

    /// <param name="word">In small letters.</param>
    public bool Has(string word) => Contains(word);

    /// <summary>Is it built like other words? A known beginning with an ending that is usual behind its last two letters; in German also two words in one.</summary>
    public bool CouldBe(string word)
    {
        for (var i = 2; i < word.Length; i++)
        {
            string begin = word[..i], end = word[i..];
            if (end.Length <= LongestEnding && Contains(_language == "tr" ? begin : begin + "-") && Contains(begin[^2..] + "-" + end)) return true;
            if (_language == "de" && begin.Length > 2 && end.Length > 2 && Contains(begin) && (Contains(end) || end.Length > 3 && end[0] == 's' && Contains(end.AsSpan(1)))) return true;
        }
        return false;
    }

    bool Contains(ReadOnlySpan<char> key)
    {
        var h = 0xcbf29ce484222325;
        foreach (var b in MemoryMarshal.AsBytes(key)) h = (h ^ b) * 0x100000001b3;
        ulong first = (uint)h, step = h >> 32 | 1, size = (ulong)_bits.Length * 8;
        for (var i = 0ul; i < Looks; i++)
            if ((first + i * step) % size is var at && (_bits[at >> 3] >> (int)(at & 7) & 1) == 0) return false;
        return true;
    }

    /// <summary>All real words that are one letter away.</summary>
    /// <param name="word">Its first letter may be a capital, and stays one.</param>
    /// <param name="spelled">Only the same word in another spelling: "saatı" and "saati", "yatakın" and "yatağın".</param>
    public List<string> Like(string word, bool spelled)
    {
        var found = new List<string>();
        var capital = char.IsUpper(word[0]);
        word = Languages.Small(word, _language);
        Span<char> other = stackalloc char[word.Length + 1];
        if (_language == "tr")
            for (var i = 0; i < word.Length; i++)
            {
                word.CopyTo(other);
                if (Hard.IndexOf(word[i]) is >= 0 and var h) { other[i] = Soft[h]; Try(other[..^1]); }
                if (Soft.IndexOf(word[i]) is >= 0 and var s) { other[i] = Hard[s]; Try(other[..^1]); }
                if (Dark.Contains(word[i]) || Light.Contains(word[i]))
                {
                    other[i] = Turned(word[i]);
                    Try(other[..^1]);
                    // One wrong vowel makes those behind it wrong as well.
                    for (var j = i + 1; j < word.Length; j++) other[j] = Turned(word[j]);
                    Try(other[..^1]);
                }
            }
        if (spelled) return found;
        for (var i = 0; i <= word.Length; i++)
        {
            word.AsSpan(0, i).CopyTo(other);
            word.AsSpan(i).CopyTo(other[(i + 1)..]);
            foreach (var c in _letters) { other[i] = c; Try(other); }
            if (i == word.Length) break;
            foreach (var c in _letters) if (c != word[i]) { other[i] = c; word.AsSpan(i + 1).CopyTo(other[(i + 1)..]); Try(other[..^1]); }
            word.AsSpan(i + 1).CopyTo(other[i..]);
            Try(other[..^2]);
            if (i + 1 == word.Length || word[i] == word[i + 1]) continue;
            (other[i], other[i + 1]) = (word[i + 1], word[i]);
            word.AsSpan(i + 2).CopyTo(other[(i + 2)..]);
            Try(other[..^1]);
        }
        return found;

        void Try(ReadOnlySpan<char> x)
        {
            if (x.Length < 2 || !Contains(x)) return;
            var s = x.ToString();
            if (capital) s = (s[0] == 'i' && _language == "tr" ? 'İ' : char.ToUpperInvariant(s[0])) + s[1..];
            if (!found.Contains(s)) found.Add(s);
        }
    }

    const string Dark = "aıou", Light = "eiöü", Hard = "tkçpg", Soft = "dğcbğ";
    static char Turned(char c) => Dark.IndexOf(c) is >= 0 and var d ? Light[d] : Light.IndexOf(c) is >= 0 and var l ? Dark[l] : c;

    static string Letters(string language) => language switch
    {
        "tr" => "abcçdefgğhıijklmnoöprsştuüvyzâîû",
        "de" => "abcdefghijklmnopqrstuvwxyzäöüß",
        "es" => "abcdefghijklmnopqrstuvwxyzáéíñóúü",
        "it" => "abcdefghijklmnopqrstuvwxyzàèéìòù",
        "pl" => "aąbcćdeęfghijklłmnńoóprsśtuwyzźż",
        "ru" => "абвгдеёжзийклмнопрстуфхцчшщъыьэюя",
        _ => "",
    };
}

/// <summary>
/// Now and then the translator puts pieces together to a word that does not exist ("kalemı"). The right one is mostly a
/// letter away ("kalemi"), or another piece that was nearly as good leads to a real one. This goes back and tries them.
/// </summary>
/// <param name="original">What is translated. Its names are taken over as they are.</param>
/// <param name="near">How much worse than the chosen piece another one may be.</param>
/// <param name="like">The same for the first piece of a word that is only a letter away.</param>
/// <param name="room">Where the thoughts at the last places are kept.</param>
sealed class Doubt(KnownWords words, VoxTokenizer tokenizer, WordChoice choice, string language, string original, float near, float like, float[] room)
{
    const int Tries = 3, Longer = 3, Places = 12;
    /// <summary>How much memory it needs.</summary>
    public const int Room = Places * WordWeights.Width;
    readonly List<(int Place, int Piece, float Behind)> _others = [], _next = [];
    readonly float[] _scores = new float[Places];
    readonly string _original = Languages.Small(original, language);
    /// <summary>How the names of the original begin.</summary>
    readonly HashSet<string> _names = [.. original.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('.', ',', '!', '?', '"', '\'')).Where(w => w.Length > 2 && char.IsUpper(w[0])).Select(Sound)];
    /// <summary>The text with the word as it came first, while others are tried.</summary>
    List<int>? _first;
    int _begin, _stays = -1, _changed;

    enum Sort { Word, Possible, Impossible }

    /// <summary>What was chosen to come behind the text, and what else could have.</summary>
    public void Note(int place, int chosen, float score, ReadOnlySpan<float> thoughts)
    {
        foreach (var (piece, s) in choice.Near)
            if (piece != chosen && piece != FastTranslator.Eos && score - s <= near && !tokenizer.IsByte(piece)) _others.Add((place, piece, score - s));
        _scores[place % Places] = score;
        thoughts.CopyTo(Thoughts(place));
    }

    Span<float> Thoughts(int place) => room.AsSpan(place % Places * WordWeights.Width, WordWeights.Width);

    /// <summary>Whether the text ends with a word that does not exist, now that this piece is to follow. If so the text was changed: it has to be continued, and is new from the returned place on.</summary>
    public int? Change(List<int> text, int next)
    {
        if (_first != null && text.Count > _first.Count + Longer) return Other(text);
        if (next != FastTranslator.Eos && !tokenizer.Begins(next)) return null;
        var sort = text.Count == _begin || text.Count == _stays ? Sort.Word : Judge(text, _begin, text.Count);
        if (sort == Sort.Word) { Accept(text.Count); return null; }
        if (_first != null) return Other(text);
        _next.Clear();
        _next.AddRange(Alike(text, sort == Sort.Possible));
        if (sort == Sort.Impossible) _next.AddRange(_others.Where(o => o.Place < text.Count).OrderBy(o => o.Behind).Take(Tries));
        if (_next.Count == 0) { Accept(text.Count); return null; }
        (_first, _changed) = ([.. text], text.Count);
        return Other(text);
    }

    void Accept(int begin)
    {
        (_first, _begin, _stays) = (null, begin, -1);
        _others.RemoveAll(o => o.Place < begin);
    }

    int Other(List<int> text)
    {
        while (_next.Count > 0)
        {
            var (place, piece, _) = _next[0];
            _next.RemoveAt(0);
            // The word may also end earlier.
            var ends = tokenizer.Begins(piece) && place > _begin;
            if (ends && Judge(_first!, _begin, place) != Sort.Word) continue;
            Set(text, _first!.Take(place).Append(piece));
            _changed = Math.Min(_changed, place);
            if (ends) Accept(place);
            return _changed;
        }
        // No real word is near, so it was meant like this.
        Set(text, _first!);
        (_first, _stays) = (null, text.Count);
        return Math.Min(_changed, text.Count - 1);
    }

    void Set(List<int> text, IEnumerable<int> pieces)
    {
        int[] all = [.. pieces];
        text.Clear();
        text.AddRange(all);
        _others.RemoveAll(o => o.Place >= text.Count);
    }

    /// <summary>Real words a letter away: where and with which piece they part from the last word of the text.</summary>
    List<(int Place, int Piece, float Behind)> Alike(List<int> text, bool spelled)
    {
        var found = new List<(int Place, int Piece, float Behind)>();
        if (text.Count - _begin > Places) return found;
        var written = tokenizer.Decode(text.GetRange(_begin, text.Count - _begin));
        var before = written.TakeWhile(c => !char.IsLetter(c)).Count();
        foreach (var word in words.Like(new string([.. written.Skip(before).TakeWhile(char.IsLetter)]), spelled))
        {
            var pieces = tokenizer.Encode(written[..before] + word);
            var same = 0;
            while (same < pieces.Count && _begin + same < text.Count && pieces[same] == text[_begin + same]) same++;
            if (same == pieces.Count || _begin + same == text.Count) continue;
            var behind = _scores[(_begin + same) % Places] - choice.Judge(pieces[same], Thoughts(_begin + same));
            if (behind <= like && !found.Exists(f => f.Place == _begin + same && f.Piece == pieces[same])) found.Add((_begin + same, pieces[same], behind));
        }
        return [.. found.OrderBy(f => f.Behind).Take(Tries)];
    }

    Sort Judge(List<int> text, int from, int to)
    {
        var word = tokenizer.Decode(text.GetRange(from, to - from)).AsSpan();
        while (word.Length > 0 && !char.IsLetter(word[0])) word = word[1..];
        while (word.Length > 0 && !char.IsLetter(word[^1])) word = word[..^1];
        if (word.Length < 2) return Sort.Word;
        foreach (var c in word) if (!char.IsLetter(c)) return Sort.Word;
        // Names and abbreviations; German writes every noun like that. What is tried must be a word that is known, though.
        if (_first == null && (char.IsUpper(word[1]) || char.IsUpper(word[0]) && (language != "de" && !IsStart(text, from) || _names.Contains(Sound(word.ToString()))))) return Sort.Word;
        var small = Languages.Small(word.ToString(), language);
        return words.Has(small) || _original.Contains(small) || IsBuiltOn(small) ? Sort.Word : words.CouldBe(small) ? Sort.Possible : Sort.Impossible;
    }

    /// <summary>A name of the original with an ending.</summary>
    bool IsBuiltOn(string word)
    {
        foreach (var part in _original.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (part.Trim('.', ',', '!', '?', '"', '\'') is { Length: > 3 } p && word.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The first letter and the next two consonants, roughly, as they would be in most languages: Серёга and Seryoga are the same.</summary>
    internal static string Sound(string name)
    {
        var sound = new StringBuilder();
        foreach (var c in name.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            var s = c switch
            {
                >= 'а' and <= 'я' => "abvgdejziiklmnoprstufhccss-i-eii"[c - 'а'],
                'і' or 'ї' or 'ı' or 'y' => 'i', 'є' => 'e', 'ґ' => 'g', 'w' => 'v', 'q' => 'k', 'ł' => 'l', 'ß' => 's',
                >= 'a' and <= 'z' => c,
                _ => '-',
            };
            if (s == '-' || sound.Length > 0 && ("aeiou".Contains(s) || s == sound[^1])) continue;
            sound.Append(s);
            if (sound.Length == 3) break;
        }
        return sound.ToString();
    }

    bool IsStart(List<int> text, int from)
    {
        var before = tokenizer.Decode(text.Take(from)).AsSpan().TrimEnd();
        return before.Length == 0 || ".!?…:\"“„«¿¡-–—".Contains(before[^1]);
    }
}
