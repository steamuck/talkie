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
    public void Only_whole_common_words_are_stable(string before, string now, string stable) => Assert.Equal(stable, now[..Segmenter.StablePrefix(before, now)].TrimEnd());

    [Fact]
    public void The_word_being_spelled_is_held_back() => Assert.Equal("ben şimdi", Segmenter.WithoutLastWord("ben şimdi gel"));
}

public class LanguageGuessTests
{
    static readonly string[] Three = ["tr", "ru", "en"];

    [Theory]
    [InlineData("Прикрой меня, я обойду справа", "ru")]
    [InlineData("ben şimdi geliyorum", "tr")]
    [InlineData("hold on, I hear footsteps", "en")]
    [InlineData("Madagaskar", null)]
    [InlineData("ok", null)]
    public void Answers_only_when_sure(string text, string? expected) => Assert.Equal(expected, LanguageGuess.Detect(text, Three));

    [Fact]
    public void Never_names_a_language_nobody_expects() => Assert.Null(LanguageGuess.Detect("Прикрой меня, я обойду справа", ["tr", "en"]));

    [Theory]
    [InlineData("Лоуд клей гонь норф с тим", true)]
    [InlineData("Давайте на север, там меньше людей", false)]
    [InlineData("hold on, I hear footsteps", false)]
    public void Spots_English_spelled_in_Cyrillic(string text, bool doubtful) => Assert.Equal(doubtful, LanguageGuess.Doubtful(text));
}

public class ScriptTests
{
    [Theory]
    [InlineData("Он уже here", null, "ru")]
    [InlineData("Let's go", "ru", "en")]
    [InlineData("25", "ru", "ru")]
    [InlineData("Tamam", "tr", "tr")]
    public void Letters_decide_between_russian_and_english(string text, string? around, string expected) => Assert.Equal(expected, LanguageGuess.Script(text, around));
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
    public void Leftovers_of_other_languages_are_refused(string source, string language, string draft, string result, string target, bool good) =>
        Assert.Equal(good, EngineCore.Trustworthy(source, language, draft, result, target));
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
}

public class HardwareTests
{
    const long GB = 1L << 30;
    static readonly EngineSettings Base = new() { Root = "x" };
    static GpuDevice Card(double total, double free, bool discrete = true) => new(0, "kart", discrete, (long)(free * GB), (long)(total * GB));

    [Theory]
    [InlineData(8, 7, 0, 0)]       // roomy card: recognition and rewriting on it
    [InlineData(6, 3, 0, -1)]      // a game occupies half of the card
    [InlineData(4, 3.6, 0, -1)]    // small card
    [InlineData(8, 1, -1, -1)]     // card is full, the CPU does everything
    public void Leaves_room_for_the_game(double total, double free, int asr, int polish)
    {
        var s = Hardware.Choose(Base, [Card(total, free)], 12);
        Assert.Equal((asr, polish), (s.AsrGpu, s.QualityGpu));
    }

    [Fact]
    public void Weak_laptops_get_longer_steps_and_one_thread()
    {
        var s = Hardware.Choose(Base, [Card(2, 2, false)], 4);
        Assert.Equal((-1, -1, 6, 1), (s.AsrGpu, s.QualityGpu, s.RightContext, s.TranslatorThreads));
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
        await server.DisposeAsync();
        await reader.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Алина", Assert.IsType<Open>(got[0]).Settings.Name);
        Assert.Equal((7, 16000, 19999), got[1]);
        Assert.Equal(42, Assert.IsType<Withdrawn>(got[2]).Id);
    }
}

public class PairModelTests
{
    static List<PairModel.Piece> Pieces(string words, float step) => [.. words.Split(' ').Select((w, i) => new PairModel.Piece("▁" + w, i * step, -.1f))];

    [Fact]
    public void Only_a_sentence_finished_a_while_ago_is_put_aside()
    {
        var p = Pieces("we should go there now. then we can talk", .5f);
        Assert.Equal(5, PairModel.Cut(p, 4.5f));
        Assert.Equal(0, PairModel.Cut(p, 3.0f));
        Assert.Equal(0, PairModel.Cut(Pieces("no. yes we can do that", .5f), 3));
    }

    [Fact]
    public void Endless_speech_is_cut_at_a_breath()
    {
        var p = Pieces("one two three four five six seven eight nine ten", 1.5f);
        for (var i = 6; i < p.Count; i++) p[i] = p[i] with { At = p[i].At + .8f };
        Assert.Equal(0, PairModel.Cut(p, 13));
        Assert.Equal(6, PairModel.Cut(p, 16));
    }
}

public class ModelStoreTests
{
    [Fact]
    public void Half_unpacked_models_do_not_count()
    {
        var root = Directory.CreateTempSubdirectory("talkie").FullName;
        try
        {
            var store = new ModelStore(root);
            Assert.Equal(["asr-tr", "asr-ru-en", "fast"], store.Missing(["tr", "ru", "en"]).Select(p => p.Target));
            Assert.Contains(store.Missing(["tr", "de"]), p => p.Target == ModelStore.Broad);
            var fast = ModelStore.Parts.First(p => p.Target == "fast");
            Directory.CreateDirectory(Path.Combine(root, "models", "fast"));
            File.WriteAllText(Path.Combine(root, "models", "fast", fast.Marker!), "");
            Assert.True(store.Has(fast));
            Directory.CreateDirectory(Path.Combine(root, "models", "fast.part"));
            Assert.False(store.Has(fast));
        }
        finally { Directory.Delete(root, true); }
    }
}
