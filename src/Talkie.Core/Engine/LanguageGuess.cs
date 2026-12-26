using System.Collections.Frozen;

namespace Talkie.Engine;

/// <summary>Cheap text language guess used to pick the prompt of the speech model. Only answers when it is sure.</summary>
public static class LanguageGuess
{
    static readonly FrozenSet<string> Tr = Words("ve bir bu da de ne mi mı mu mü çok ama ben sen biz siz o şu var yok evet hayır tamam değil gibi için daha en ki ya abi kanka lan bak gel git şey ile kadar sonra önce nasıl neden niye nerede burada orada şimdi bana sana beni seni onu hadi peki olarak olan göre");
    static readonly FrozenSet<string> En = Words("the a an and is are was were be to of in on it i you he she we they that this what where when how why not no yes yeah do does did don't can can't will would have has had with for at my your his her our me him them just like so but or if get got go going gonna right let's let okay there here been from by as which who all some one said says think know want need see look come came take make made people man woman day night time thing things very good much many because then than only also even always never really sorry thanks thank please hello guys into over after before about too out off");

    static readonly FrozenSet<string> Ru = Words("не на что он как это но же ты мы по за от так вы бы из мне меня тебя его её их все всё да нет ну вот там тут где когда если или то есть был была были быть для до под при кто чем уже ещё еще только очень давай давайте сейчас просто можно надо нужно привет пока ладно блин короче спасибо один два три нас вас ему ей им этот эта эти тебе себя со во ко об потом хорошо они она почему куда тоже может буду будет");

    /// <summary>
    /// The Russian prompt spells out English speech in Cyrillic ("лоуд энд клир"). Such text contains no ordinary Russian
    /// words, so a longer passage without any deserves a second look.
    /// </summary>
    public static bool Doubtful(string text) =>
        Letters(text) >= 9 && text.Any(c => c is >= '\u0400' and <= '\u04FF') && !text.Split((char[])[' ', ',', '.', '?', '!', ';', ':', '…'], StringSplitOptions.RemoveEmptyEntries).Any(w => Ru.Contains(w.ToLowerInvariant()));

    public static int Letters(string text) => text.Count(char.IsLetter);

    static FrozenSet<string> Words(string s) => s.Split(' ').ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Splits what the shared Russian and English model wrote; digits and the like keep the language around them.</summary>
    public static string? Script(string text, string? around)
    {
        if (around is not ("ru" or "en" or null)) return around;
        int latin = 0, cyrillic = 0;
        foreach (var c in text) if (char.IsLetter(c)) { if (c is >= '\u0400' and <= '\u04FF') cyrillic++; else latin++; }
        return latin + cyrillic == 0 ? around : cyrillic >= latin ? "ru" : "en";
    }

    /// <summary>Best guess for a finished short remark such as "ok, coming": a slight lead is enough.</summary>
    public static string? Best(string text, IReadOnlyCollection<string> expected) => Detect(text, expected, 2, 1);

    public static string? Detect(string text, IReadOnlyCollection<string> expected) => Detect(text, expected, 5, 2);

    static string? Detect(string text, IReadOnlyCollection<string> expected, int minLetters, int minLead)
    {
        int latin = 0, cyr = 0, arab = 0, hangul = 0, kana = 0, han = 0, deva = 0, turkish = 0, ukrainian = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            switch (c)
            {
                case >= '\u0400' and <= '\u04FF': cyr++; if (c is 'і' or 'ї' or 'є' or 'ґ' or 'І' or 'Ї' or 'Є') ukrainian++; break;
                case >= '\u0600' and <= '\u06FF': arab++; break;
                case >= '\uAC00' and <= '\uD7A3': hangul++; break;
                case >= '\u3040' and <= '\u30FF': kana++; break;
                case >= '\u4E00' and <= '\u9FFF': han++; break;
                case >= '\u0900' and <= '\u097F': deva++; break;
                case <= '\u024F': latin++; if (c is 'ı' or 'İ' or 'ş' or 'Ş' or 'ğ' or 'Ğ' or 'ç' or 'Ç' or 'ö' or 'Ö' or 'ü' or 'Ü') turkish++; break;
            }
        }
        var letters = latin + cyr + arab + hangul + kana + han + deva;
        if (letters < minLetters) return null;
        string? Pick(string code) => expected.Contains(code) ? code : null;
        if (cyr * 10 > letters * 8)
        {
            if (expected.Contains("uk") && (ukrainian * 40 > cyr || !expected.Contains("ru"))) return "uk";
            return Pick("ru");
        }
        if (arab * 10 > letters * 8) return Pick("ar");
        if (hangul * 10 > letters * 8) return Pick("ko");
        if (kana > 0 && (kana + han) * 10 > letters * 8) return Pick("ja");
        if (han * 10 > letters * 8) return Pick("zh");
        if (deva * 10 > letters * 8) return Pick("hi");
        if (latin * 10 <= letters * 8) return null;

        var candidates = expected.Where(e => Languages.Find(e) is { Flores: var f } && f.EndsWith("Latn", StringComparison.Ordinal)).ToList();
        if (candidates.Count == 1) return candidates[0];
        int tr = turkish * 2, en = 0;
        foreach (var raw in text.Split((char[])[' ', ',', '.', '?', '!', ';', ':', '"', '…'], StringSplitOptions.RemoveEmptyEntries))
        {
            var w = raw.Replace('’', '\'').ToLowerInvariant();
            if (Tr.Contains(w)) tr += 2;
            if (En.Contains(w)) en += 2;
            if (w.Contains('w') || w.Contains('x') || w.Contains('q') || w.Contains("th") || w.Contains("sh") || w.Contains("oo") || w.Contains("ee") || w.EndsWith("ing")) en++;
            if (w.Length > 4 && (w.EndsWith("yor") || w.EndsWith("lar") || w.EndsWith("ler") || w.EndsWith("dim") || w.EndsWith("sin") || w.EndsWith("mak") || w.EndsWith("mek") || w.EndsWith("larda") || w.EndsWith("lerde"))) tr++;
        }
        if (!candidates.Contains("tr")) tr = 0;
        if (!candidates.Contains("en")) en = 0;
        // With further Latin-script languages expected, words shared between them would mislead this guess.
        var margin = candidates.Count > 2 ? minLead * 3 : minLead;
        if (tr >= en + margin) return "tr";
        if (en >= tr + margin) return "en";
        return null;
    }
}
