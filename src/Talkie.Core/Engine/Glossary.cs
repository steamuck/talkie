using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Talkie.Engine;

/// <summary>
/// Slang the translation models get wrong. The quality model receives matches as term hints; the fast model takes no
/// instructions, so the slang is replaced by plain wording in the same language before translation.
/// </summary>
public sealed class Glossary
{
    /// <param name="Key">The first word, folded. Without it in the text the pattern need not be tried.</param>
    sealed record Form(string Key, Lazy<Regex> Pattern, string? Plain);
    sealed record Entry(Dictionary<string, Form[]> Forms, Dictionary<string, string> Preferred);

    readonly List<Entry> _entries = [];

    /// <summary>Numbers from ten on, as they are said. Fewer are counted rather than measured: "three lives" are lives, "thirty lives" are health.</summary>
    static readonly Dictionary<string, string> Numbers = new()
    {
        ["en"] = @"(?:ten|fifteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|(?:a|one) hundred)(?:[\s-]+(?:one|two|three|four|five|six|seven|eight|nine))?",
        ["tr"] = @"(?:yüz\s+)?(?:on|yirmi|otuz|kırk|elli|altmış|yetmiş|seksen|doksan|yüz)(?:\s+(?:bir|iki|üç|dört|beş|altı|yedi|sekiz|dokuz))?",
        ["ru"] = @"(?:десять|пятнадцать|двадцать|тридцать|сорок|пятьдесят|шестьдесят|семьдесят|восемьдесят|девяносто|сто)(?:\s+(?:один|два|три|четыре|пять|шесть|семь|восемь|девять))?",
        ["uk"] = @"(?:десять|п['’]ятнадцять|двадцять|тридцять|сорок|п['’]ятдесят|шістдесят|сімдесят|вісімдесят|дев['’]яносто|сто)(?:\s+(?:один|два|три|чотири|п['’]ять|шість|сім|вісім|дев['’]ять))?",
        ["pl"] = @"(?:dziesięć|piętnaście|sto|(?:dwadzieścia|trzydzieści|czterdzieści|\p{L}+dziesiąt)(?:\s+(?:jeden|dwa|trzy|cztery|pięć|sześć|siedem|osiem|dziewięć))?)",
        ["de"] = @"\p{L}*(?:zehn|zwanzig|dreißig|vierzig|fünfzig|sechzig|siebzig|achtzig|neunzig|hundert)",
        ["fr"] = @"(?:dix|quinze|vingt|trente|quarante|cinquante|soixante|quatre-vingts?|cent)(?:-\p{L}+)*",
        ["es"] = @"(?:diez|quince|veinte|veinti\p{L}+|treinta|cuarenta|cincuenta|sesenta|setenta|ochenta|noventa|cien)(?:\s+y\s+\p{L}+)?",
        ["pt"] = @"(?:dez|quinze|vinte|trinta|quarenta|cinquenta|sessenta|setenta|oitenta|noventa|cem)(?:\s+e\s+\p{L}+)?",
        ["it"] = @"(?:dieci|quindici|cento|(?:vent|trent|quarant|cinquant|sessant|settant|ottant|novant)\p{L}+)",
        ["zh"] = "[一二三四五六七八九]?[十百][一二三四五六七八九十]*",
        ["ja"] = "[一二三四五六七八九]?[十百][一二三四五六七八九十]*",
        ["ko"] = "[일이삼사오육칠팔구]?[십백][일이삼사오육칠팔구십]*",
    };

    public static Glossary Load(string path)
    {
        var g = new Glossary();
        if (File.Exists(path)) g.Add(File.ReadAllText(path));
        return g;
    }

    /// <summary>
    /// JSON: [{ "tr": ["medkit*"], "en": [...], "ru": [...], "plain": { "tr": "..." } }]. A trailing * also matches
    /// suffixes, a leading ^ only the beginning of a phrase and a trailing $ only its end. "form=wording" gives one form a
    /// plain wording of its own, and # stands for a number from ten on in both. The first form of a language is the one that
    /// is preferred in translations into it; in parentheses it is nothing but that, because the word means too many other
    /// things to be looked for.
    /// </summary>
    /// <param name="first">Before what is there already, because the first form that fits decides.</param>
    public void Add(string json, bool first = false)
    {
        var entries = new List<Entry>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var plain = e.TryGetProperty("plain", out var p) ? p.EnumerateObject().ToDictionary(q => q.Name, q => q.Value.GetString()) : [];
            var entry = new Entry([], []);
            foreach (var l in e.EnumerateObject().Where(l => l.Value.ValueKind == JsonValueKind.Array))
            {
                var forms = l.Value.EnumerateArray().Select(f => (f.GetString() ?? "").Split('=', 2, StringSplitOptions.TrimEntries)).Where(f => Words(f[0]).Length > 0).ToArray();
                if (forms.Length == 0) continue;
                var code = l.Name;
                entry.Preferred[code] = Words(forms[0][0]);
                entry.Forms[code] = [.. forms.Where(f => f[0][0] != '(').Select(f => new Form(Fold(Words(f[0]).Split(' ', '\'').Select(w => w.Trim('#')).FirstOrDefault(w => w.Length > 0) ?? ""), new(() => ToPattern(f[0], code)), f is [_, { Length: > 0 }] ? f[1] : plain.GetValueOrDefault(code)))];
            }
            entries.Add(entry);
        }
        _entries.InsertRange(first ? 0 : _entries.Count, entries);
    }

    static string Words(string form) => form.TrimStart('^', '(').TrimEnd('$', ')').TrimEnd('*');

    /// <summary>Capital letters and the two Turkish i do not matter.</summary>
    static string Fold(string text) => text.Replace('İ', 'i').Replace('ı', 'i').ToLowerInvariant();

    static Regex ToPattern(string form, string language)
    {
        // Nothing marks where a word begins or ends in Chinese and Japanese.
        var unspaced = Languages.Unspaced(language);
        var edge = unspaced ? "(?!)" : @"[\p{L}\p{N}]";
        const string end = "[.!?…,;:。！？、，]";
        var body = Regex.Escape(Words(form)).Replace("\\ ", "\\s+").Replace("'", "['’]").Replace("i", "[iİ]").Replace("ı", "[ıI]");
        // Not in C#.
        body = Regex.Replace(body, unspaced ? @"\\#" : @"(?<!\p{L})\\#", _ => $@"(?<n>\d{{2,}}{(Numbers.TryGetValue(language, out var said) ? "|" + said : "")})");
        // "I'm" and "I am" are the same.
        if (language == "en") body = Regex.Replace(body, @"\['’\](m|re|s)\b", m => $@"(?:{m.Value}|\s+{(m.Groups[1].Value switch { "m" => "am", "re" => "are", _ => "is" })})");
        var before = form.StartsWith('^') ? $@"(?<=(?:^|{end})\s*)" : "";
        var after = form.EndsWith('$') ? $@"(?=\s*(?:$|{end}))" : "";
        var suffix = form.TrimEnd('$').EndsWith('*') ? @"[\p{L}'’]{0,6}" : "";
        return new Regex($"{before}(?<!{edge}){body}{suffix}(?!-?{edge}){after}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public List<(string From, string To)> Match(string text, string source, string target) => [.. Find(text, source, target).Select(f => (f.Place.Value, f.To))];

    List<(Match Place, string To)> Find(string text, string source, string target)
    {
        var found = new List<(Match Place, string To)>();
        var folded = Fold(text);
        foreach (var e in _entries)
        {
            if (!e.Forms.TryGetValue(source, out var forms) || !e.Preferred.TryGetValue(target, out var to)) continue;
            if (forms.Where(f => folded.Contains(f.Key)).Select(f => f.Pattern.Value.Match(text)).FirstOrDefault(m => m.Success) is not { } m) continue;
            // Of two that speak of the same words the longer one knows better.
            bool Same((Match Place, string To) o) => o.Place.Index < m.Index + m.Length && m.Index < o.Place.Index + o.Place.Length;
            if (found.Exists(o => Same(o) && o.Place.Length >= m.Length)) continue;
            found.RemoveAll(Same);
            found.Add((m, to));
            if (found.Count == 8) break;
        }
        return found;
    }

    /// <summary>What the quality model gets: slang with its terms, and in plain wording where there is no term in the target language.</summary>
    public (string Text, List<(string From, string To)> Terms) Explain(string text, string source, string target)
    {
        const char Held = '\uE000';
        var found = Find(text, source, target);
        foreach (var (place, i) in found.Select((f, i) => (f.Place, i)).OrderByDescending(f => f.Place.Index)) text = text[..place.Index] + (char)(Held + i) + text[(place.Index + place.Length)..];
        text = ToPlain(text, source, target);
        for (var i = 0; i < found.Count; i++) text = text.Replace(((char)(Held + i)).ToString(), found[i].Place.Value);
        return (text, [.. found.Select(f => (f.Place.Value, f.To))]);
    }

    /// <param name="except">Leaves alone what has a term in this language.</param>
    public string ToPlain(string text, string source, string? except = null)
    {
        var folded = Fold(text);
        foreach (var e in _entries)
        {
            if (!e.Forms.TryGetValue(source, out var forms) || except != null && e.Preferred.ContainsKey(except)) continue;
            foreach (var f in forms)
            {
                if (f.Plain is not { Length: > 0 } plain || !folded.Contains(f.Key)) continue;
                var better = f.Pattern.Value.Replace(text, m =>
                {
                    var to = char.IsUpper(m.Value[0]) ? char.ToUpper(plain[0], CultureInfo.GetCultureInfo(source)) + plain[1..] : plain;
                    return m.Groups["n"] is { Success: true } n ? to.Replace("#", n.Value) : to;
                });
                if (better != text) folded = Fold(text = better);
            }
        }
        return text;
    }
}
