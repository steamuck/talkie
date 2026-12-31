using System.IO.Pipes;
using Talkie.Engine;
using Talkie.Ipc;
using Talkie.Models;
using Talkie.Native;

namespace Talkie.Tests;

public class SegmenterTests
{
    [Theory]
    [InlineData("Осторожно, их двое", 0)]                                  // still open
    [InlineData("I have to go now.", 0)]                                   // nothing follows yet
    [InlineData("I have to go now. See you", 17)]
    [InlineData("Yes. We go north now", 0)]                                // too short to stand alone
    [InlineData("We met Dr. Smith there and", 0)]                          // abbreviation
    [InlineData("O ev 3.5 kilometre uzakta kaldı", 0)]                     // decimal number
    [InlineData("我现在过来了。你在哪里", 7)]                                   // no space behind a Chinese full stop
    [InlineData("好。我们走吧", 0)]
    [InlineData("今そっちに行くよ!どこ", 9)]
    public void Cuts_only_after_finished_sentences(string text, int cut) => Assert.Equal(cut, Segmenter.NextCut(text));

    [Fact]
    public void A_speech_without_punctuation_is_cut_eventually()
    {
        var text = string.Join(' ', Enumerable.Repeat("kelime", 60));
        Assert.InRange(Segmenter.NextCut(text), 100, 220);
    }

    [Theory]
    [InlineData("kuzeye mi gidi", "kuzeye mi gidiyoruz", "kuzeye mi")]
    [InlineData("kuzeye mi", "kuzeye mi gidiyoruz", "kuzeye mi")]
    [InlineData("Evet", "Hayır", "")]
    [InlineData("Evet", "", "")]
    [InlineData("", "Evet", "")]
    [InlineData("我们去", "我们去北边", "我们去")]
    [InlineData("今行く", "今行かない", "今行")]
    public void Only_whole_common_words_are_stable(string before, string now, string stable) => Assert.Equal(stable, now[..Segmenter.StablePrefix(before, now)].TrimEnd());

    [Theory]
    [InlineData("ben şimdi gel", "ben şimdi")]
    [InlineData("我们现在去北边", "我们现在去")]
    public void The_word_being_spelled_is_held_back(string text, string sure) => Assert.Equal(sure, Segmenter.WithoutLastWord(text));
}

public class TextLanguageTests
{
    internal static readonly TextLanguage Letters = new(Path.Combine(AppContext.BaseDirectory, "languages.bin"));
    static readonly string[] All = [.. Languages.All.Select(l => l.Code)];

    [Theory]
    [InlineData("Прикрой меня, я обойду справа", "ru")]
    [InlineData("Почекай, я зараз прийду", "uk")]
    [InlineData("ben şimdi geliyorum", "tr")]
    [InlineData("arkadan geliyor", "tr")]
    [InlineData("hold on, I hear footsteps", "en")]
    [InlineData("warte mal kurz, ich komme gleich", "de")]
    [InlineData("attends, je reviens tout de suite", "fr")]
    [InlineData("espera, ahora mismo vuelvo", "es")]
    [InlineData("espera aí, já estou voltando", "pt")]
    [InlineData("aspetta, torno subito", "it")]
    [InlineData("poczekaj chwilę, zaraz wracam", "pl")]
    [InlineData("等一下，我马上回来", "zh")]
    [InlineData("ちょっと待って、すぐ戻る", "ja")]
    [InlineData("잠깐만, 금방 올게", "ko")]
    public void Everyday_words_give_the_language_away(string text, string language)
    {
        var l = Letters.Judge(text, All)!;
        Assert.Equal(language, All[Array.IndexOf(l, l.Max())]);
    }

    [Fact]
    public void A_foreign_name_does_not_change_the_script() => Assert.True(Letters.Judge("Discord упал, перезайди", ["ru", "en"]) is [0, -99]);

    [Theory]
    [InlineData("")]
    [InlineData("25, 30.")]
    public void Without_letters_there_is_no_answer(string text) => Assert.Null(Letters.Judge(text, All));
}

public class WordsTests
{
    [Theory]
    [InlineData("Arkadan geliyor dikkat et", "Arkanda biri var, dikkat et.", "Arkanda biri var, dikkat et.")]
    [InlineData("Arkadan geliyor.|Dikkat et hemen", "Arkadan geliyorlar. Dikkat et, hemen!", "Arkadan geliyorlar.|Dikkat et, hemen!")]
    [InlineData("Ich komme gleich|Warte auf mich", "Ich komme gleich, warte auf mich.", "Ich komme gleich,|warte auf mich.")]
    [InlineData("我们走吧。|去北边", "我们现在走吧。去北边吗？", "我们现在走吧。|去北边吗？")]
    [InlineData("one two three|four five six|seven eight", "One two. Three four five six. Seven eight.", "One two.|Three four five six.|Seven eight.")]
    public void Better_words_go_where_the_first_ones_were(string sentences, string better, string expected) => Assert.Equal(expected.Split('|'), Words.Distribute(sentences.Split('|'), better));

    [Fact]
    public void Nothing_is_lost_or_doubled()
    {
        var parts = Words.Distribute(["Bir iki üç dört", "beş altı yedi", "sekiz"], "Bir ki üç dört beş altı. Yedi sekiz dokuz on");
        Assert.Equal("Bir ki üç dört beş altı. Yedi sekiz dokuz on", string.Join(' ', parts));
    }
}

public class ContestTests
{
    /// <summary>A model that writes one more word every quarter of a second and is always equally sure of itself.</summary>
    sealed class Actor(string words, float sure, float last = 0) : ISpeechStream
    {
        readonly string[] _words = words.Split(' ');
        int _samples, _told = -1;
        bool _end;
        public void Push(ReadOnlySpan<float> samples) => _samples += samples.Length;
        public void Pause() { }
        public void Finish(bool silent = false) => _end = true;
        public AsrResult? Next()
        {
            var n = _end ? _words.Length : Math.Clamp((_samples - 8000) / 4000, 0, _words.Length);
            if (n == _told && !_end || _told == 99) return null;
            _told = _end ? 99 : n;
            return new(string.Join(' ', _words[..n]), _end, null, 0, n == 0 ? LiveEar.Nothing : _end && last < 0 ? last : sure);
        }
        public void Dispose() { }
    }

    static List<AsrResult> Run(double seconds, string? usual, params (string[] Languages, string Words, float Sure, bool Light)[] actors)
    {
        var contest = new Contest([.. actors.Select(a => new Rival(a.Languages, () => new Actor(a.Words, a.Sure), 5, 10, -.9f, a.Light))], null, TextLanguageTests.Letters, usual);
        var results = new List<AsrResult>();
        for (var t = 0.0; t < seconds + .5; t += .032) { contest.Push(new float[512]); while (contest.Next() is { } r) results.Add(r); }
        contest.Finish();
        while (contest.Next() is { } r) results.Add(r);
        return results;
    }

    static readonly (string[], string, float, bool) Turkish = (["tr"], "şimdi oraya geliyorum bekle beni orada", -.2f, true), Mumbling = (["tr"], "holdun ayhir futsteps bihaynd as", -1f, true),
        English = (["ru", "en"], "hold on I hear footsteps behind us", -.15f, false), Noise = (["ru", "en"], "шимди ораё гелиё рум", -.8f, false);

    [Fact]
    public void The_surer_model_wins_and_its_text_names_the_language()
    {
        Assert.All(Run(3, null, Mumbling, English), r => Assert.Equal("en", r.Language));
        Assert.All(Run(3, null, Turkish, Noise), r => Assert.Equal("tr", r.Language));
    }

    [Fact]
    public void Nothing_is_shown_before_the_language_is_clear() => Assert.All(Run(3, null, (["tr"], Mumbling.Item2, -.55f, true), (["ru", "en"], English.Item2, -.45f, false)).SkipLast(1), r => Assert.True(r.Text.Split(' ').Length > 3));

    [Fact]
    public void A_known_speaker_is_believed_at_once()
    {
        int First(string? usual) => Run(3, usual, Turkish, Noise)[0].Text.Split(' ').Length;
        Assert.True(First("tr") < First(null));
    }

    [Fact]
    public void Somebody_who_changes_the_language_is_followed() => Assert.Equal("en", Run(3, "tr", Mumbling, English)[^1].Language);

    [Fact]
    public void A_word_or_two_are_in_the_usual_language_even_if_they_sound_a_little_more_like_another_one()
    {
        // Longer speech is judged as it sounds, and so is a word of somebody whose language is only a guess.
        string? Last(double seconds, bool known)
        {
            var contest = new Contest([new Rival(["tr"], () => new Actor("onu buldum", -.6f), 5, 10, -.9f, true), new Rival(["de"], () => new Actor("ein und Baum", -.1f), 5, 10, -.9f, true)], null, TextLanguageTests.Letters, "tr", known);
            for (var t = 0.0; t < seconds + .5; t += .032) contest.Push(new float[512]);
            contest.Finish();
            AsrResult last = default;
            while (contest.Next() is { } r) last = r;
            return last.Language;
        }
        Assert.Equal("tr", Last(.8, true));
        Assert.Equal("de", Last(.8, false));
        Assert.Equal("de", Last(2.5, true));
    }

    [Fact]
    public void A_name_that_is_found_later_brings_its_language()
    {
        string? Last(string? later)
        {
            var contest = new Contest([new Rival(["tr"], () => new Actor("onu buldum", -.4f), 5, 10, -.9f, true), new Rival(["de"], () => new Actor("ein und Baum", -.35f), 5, 10, -.9f, true)], null, TextLanguageTests.Letters, null);
            AsrResult last = default;
            for (var t = 0.0; t < 1.6; t += .032) { if (t is > .8 and < .84) contest.Expect(later); contest.Push(new float[512]); while (contest.Next() is { } r) last = r; }
            contest.Finish();
            while (contest.Next() is { } r) last = r;
            return last.Language;
        }
        Assert.Equal("de", Last(null));
        Assert.Equal("tr", Last("tr"));
    }

    [Fact]
    public void Clear_words_stay_when_the_last_hearing_fails()
    {
        var contest = new Contest([new Rival(["tr"], () => new Actor("a b c d e f g h i j k l", -1.2f), 5, 10, -.9f, true), new Rival(["en"], () => new Actor("hold on I hear footsteps behind us right now", -.15f, -1.6f), 5, 10, -.9f, false)], null, TextLanguageTests.Letters, "en");
        AsrResult last = default;
        for (var t = 0.0; t < 1.4; t += .032) { contest.Push(new float[512]); while (contest.Next() is { } r) last = r; }
        Assert.Equal("hold on I", last.Text);
        contest.Finish();
        Assert.Equal(last with { IsFinal = true, Fixed = last.Text.Length }, contest.Next());
        Assert.Null(contest.Next());
    }

    [Fact]
    public void Nonsense_is_not_written() => Assert.Equal("", Run(.6, null, Mumbling, (["ru", "en"], "шимди", -1.2f, false))[^1].Text);
}

public class DraftTests
{
    [Fact]
    public void Begins_at_the_beginning_and_goes_on_where_the_new_text_agrees()
    {
        var d = new Draft([10, 11, 12, 13, 14, 15]);
        Assert.Equal([10, 11, 12, 13], d.Next([]));
        Assert.Equal([14, 15], d.Next([10, 11, 12, 13]));
        Assert.Empty(d.Next([10, 11, 12, 13, 14, 15]));
    }

    [Fact]
    public void Finds_its_way_back_after_a_changed_an_added_and_a_missing_word()
    {
        // 11 became 99: nothing to go by until 12 comes, and then little is certain.
        Assert.Empty(new Draft([10, 11, 12, 13, 14]).Next([10, 99]));
        Assert.Equal([13], new Draft([10, 11, 12, 13, 14]).Next([10, 99, 12]));
        // 12 13 follow each other again: more is certain.
        Assert.Equal([14, 15], new Draft([10, 11, 12, 13, 14, 15, 16]).Next([10, 99, 12, 13]));
        // 11 was left out.
        Assert.Equal([13], new Draft([10, 11, 12, 13, 14]).Next([10, 12]));
    }

    [Fact]
    public void Takes_the_nearest_of_several_equal_places()
    {
        var d = new Draft([5, 1, 6, 1, 7, 1, 8]);
        d.Next([5, 1, 6]);
        Assert.Equal([7], d.Next([5, 9, 1]));
    }

    [Fact]
    public void Without_a_draft_nothing_is_guessed() => Assert.Empty(new Draft([]).Next([1]));
}

public class WordListsTests
{
    [Fact]
    public void Every_language_has_its_words()
    {
        foreach (var l in Languages.All)
        {
            var words = WordLists.Read(Path.Combine(AppContext.BaseDirectory, "words.bin"), l.Code);
            Assert.Equal(1, words[0]); // the end of a sentence
            Assert.InRange(words.Length, 10_000, 40_000);
            Assert.Equal(words.Order(), words);
        }
    }
}

public class KnownWordsTests
{
    static KnownWords Words(string language) => KnownWords.Read(Path.Combine(AppContext.BaseDirectory, "known.bin"), language)!;

    [Theory]
    [InlineData("tr", "kalemi", "kalemı")]
    [InlineData("tr", "istediğin", "sistediğin")]
    [InlineData("ru", "остановись", "остановися")]
    [InlineData("de", "eisen", "zoghür")]
    [InlineData("pl", "krok", "stepę")]
    [InlineData("es", "cálmate", "calúate")]
    [InlineData("it", "zucchero", "saccheare")]
    public void Real_words_are_told_from_invented_ones(string language, string real, string invented)
    {
        Assert.True(Words(language).Has(real));
        Assert.False(Words(language).Has(invented));
        Assert.False(Words(language).CouldBe(invented));
    }

    [Theory]
    [InlineData("tr", "beklememiştik")]
    [InlineData("tr", "sevindiklerini")]
    [InlineData("de", "haustürschlüssel")]
    [InlineData("ru", "перезвонишь")]
    public void Rare_words_are_not_taken_for_invented_ones(string language, string word) => Assert.True(Words(language).Has(word) || Words(language).CouldBe(word));

    [Theory]
    [InlineData("Dünki", "Dünkü", false)]
    [InlineData("hepisini", "hepsini", false)]
    [InlineData("mercalar", "mercanlar", false)]
    [InlineData("sistediğin", "istediğin", false)]
    [InlineData("saatı", "saati", true)]
    [InlineData("yatakın", "yatağın", true)]
    [InlineData("kazakı", "kazağı", true)]
    [InlineData("kalemını", "kalemini", true)]
    [InlineData("Ilgınç", "İlginç", true)]
    public void Real_words_a_letter_away_are_found(string invented, string real, bool spelled) => Assert.Contains(real, Words("tr").Like(invented, spelled));

    [Fact]
    public void Another_word_is_not_another_spelling() => Assert.DoesNotContain("giydin", Words("tr").Like("yiydin", true));

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("fr")]
    public void Where_no_words_are_invented_there_is_no_list(string language) => Assert.Null(Words(language));

    [Fact]
    public void Without_the_file_nothing_is_doubted() => Assert.Null(KnownWords.Read("nowhere.bin", "tr"));

    [Theory]
    [InlineData("Серёга", "Seryoga", true)]
    [InlineData("Tomasz", "Tomash", true)]
    [InlineData("Владимир", "Vladimir", true)]
    [InlineData("Юля", "Yulia", true)]
    [InlineData("Мосты", "Köprüler", false)]
    public void Names_sound_alike_in_all_languages(string original, string translated, bool same) => Assert.Equal(same, Doubt.Sound(original) == Doubt.Sound(translated));
}

public class PolishTests
{
    [Theory]
    [InlineData("Сказал Пугачёв.", "ru", "dedi Pugachev.", "Pugachev said.", "tr", false)]
    [InlineData("Забыл Панкрат под кроватью домкрат.", "ru", "Pankrat yatağın altında krikoyu unuttu.", "Pankrat yatağın altında домкрат unuttu.", "tr", false)]
    [InlineData("Это просто просьба.", "ru", "Bu sadece bir istektir.", "Bu sadece bir rica.", "tr", true)]
    [InlineData("Discord çöktü galiba", "tr", "Похоже, Discord упал.", "Кажется, Discord упал.", "ru", true)]
    [InlineData("Krikoyu yatağın altında unuttum", "tr", "Я забыл домкрат под кроватью.", "Я забыл krikoyu под кроватью.", "ru", false)]
    [InlineData("Gel buraya", "tr", "Иди сюда.", "Come сюда.", "ru", false)]
    [InlineData("Ich bin gleich wieder da", "de", "Birazdan döneceğim.", "I'll be right back in a moment.", "tr", false)]
    [InlineData("马上回来", "zh", "Hemen dönüyorum.", "Hemen geri geliyorum.", "tr", true)]
    public void Leftovers_of_other_languages_are_refused(string source, string language, string draft, string result, string target, bool good) =>
        Assert.Equal(good, EngineCore.Trustworthy(source, language, draft, result, target, TextLanguageTests.Letters));
}

public class GlossaryTests
{
    static readonly Glossary Real = Glossary.Load(Path.Combine(AppContext.BaseDirectory, "glossary.json"));

    [Fact]
    public void Slang_reaches_the_rewriter_as_a_term() => Assert.Contains(Real.Match("Got one! Push him now", "en", "tr"), t => t.To == "birini indirdim");

    [Fact]
    public void Plain_wording_keeps_the_capital_letter() => Assert.StartsWith("I killed one", Real.ToPlain("Got one! Push him now", "en"));

    [Fact]
    public void Parts_of_words_do_not_match()
    {
        var g = new Glossary();
        g.Add("""[{ "tr": ["can"], "en": ["health"] }]""");
        Assert.Empty(g.Match("candan bir arkadaş", "tr", "en"));
        Assert.Single(g.Match("can lazım", "tr", "en"));
    }

    [Theory]
    [InlineData("tr", "can bas=beni iyileştir", "Kanka can bas!", "Kanka beni iyileştir!")]
    [InlineData("tr", "loot*=ganimet", "Lootları topla", "Ganimet topla")]
    [InlineData("tr", "eğil$=başını eğ", "Dikkat, eğil!", "Dikkat, başını eğ!")]
    [InlineData("tr", "eğil$=başını eğ", "Eğil de al", "Eğil de al")]
    [InlineData("ru", "^забей=не переживай", "Да забей, забей на это", "Да забей, не переживай на это")]
    [InlineData("fr", "t'inquiète=ne t'inquiète pas", "Vas-y, t’inquiète.", "Vas-y, ne t'inquiète pas.")]
    [InlineData("ru", "катку=игру", "Ещё одну катку-то?", "Ещё одну катку-то?")]
    [InlineData("tr", "# canı kaldı=# HP'si kaldı", "Yirmi beş canı kaldı, 30 canı kaldı.", "Yirmi beş HP'si kaldı, 30 HP'si kaldı.")]
    [InlineData("tr", "# canı kaldı=# HP'si kaldı", "İki canı kaldı", "İki canı kaldı")]
    [InlineData("tr", "C#=programlama dili", "C# öğreniyorum", "Programlama dili öğreniyorum")]
    [InlineData("it", "# di vita=# HP", "Gli restano ventitré di vita", "Gli restano ventitré HP")]
    [InlineData("zh", "#血=#HP", "他只剩二十五血了", "他只剩二十五HP了")]
    [InlineData("ko", "피 #=HP #", "쟤 피 이십 남았어", "쟤 HP 이십 남았어")]
    [InlineData("de", "(greif an)", "Greif an!", "Greif an!")]
    [InlineData("zh", "没子弹=没有子弹", "我没子弹了。", "我没有子弹了。")]
    [InlineData("zh", "^靠$=天啊", "这座桥不牢靠。", "这座桥不牢靠。")]
    [InlineData("zh", "^靠$=天啊", "靠！", "天啊！")]
    public void Every_form_is_looked_for_where_it_belongs(string language, string form, string text, string expected)
    {
        var g = new Glossary();
        g.Add($$"""[{ "{{language}}": ["{{form}}"], "en": ["x"] }]""");
        Assert.Equal(expected, g.ToPlain(text, language));
    }

    [Theory]
    [InlineData("I'm one shot=I'm almost dead", "Careful, I am one shot!", "Careful, I'm almost dead!")]
    [InlineData("they're rushing$=they're attacking", "They’re rushing!", "They're attacking!")]
    [InlineData("he's low$=his HP is low", "This low", "This low")]
    public void Short_and_long_forms_are_the_same(string form, string text, string expected)
    {
        var g = new Glossary();
        g.Add($$"""[{ "en": ["{{form}}"] }]""");
        Assert.Equal(expected, g.ToPlain(text, "en"));
    }

    [Fact]
    public void Own_words_come_first_and_blank_ones_do_no_harm()
    {
        var g = new Glossary();
        g.Add("""[{ "tr": ["moruk=dostum"], "en": ["mate"] }]""");
        g.Add("""[{ "tr": ["moruk = kardeşim", "", "^", "x="], "en": [""], "ru": [] }]""", true);
        Assert.Equal("Naber kardeşim x", g.ToPlain("Naber moruk x", "tr"));
        Assert.Equal([("moruk", "mate")], g.Match("Naber moruk", "tr", "en"));
    }

    [Fact]
    public void A_word_in_parentheses_is_preferred_but_never_looked_for()
    {
        var g = new Glossary();
        g.Add("""[{ "en": ["(push him)", "^push$"], "tr": ["(saldır)"] }]""");
        Assert.Empty(g.Match("Don't push him around", "en", "tr"));
        Assert.Equal([("Push", "saldır")], g.Match("Push!", "en", "tr"));
        Assert.Empty(g.Match("Saldır!", "tr", "en"));
    }

    [Fact]
    public void The_rewriter_gets_one_term_for_the_same_words_and_plain_wording_where_there_is_none()
    {
        var g = new Glossary();
        g.Add("""[{ "tr": ["tek mermilik"], "en": ["one shot"] }, { "tr": ["tek mermilik canım var"], "en": ["I'm one shot"] }, { "tr": ["# canı kaldı=# HP'si kaldı", "canı=HP'si"] }, { "tr": ["(kaç)", "bas git=kaç"], "en": ["run"] }]""");
        var (text, terms) = g.Explain("Tek mermilik canım var, onun yirmi canı kaldı, canı az, bas git!", "tr", "en");
        Assert.Equal("Tek mermilik canım var, onun yirmi HP'si kaldı, HP'si az, bas git!", text);
        Assert.Equal([("Tek mermilik canım var", "I'm one shot"), ("bas git", "run")], terms);
        Assert.Equal("Tek mermilik canım var, onun yirmi HP'si kaldı, HP'si az, kaç!", g.Explain("Tek mermilik canım var, onun yirmi canı kaldı, canı az, bas git!", "tr", "de").Text);
    }

    [Theory]
    [InlineData("Sorun yok, midem ağrıyor. Bugün hava çok güzel.", "tr")]
    [InlineData("My back is killing me, and I'm not so good at pushing doors.", "en")]
    [InlineData("Я упал и сломал руку, а МИД молчит.", "ru")]
    [InlineData("Ich habe keinen Plan. Das Wasser läuft.", "de")]
    [InlineData("我认为这座桥不牢靠，请帮我打包。", "zh")]
    [InlineData("明日の朝、七時に起こしてください。", "ja")]
    [InlineData("Er hat zwanzig Leben gerettet. Wir werden kein Jahrhundert leben.", "de")]
    [InlineData("Canım sıkıldı, ne kadar canın sıkkın? Üç canı kaldı.", "tr")]
    [InlineData("Vivió veinte años de vida feliz.", "es")]
    public void Ordinary_sentences_stay_as_they_are(string text, string language) => Assert.Equal(text, Real.ToPlain(text, language));
}

public class HardwareTests
{
    const long GB = 1L << 30;
    static readonly EngineSettings Base = new() { Root = "x" };
    static GpuDevice Card(double total, double free, bool discrete = true) => new(0, "kart", discrete, (long)(free * GB), (long)(total * GB));

    [Theory]
    [InlineData(4, 8, 0, PowerLevel.Light)]
    [InlineData(8, 8, 2, PowerLevel.Balanced)]
    [InlineData(12, 16, 6, PowerLevel.High)]
    [InlineData(16, 32, 12, PowerLevel.Max)]
    [InlineData(16, 32, 6, PowerLevel.High)]
    public void The_computer_decides_the_level(int threads, int memory, int card, PowerLevel level) => Assert.Equal(level, Hardware.Suggest(threads, memory * GB, card * GB));

    [Theory]
    [InlineData(PowerLevel.High, 6, true, true)]
    [InlineData(PowerLevel.High, 4, true, false)]
    [InlineData(PowerLevel.High, 2, false, false)]
    [InlineData(PowerLevel.Balanced, 8, false, false)]
    [InlineData(PowerLevel.Max, 6, true, true)]
    public void A_card_carries_what_fits_on_it(PowerLevel level, double total, bool card, bool polish)
    {
        var s = Hardware.Choose(Base with { Level = level }, [Card(total, total)], 12, 16 * GB);
        Assert.Equal((card, polish), (s.Card, s.QualityGpu >= 0));
    }

    [Fact]
    public void Helpers_leave_the_card_to_a_game_and_come_back_after_it()
    {
        const long next = 2 * GB;
        var room = new CardRoom(6 * GB);
        // Nothing runs yet: they come at once.
        Assert.Equal(CardRoom.Advice.Come, room.Look(GB, false, next));
        Assert.Equal(CardRoom.Advice.Stay, room.Look(3 * GB, true, 0));
        // A game fills the card. One moment proves nothing.
        long full = 6 * GB - GB / 4;
        Assert.Equal(CardRoom.Advice.Stay, room.Look(full, true, 0));
        Assert.Equal(CardRoom.Advice.Stay, room.Look(3 * GB, true, 0));
        for (var i = 0; i < 2; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(full, true, 0));
        Assert.Equal(CardRoom.Advice.Leave, room.Look(full, true, 0));
        // Nobody is left who could leave.
        for (var i = 0; i < 9; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(full, false, next));
        // The game is over: they wait forty seconds before they trust that.
        for (var i = 0; i < 19; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(GB, false, next));
        Assert.Equal(CardRoom.Advice.Come, room.Look(GB, false, next));
        // Whoever has to leave again waits longer the next time.
        for (var i = 0; i < 2; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(full, true, 0));
        Assert.Equal(CardRoom.Advice.Leave, room.Look(full, true, 0));
        for (var i = 0; i < 39; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(GB, false, next));
        Assert.Equal(CardRoom.Advice.Come, room.Look(GB, false, next));
    }

    [Fact]
    public void Helpers_do_not_come_to_a_full_card()
    {
        var room = new CardRoom(4 * GB);
        for (var i = 0; i < 50; i++) Assert.Equal(CardRoom.Advice.Stay, room.Look(3 * GB, false, 17 * GB / 10));
        Assert.Equal(CardRoom.Advice.Come, room.Look(GB, false, 17 * GB / 10));
    }

    [Fact]
    public void Graphics_can_be_switched_off_or_on()
    {
        Assert.False(Hardware.Choose(Base with { Level = PowerLevel.Max, Graphics = Extra.Off }, [Card(12, 11)], 16, 32 * GB).Card);
        Assert.True(Hardware.Choose(Base with { Level = PowerLevel.Balanced, Graphics = Extra.On }, [Card(8, 7)], 8, 16 * GB).Card);
        Assert.False(Hardware.Choose(Base with { Level = PowerLevel.High }, [Card(8, 7, false)], 12, 16 * GB).Card);
        Assert.True(Hardware.Choose(Base with { Level = PowerLevel.High, Polish = Extra.Off }, [Card(8, 7)], 12, 16 * GB).QualityGpu < 0);
    }

    [Fact]
    public void No_level_asks_for_more_threads_than_there_are_cores()
    {
        var s = Hardware.Choose(Base with { Level = PowerLevel.Max }, [], 4, 8 * GB);
        Assert.True(s.ListenThreads <= 2 && s.TranslatorThreads <= 2 && s.CheckThreads <= 2);
        var light = Hardware.Choose(Base with { Level = PowerLevel.Light }, [], 4, 8 * GB);
        Assert.Equal((1, 1, 1, 1), (light.ListenThreads, light.TranslatorThreads, light.CheckThreads, light.Pace.Listeners));
    }
}

public class WireTests
{
    [Fact]
    public async Task Messages_and_audio_survive_the_pipe_in_order()
    {
        await using var server = new AnonymousPipeServerStream(PipeDirection.Out);
        await using var client = new AnonymousPipeClientStream(PipeDirection.In, server.ClientSafePipeHandle);
        var got = new List<object>();
        var reader = Task.Run(() => new Wire(client, Stream.Null).Run(got.Add, (track, rate, pcm) => got.Add((track, rate, pcm.Sum(x => (int)x)))));
        var wire = new Wire(Stream.Null, server);
        wire.Send(new Open(7, new TrackSettings("Алина", null, "tr")));
        wire.SendAudio(7, new short[20000].Select((_, i) => (short)(i % 3)).ToArray());
        wire.Send(new Withdrawn(7, 42));
        wire.Send(new Hold(7, true));
        wire.Send(new TakeBack(7, 3200));
        wire.Send(new Open(7, new TrackSettings("", null, "tr"), true));
        await server.DisposeAsync();
        await reader.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Алина", Assert.IsType<Open>(got[0]).Settings.Name);
        Assert.Equal((7, 16000, 19999), got[1]);
        Assert.Equal(42, Assert.IsType<Withdrawn>(got[2]).Id);
        Assert.Equal([new Hold(7, true), new TakeBack(7, 3200)], got[3..5]);
        Assert.True(Assert.IsType<Open>(got[5]).Anew && !((Open)got[0]).Anew);
    }
}

public class LiveEarTests
{
    static List<Piece> Pieces(string words, float step) => [.. words.Split(' ').Select((w, i) => new Piece("▁" + w, i * step, -.1f))];

    [Fact]
    public void Only_a_sentence_finished_a_while_ago_is_put_aside()
    {
        var p = Pieces("we should go there now. then we can talk", .5f);
        Assert.Equal(5, LiveEar.Cut(p, 4.5f));
        Assert.Equal(0, LiveEar.Cut(p, 3.0f));
        Assert.Equal(0, LiveEar.Cut(Pieces("no. yes we can do that", .5f), 3));
    }

    [Fact]
    public void Endless_speech_is_cut_at_a_breath()
    {
        var p = Pieces("one two three four five six seven eight nine ten", 1.5f);
        for (var i = 6; i < p.Count; i++) p[i] = p[i] with { At = p[i].At + .8f };
        Assert.Equal(0, LiveEar.Cut(p, 13));
        Assert.Equal(6, LiveEar.Cut(p, 16));
    }

    [Fact]
    public void Chinese_signs_stand_without_spaces()
    {
        var starts = new List<int>();
        Assert.Equal("我们走吧, OK 好", LiveEar.Join(((string[])["▁我", "▁们", "▁走", "▁吧", "▁,", "▁OK", "▁好"]).Select(w => new Piece(w, 0, 0)), starts));
        Assert.Equal([0, 1, 2, 3, 4, 6, 9], starts);
    }
}

public class ModelStoreTests
{
    static EngineSettings Settings(PowerLevel level, params string[] languages) => new() { Root = "x", Level = level, Graphics = Extra.Off, Expected = languages };

    static void InFolder(Action<string, ModelStore> test)
    {
        var root = Directory.CreateTempSubdirectory("talkie").FullName;
        try { test(root, new ModelStore(root)); }
        finally { Directory.Delete(root, true); }
    }

    static void Pretend(string root, string target)
    {
        var p = ModelStore.Part(target);
        var folder = p.IsFolder ? Path.Combine(root, "models", target) : Path.Combine(root, "models");
        Directory.CreateDirectory(folder);
        foreach (var f in p.Files) File.WriteAllText(Path.Combine(folder, f.Name), "");
    }

    [Theory]
    [InlineData(PowerLevel.Light, "tr,ru,en", "asr-tr,asr-ru-en,language.gguf,fast")]
    [InlineData(PowerLevel.High, "tr,ru,en", "asr-tr,asr-eu,language.gguf,fast")]
    [InlineData(PowerLevel.Light, "tr,de", "asr-tr,asr-eu,language.gguf,fast")]
    [InlineData(PowerLevel.Light, "tr", "asr-tr,fast")]
    [InlineData(PowerLevel.Light, "de,fr,en", "asr-eu,fast")]
    [InlineData(PowerLevel.Light, "en,ja,ko,zh", "asr-ru-en,asr-ja,asr-ko,asr-zh,language.gguf,fast")]
    public void Only_what_the_languages_need_is_downloaded(PowerLevel level, string languages, string parts) =>
        InFolder((_, store) => Assert.Equal(parts.Split(','), store.Missing(Settings(level, languages.Split(','))).Select(p => p.Target)));

    [Fact]
    public void An_older_model_does_until_the_better_one_is_there() => InFolder((root, store) =>
    {
        foreach (var t in (string[])["asr-tr", "asr-ru-en", "language.gguf", "fast"]) Pretend(root, t);
        Assert.Empty(store.Missing(Settings(PowerLevel.High, "tr", "ru", "en")));
        Assert.Contains(store.Wanted(Settings(PowerLevel.High, "tr", "ru", "en")), w => w is { Part.Target: "asr-eu", Essential: false });
        Assert.Equal("asr-eu", Assert.Single(store.Missing(Settings(PowerLevel.High, "tr", "de"))).Target);
    });

    [Fact]
    public void Half_unpacked_models_do_not_count() => InFolder((root, store) =>
    {
        var fast = ModelStore.Part("fast");
        Directory.CreateDirectory(Path.Combine(root, "models", "fast.part"));
        File.WriteAllText(Path.Combine(root, "models", "fast.part", "shared_weights.data"), "");
        Assert.False(store.Has(fast));
        Directory.CreateDirectory(Path.Combine(root, "models", "fast"));
        Assert.False(store.Has(fast));
        Pretend(root, "fast");
        Assert.True(store.Has(fast));
    });

    [Fact]
    public void Every_file_is_pinned() => Assert.All(ModelStore.Parts, p =>
    {
        Assert.Matches("/resolve/[0-9a-f]{40}/$", p.Source);
        Assert.All(p.Files, f => Assert.Matches("^[0-9a-f]{64}$", f.Sha256));
        Assert.Equal(p.IsFolder ? null : p.Target, p.IsFolder ? null : Assert.Single(p.Files).Name);
    });

    [Fact]
    public void The_exact_words_come_later_and_are_not_missed() => InFolder((root, store) =>
    {
        foreach (var t in (string[])["asr-tr", "fast"]) Pretend(root, t);
        Assert.Empty(store.Missing(Settings(PowerLevel.Light, "tr")));
        Assert.Contains(store.Wanted(Settings(PowerLevel.Light, "tr")), w => w is { Part.Target: ModelStore.Words, Essential: false } && !store.Has(w.Part));
    });
}
