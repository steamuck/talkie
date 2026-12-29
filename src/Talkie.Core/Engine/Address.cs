using System.Globalization;
using System.Text.RegularExpressions;

namespace Talkie.Engine;

/// <summary>
/// People who play or chat together do not address each other formally, yet translation models like to. A familiar greeting
/// in front of a sentence sets the tone; what is still formal in Turkish afterwards is put right by its grammar.
/// </summary>
static partial class Address
{
    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The same greeting in every language: the translator is told how it translated the first one.</summary>
    public static string? Greeting(string language) => language switch
    {
        "tr" => "Orada mısın dostum?", "en" => "Are you there, buddy?", "de" => "Bist du da, Kumpel?", "fr" => "T'es là, mon pote ?", "es" => "¿Estás ahí, amigo?",
        "pt" => "Você está aí, amigo?", "ru" => "Ты тут, дружище?", "uk" => "Ти тут, друже?", "it" => "Ci sei, amico?", "pl" => "Jesteś tam, stary?",
        "zh" => "你在吗，兄弟？", "ja" => "ねえ、いる？", "ko" => "야, 너 거기 있어?", _ => null,
    };

    /// <summary>Whether somebody speaks to several people, or politely. Then the translation may do so too.</summary>
    public static bool IsShared(string text, string language) => language switch
    {
        "tr" => TurkishShared().IsMatch(text), "en" => EnglishShared().IsMatch(text), "de" => GermanShared().IsMatch(text), "fr" => FrenchShared().IsMatch(text),
        "es" => SpanishShared().IsMatch(text), "pt" => PortugueseShared().IsMatch(text), "it" => ItalianShared().IsMatch(text), "ru" => RussianShared().IsMatch(text),
        "uk" => UkrainianShared().IsMatch(text), "pl" => PolishShared().IsMatch(text), "zh" => ChineseShared().IsMatch(text), "ja" => JapaneseShared().IsMatch(text),
        "ko" => KoreanShared().IsMatch(text), _ => true,
    };

    [GeneratedRegex(@"s[ıiuü]n[ıiuü]z|(?<=[aeıioöuü])(?<!\bde)(?<!yal)(?<!\bhe)(?<!\bge)n[ıiuü]z\b|\bsiz(i|e|de|den|in|inle|ler\w*)?\b|\b(beyler|millet|arkadaşlar|çocuklar|hocam)\b|\b\w+m[ae]y[ıi]n\b|\b\w+l[ae]y[ıi]n\b(?<!olayın)(?<!kolayın)(?<!alayın)(?<!\b(sabah|akşam|gece|öğ|kimi)leyin)", Loose)]
    private static partial Regex TurkishShared();
    [GeneratedRegex(@"\b(guys|you all|y'?all|everyone|everybody|both of you|you two|sir|ma'?am|folks|team)\b", Loose)]
    private static partial Regex EnglishShared();
    [GeneratedRegex(@"(?<=[\p{L},] )(Sie|Ihnen|Ihre?[nmrs]?)\b|\b(ihr|euch|eure?[nmrs]?|Leute)\b", RegexOptions.CultureInvariant)]
    private static partial Regex GermanShared();
    [GeneratedRegex(@"\b(vous|votre|vos|les gars)\b|\w[^\Wcnh]ez\b(?<!\bassez)", Loose)]
    private static partial Regex FrenchShared();
    [GeneratedRegex(@"\b(ustedes|usted|vosotr[oa]s|vuestr[oa]s?|chicos)\b|[aeé]is\b(?<!\bseis)", Loose)]
    private static partial Regex SpanishShared();
    [GeneratedRegex(@"\b(vocês|senhor\w*|senhora\w*|galera|pessoal)\b", Loose)]
    private static partial Regex PortugueseShared();
    [GeneratedRegex(@"\b(voi|vostr[oaie]|ragazzi)\b|\w[aei]te\b(?<!\b(par|art|est|not|ment|mort|dat|not|cart)[aei]?te)|(?<=\w )Lei\b", RegexOptions.CultureInvariant)]
    private static partial Regex ItalianShared();
    [GeneratedRegex(@"\b(вы|вас|вам|вами|ваш\w*|ребят\w*|пацаны|мужики)\b|\w(айте|яйте|уйте|ойте|ейте|аете|яете|уете|юете|ёте|ьте|(?<=[жшчщдтлрн])ите)(сь)?\b(?<!\bдавайте)(?<!\bсайте)", Loose)]
    private static partial Regex RussianShared();
    [GeneratedRegex(@"\b(ви|вас|вам|вами|ваш\w*|хлопці|друзі)\b|\w(йте|ьте|ете|єте)(ся|сь)?\b", Loose)]
    private static partial Regex UkrainianShared();
    [GeneratedRegex(@"\b(wy|was|wam|wami|wasz\w*|pan|pani|pana|panu|panią|państwo|chłopaki)\b|\w\wcie\b(?<!\b(życie|przecie|świecie|wreszcie|oczywiście|właściwie|szczęście|wejście|wyjście|przejście|zdjęcie|zajęcie))", Loose)]
    private static partial Regex PolishShared();
    [GeneratedRegex("您|你们|大家")] private static partial Regex ChineseShared();
    [GeneratedRegex("皆|みんな|たち|達|お前ら")] private static partial Regex JapaneseShared();
    [GeneratedRegex("여러분|너희|얘들아|님들")] private static partial Regex KoreanShared();

    [GeneratedRegex(@"\b(please|bitte|s'il (te|vous) pla[iî]t|por favor|per favore|per piacere|пожалуйста|плиз|будь ласка|proszę|lütfen|plz|pls)\b|请|拜托|お願い|ください|頼む|제발|부탁", Loose)]
    private static partial Regex Please();

    /// <summary>
    /// The model builds Turkish words from pieces that do not always fit together: "çantasıınız" for "çantanız", "içecekin" for
    /// "içeceğin". What can be put right here is what no Turkish word has: two of one vowel, a + ı, a hard ending that must be soft.
    /// </summary>
    public static string Repaired(string turkish)
    {
        turkish = Water().Replace(turkish, "$1uyun");
        turkish = Belonging().Replace(turkish, "n");
        turkish = Clause().Replace(turkish, "ğ");
        turkish = Twice().Replace(turkish, "$1$2");
        turkish = Vowels().Replace(turkish, "n");
        turkish = Hard().Replace(turkish, m => m.Value switch { "k" => "ğ", "ç" => "c", _ => "b" });
        turkish = Mine().Replace(turkish, "$1den");
        turkish = Front().Replace(turkish, "i");
        turkish = Brother().Replace(turkish, "ardeş");
        return Selfish().Replace(turkish, "i");
    }

    [GeneratedRegex(@"\b([Ss])uun", RegexOptions.CultureInvariant)]
    private static partial Regex Water();
    [GeneratedRegex(@"(?<=\b\w{2,}[ae])s(?:ıı|ii)n", RegexOptions.CultureInvariant)]
    private static partial Regex Belonging();
    [GeneratedRegex(@"(?<=\w\w[td]([ıiuü]))(?=\1n(?:da|de|dan|den|a|e|ı|i|u|ü)\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Clause();
    [GeneratedRegex(@"(?<=\w[^\W\d_aeıioöuüAEIİOÖUÜ])(?<!mevz)([ıuü])\1(?=[nğm])|(?<=\w\w)(ı)ı\b", RegexOptions.CultureInvariant)]
    private static partial Regex Twice();
    [GeneratedRegex(@"(?<=\w\wa)ın(?=(?:ız)?\b)|(?<=\w\we)in(?=iz\b)|(?<=\b\p{Ll}\w+e)(?<!\b(?:\w*prote|kafe|kode|kaze))in\b", RegexOptions.CultureInvariant)]
    private static partial Regex Vowels();
    [GeneratedRegex(@"(?<=\b\p{Ll}*[aeıioöuü]\p{Ll}*[aeıioöuü])(?:k(?<!\b(?:hukuk|ittifak|müttefik|merak|ahlak|bırak|topyek|velak|sitok|mahluk|buldok|tonik|canayak|erzak|emlak|evrak|idrak|infak|tetkik|imsak))|ç(?<!\b(?:vazgeç|birkaç|sandviç|kokoreç|hindiç))|p(?<=\b(?:kitap|çorap|hesap|dolap|cevap|mektup|şarap|sebep)))(?=[ıiuü]n(?:[ıiuü]z)?\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Hard();
    [GeneratedRegex(@"\b([BbSs]en|[Bb]iz|[Ss]iz)[ii][mn]den\b", RegexOptions.CultureInvariant)]
    private static partial Regex Mine();
    [GeneratedRegex(@"(?<=[eiöü][^\W\d_aeıioöuüâîû]*s)ı(?=n\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Front();
    [GeneratedRegex(@"(?<=\b[Kk])ardec(?=i)", RegexOptions.CultureInvariant)]
    private static partial Regex Brother();
    [GeneratedRegex(@"(?<=\b[Bb]enc)e(?=l)", RegexOptions.CultureInvariant)]
    private static partial Regex Selfish();

    /// <summary>Turns a Turkish translation that says "siz" to one person into one that says "sen".</summary>
    /// <param name="source">The original, which decides whether the politeness is meant.</param>
    public static string Familiar(string text, string source, string language)
    {
        if (!Please().IsMatch(source)) text = Capital(Request().Replace(text, ""));
        if (IsShared(source, language) || Several().IsMatch(text)) return text;
        text = Pronoun().Replace(text, m => Cased(m.Value, m.Value.ToLower(TurkishModel.Turkish) switch
        {
            "siz" => "sen", "sizi" => "seni", "size" => "sana", "sizde" => "sende", "sizden" => "senden", "sizin" => "senin", "sizinle" => "seninle", "sizinki" => "seninki", _ => "sence",
        }));
        text = Person().Replace(text, "s$1n");
        text = Owner().Replace(text, m => m.Groups[1].Value.ToLower(TurkishModel.Turkish) is var stem && (stem.EndsWith("de") || Kept.Contains(stem)) ? m.Value : m.Groups[1].Value + "n");
        text = Having().Replace(text, m => Things.Contains(m.Groups[1].Value.ToLower(TurkishModel.Turkish)) ? m.Groups[1].Value + "n" : m.Value);
        text = Forbidding().Replace(text, "$1");
        text = Orders().Replace(text, m => Cased(m.Value, Order(m.Value.ToLower(TurkishModel.Turkish))));
        text = Doubtful().Replace(text, m => Cased(m.Value, Order(m.Value.ToLower(TurkishModel.Turkish))));
        return Capital(text);
    }

    static string Capital(string text) => text.Length > 0 && char.IsLower(text[0]) ? char.ToUpper(text[0], TurkishModel.Turkish) + text[1..] : text;

    /// <summary>"We are sorry" ends like "your", and foreign verbs do so too. These are the words without that ending.</summary>
    static readonly HashSet<string> Kept =
    [
        "üzgü", "yorgu", "memnu", "emi", "insa", "yakı", "alışkı", "yoğu", "düşkü", "şaşkı", "zengi", "kızgı", "kırgı", "küskü", "dargı", "gergi", "yetişki", "çılgı", "hayra", "uzma",
        "düşma", "pişma", "uygu", "bitki", "susku", "bezgi", "kurba", "vejetarye", "müzisye", "öğretme", "maymu", "orga", "senkro", "iyo", "meka", "kolo", "homoje", "harmo", "galva", "huma",
    ];

    /// <summary>"Çantanın var mı?" is wrong, but "zamanın var mı?" and "annenin var mı?" are right. So it takes a list of things that end in a vowel.</summary>
    static readonly HashSet<string> Things =
    [
        "çanta", "maske", "vize", "fare", "makine", "kase", "radyo", "havlu", "enerji", "peçete", "para", "araba", "bomba", "tabanca", "kamera", "harita", "şifre", "parola", "batarya",
        "kahve", "masa", "oda", "kutu", "kapı", "şapka", "sigara", "sigorta", "klavye", "tencere", "tava", "şişe", "battaniye", "lamba", "tekne", "balta", "mermi", "yönlendirici", "proje",
        "hediye", "süre", "kule", "tarife", "gazete", "pizza", "kedi", "bisküvi", "kurabiye", "çare", "kopya", "video", "ayna", "süpürge", "fatura", "torba", "tahta", "iğne",
    ];

    static string Order(string word) => word switch
    {
        "gidin" => "git", "edin" => "et", _ => Regex.IsMatch(word, "[aeıioöuü]y[ıiuü]n$") ? word[..^3] : word[..^2],
    };

    static string Cased(string old, string text) => char.IsUpper(old[0]) ? char.ToUpper(text[0], TurkishModel.Turkish) + text[1..] : text;

    [GeneratedRegex(@"\b(sizler\w*|hepiniz\w*|[iİ]kiniz\w*|(hiç)?biriniz\w*|hanginiz\w*|üçünüz\w*|dördünüz\w*|kaçınız\w*|çoğunuz\w*|bazılarınız\w*|arkadaşlar\w*|çocuklar|beyler|millet|gençler)\b", Loose)]
    private static partial Regex Several();
    [GeneratedRegex(@"\bLütfen,? |,? lütfen(?=[.!?]?$)", Loose)]
    private static partial Regex Request();
    [GeneratedRegex(@"\bsiz(i|e|de|den|in|inle|inki|ce)?\b", Loose)]
    private static partial Regex Pronoun();
    [GeneratedRegex(@"s([ıiuü])n\1z", RegexOptions.CultureInvariant)]
    private static partial Regex Person();
    [GeneratedRegex(@"\b(\w{3,}?(?<=[aeıioöuü]))n[ıiuü]z(?!m|as)", RegexOptions.CultureInvariant)]
    private static partial Regex Owner();
    /// <summary>The model gives words that end in a vowel the ending of "silahın var mı?".</summary>
    [GeneratedRegex(@"\b(\w{2,}[aeıioöuü])n[ıiuü]n(?= (?:var|yok)(?: m[ıu]| değil|[.,!?]|$))", RegexOptions.CultureInvariant)]
    private static partial Regex Having();
    [GeneratedRegex(@"\b(\w+(?:m[ae]|l[ae])(?<!\b(?:[Oo]|[Aa]|[Kk]o|[Hh]a|[Kk]a|[Bb]a)la)(?<!\b(?:[Ss]abah|[Aa]kşam|[Gg]ece|[Öö]ğ|[Kk]imi)le))y[ıi]n\b", RegexOptions.CultureInvariant)]
    private static partial Regex Forbidding();
    [GeneratedRegex(@"\b(ver|ol|bırak|düşür|gid|ed|bak|yap|dur|sus|kapat|aç|çık|dön|koş|kaç|vur|anlat|getir|götür|geç|gir|konuş|gönder|unut|çevir|bitir|indir|değiştir|öldür|durdur|göster|kullan|otur|kalk|uyan|sil|dinlen|hazırlan|sakinleş|buyur|yaklaş|uzaklaş|çalış|öğren|düşün|inan|sık|aray|istey|oynay|okuy|yürüy|koruy|taşıy|tanıy|uyuy|ödey)[ıiuü]n\b", Loose)]
    private static partial Regex Orders();
    /// <summary>These are other words as well (sorun: problem, kesin: certain, kalın: thick), so only at the end of a sentence and where an order is meant.</summary>
    [GeneratedRegex(@"(?<=\b(bana|ona|onlara|bize) )(sor|güven)[ui]n(?=[.!,]|$)|(?<=(m[ae]y[ıi]|\b(şunu|bunu|onu|sesin[ıi]|ateşi)) )kesin(?=[.!,]|$)|(?<!\b(çok|daha|biraz|oldukça|fazla|kadar|gerçekten) )\bkalın(?=[.!,]|$)|(?<!\b(bir|güzel|yeni) )\bgelin(?=[.!,]|$)|(?<![dt][ae] )\bbulun(?=[.!,]|$)|(?<!([ae]|\bsıkı) )\btutun(?=[.!,]|$)|\b(deney|yaz|al|at|çek|çal|bas|sür)[ıiuü]n(?=[.!,]|$)", Loose)]
    private static partial Regex Doubtful();
}
