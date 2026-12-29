using Talkie.Audio;
using Talkie.Engine;
using Talkie.Ipc;

namespace Talkie.Tests;

public class AudienceTests
{
    static Dictionary<string, double> Heard(params (string Language, int Letters)[] lines)
    {
        var heard = new Dictionary<string, double>();
        foreach (var (language, letters) in lines) Audience.Hear(heard, language, letters);
        return heard;
    }

    [Fact]
    public void Words_go_into_the_language_the_others_speak() => Assert.Equal(["en"], Audience.Choose("tr", "ru", [Heard(("en", 30)), Heard()]));

    [Fact]
    public void Two_languages_in_a_call_get_both_the_more_common_first() =>
        Assert.Equal(["ru", "en"], Audience.Choose("tr", "en", [Heard(("en", 40), ("en", 40)), Heard(("ru", 10)), Heard(("ru", 20)), Heard(("tr", 40))]));

    [Fact]
    public void Until_somebody_spoke_the_chosen_language_is_taken()
    {
        Assert.Equal(["ru"], Audience.Choose("tr", "ru", []));
        Assert.Equal(["ru"], Audience.Choose("tr", "ru", [Heard(("tr", 30)), Heard()])); // the second one may still need it
    }

    [Fact]
    public void Among_people_of_the_same_language_nothing_is_translated() => Assert.Equal(["tr"], Audience.Choose("tr", "ru", [Heard(("tr", 30)), Heard(("tr", 12))]));

    [Fact]
    public void One_misheard_sentence_does_not_add_a_language()
    {
        var heard = Heard([.. Enumerable.Repeat(("ru", 30), 5), ("en", 25)]);
        Assert.Equal(["ru"], Audience.Choose("tr", "ru", [heard]));
        Audience.Hear(heard, "en", 30); Audience.Hear(heard, "en", 30); Audience.Hear(heard, "en", 30);
        Assert.Equal("en", Audience.Main(heard).First()); // really switched
    }

    [Fact]
    public void Never_more_than_two() => Assert.Equal(2, Audience.Choose("tr", "ru", [Heard(("en", 30)), Heard(("ru", 30)), Heard(("de", 30))]).Length);
}

public class EchoGateTests
{
    double _now;
    readonly Random _dice = new(3);
    readonly List<short> _passed = [];

    /// <summary>Hiss that comes and goes in syllables, which is all the gate looks at.</summary>
    float[] Talk(double seconds, double loud, int seed)
    {
        var x = new float[(int)(seconds * 16000)]; var d = new Random(seed); double level = 0, aim = 0;
        for (var i = 0; i < x.Length; i++)
        {
            if (i % 2400 == 0) aim = d.NextDouble() < .3 ? 0 : loud * (.3 + d.NextDouble());
            level += (aim - level) * .003;
            x[i] = (float)(level * (d.NextDouble() * 2 - 1));
        }
        return x;
    }

    /// <summary>Returns which share of the given stretch came through.</summary>
    double Run(EchoGate gate, float[] played, float[] own, double echo, double from)
    {
        _passed.Clear();
        for (var t = 0; t + 320 <= own.Length; t += 320)
        {
            _now += .02;
            var p = new short[320]; var m = new short[320];
            for (var i = 0; i < 320; i++)
            {
                p[i] = (short)(played[t + i] * 32767);
                m[i] = (short)((own[t + i] + (t + i >= 1280 ? played[t + i - 1280] * echo : 0) + .0005 * (_dice.NextDouble() * 2 - 1)) * 32767);
            }
            if (p.Any(v => v != 0)) gate.Played(p);
            gate.Heard(m, x => { foreach (var s in x) _passed.Add(s); });
        }
        var part = _passed.Skip((int)(from * 16000)).Chunk(320).ToArray();
        return part.Count(b => b.Any(s => Math.Abs((int)s) > 40)) / (double)part.Length;
    }

    [Fact]
    public void What_the_loudspeakers_play_is_not_the_users_speech()
    {
        var gate = new EchoGate(() => _now);
        Assert.True(Run(gate, Talk(20, .3, 1), new float[20 * 16000], .2, 5) < .03);
        Assert.True(gate.Active);
        Assert.True(Run(gate, new float[6 * 16000], Talk(6, .3, 2), .2, 1) > .5); // and the user is heard as always
    }

    [Fact]
    public void With_headphones_nothing_is_touched()
    {
        var gate = new EchoGate(() => _now);
        var own = Talk(20, .3, 2);
        Run(gate, Talk(20, .3, 1), own, 0, 5);
        Assert.False(gate.Active);
        Assert.Equal(own.Length / 320 * 320, _passed.Count);
        Assert.True(_passed.Skip(5 * 16000).Zip(own.Skip(5 * 16000)).All(x => Math.Abs(x.First / 32767f - x.Second) < .002));
    }
}

public class MoreLanguagesTests
{
    [Fact]
    public void Further_translations_survive_the_way_to_the_window()
    {
        using var pipe = new MemoryStream();
        new Wire(Stream.Null, pipe).Send(new CaptionMessage(new Caption(2, 5, "tr", "Kuzeye gidelim", "Пойдём на север", 3, CaptionStage.Final, 90, "Let's go north\nGehen wir nach Norden")));
        new Wire(Stream.Null, pipe).Send(new Open(2, new TrackSettings("Ayşe", "tr", "ru", More: ["en", "de"])));
        pipe.Position = 0;
        var got = new List<Message>();
        new Wire(pipe, Stream.Null).Run(got.Add, (_, _, _) => { });
        Assert.Equal("Let's go north\nGehen wir nach Norden", Assert.IsType<CaptionMessage>(got[0]).Caption.More);
        Assert.Equal(["en", "de"], Assert.IsType<Open>(got[1]).Settings.More!);
    }
}
