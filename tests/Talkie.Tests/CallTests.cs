using Talkie.Discord;
using Xunit;

namespace Talkie.Tests;

public class UiNodeTests
{
    static UiNode Node(string cls, string name = "", int type = 0, params UiNode[] inside) => new(type, cls, name, "", false, inside);

    [Fact]
    public void Web_classes_are_compared_by_their_start()
    {
        var n = Node("usernameFont_YUoOxm username_YUoOxm usernameSpeaking_YUoOxm");
        Assert.True(n.Is("username_"));
        Assert.True(n.Is("usernameSpeaking_"));
        Assert.False(n.Is("name_"));
        Assert.False(Node("usernameFont_abc").Is("username_"));
    }

    [Fact]
    public void Words_inside_are_joined()
    {
        var row = Node("voiceUser_a", inside: [Node("userAvatar_a"), Node("username_a", inside: [Node("", "Алина", UiNode.Text)])]);
        Assert.Equal("Алина", row.Find("username_")!.Words);
        Assert.Null(row.Find("nothing_"));
    }
}

public sealed class VoiceRouterTests : IDisposable
{
    const int Frame = 320;
    readonly VoicePrints _prints;
    readonly VoiceRouter _router;
    readonly List<(ulong To, int Index)> _given = [];
    readonly List<(ulong Slot, ulong User)> _named = [];
    readonly List<(ulong User, bool Silent)> _silent = [];
    readonly Dictionary<ulong, ulong> _owner = [];
    readonly Dictionary<string, int> _index = [];
    int _pushed;

    public VoiceRouterTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "assets", "voiceprint.onnx"))) root = root.Parent!;
        _prints = new VoicePrints(Path.Combine(root.FullName, "assets", "voiceprint.onnx"));
        _router = new VoiceRouter(_prints);
        _router.VoiceReceived += (to, pcm) => { if (_index.TryGetValue(Key(pcm), out var i)) _given.Add((to, i)); };
        _router.Named += (slot, user) => _named.Add((slot, user));
        _router.SilentChanged += (user, silent) => _silent.Add((user, silent));
    }

    public void Dispose() => _prints.Dispose();

    static string Key(ReadOnlySpan<short> pcm) => string.Join(',', pcm[..24].ToArray());

    /// <summary>A buzzing throat behind a mouth of a given shape; enough to be a person of its own for the model.</summary>
    static short[] Voice(double pitch, double[] mouth, double seconds, int seed)
    {
        var random = new Random(seed);
        var x = new double[(int)(seconds * 16000) / Frame * Frame];
        double phase = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var p = pitch * (1 + .12 * Math.Sin(i / 2900.0 + seed) + .05 * Math.Sin(i / 700.0));
            phase += p / 16000;
            if (phase >= 1) { phase -= 1; x[i] = 1; }
            x[i] += (random.NextDouble() - .5) * .04;
        }
        foreach (var f in mouth)
        {
            double a = 0, b = 0;
            for (var i = 0; i < x.Length; i++)
            {
                var w = 2 * Math.PI * f * (1 + .18 * Math.Sin(i / 1900.0 + f)) / 16000;
                var y = x[i] + 1.94 * Math.Cos(w) * a - .941 * b;
                (b, a) = (a, y);
                x[i] = y;
            }
        }
        var top = x.Max(Math.Abs);
        return [.. x.Select(v => (short)(v / top * 12000))];
    }

    static short[] Low(double seconds, int seed = 1) => Voice(70, [700, 1200], seconds, seed);
    static short[] High(double seconds, int seed = 1) => Voice(230, [760, 1900, 3300], seconds, seed);

    /// <summary>Plays the sound; the sign follows it by 160 ms, like Discord's.</summary>
    (int From, int To) Play(short[] pcm, ulong? sign = null)
    {
        var from = _pushed;
        for (var i = 0; i < pcm.Length; i += Frame, _pushed++)
        {
            if (sign is { } s && i == 8 * Frame) _router.Speaking(s, true);
            var part = pcm.AsSpan(i, Frame);
            _index[Key(part)] = _pushed;
            _router.Push(part);
        }
        return (from, _pushed);
    }

    void Quiet(double seconds, ulong? sign = null)
    {
        for (var i = 0; i < seconds * 50; i++, _pushed++)
        {
            if (sign is { } s && i == 8) _router.Speaking(s, false);
            _router.Push(new short[Frame]);
        }
    }

    double Share(ulong user, (int From, int To) turn) => _given.Where(g => g.Index >= turn.From && g.Index < turn.To && g.To == user).Select(g => g.Index).Distinct().Count() / (double)(turn.To - turn.From);

    void Meet()
    {
        _router.Place(1UL << 63 | 1);
        _router.Place(1UL << 63 | 2);
        _router.Live = true;
        for (var i = 0; i < 2; i++) { Play(Low(2.5, i), A); Quiet(.8, A); Play(High(2.5, i), B); Quiet(.8, B); }
    }

    const ulong A = 1UL << 63 | 1, B = 1UL << 63 | 2;

    [Fact]
    public void Everybody_gets_their_words_from_the_first_sound_on()
    {
        _router.Place(A);
        _router.Place(B);
        _router.Live = true;
        var first = Play(Low(2), A);
        Quiet(.5, A);
        var second = Play(High(2), B);
        Quiet(.5, B);
        Assert.True(Share(A, first) > .97);
        Assert.True(Share(B, second) > .97);
        Assert.Equal(0, Share(B, first) + Share(A, second));
    }

    [Fact]
    public void Voices_are_recognised_when_the_signs_stop()
    {
        Meet();
        Assert.True(_prints.Knows(A) && _prints.Knows(B));
        _router.Live = false;
        foreach (var (user, pcm) in new[] { (B, High(2, 7)), (A, Low(2, 8)), (B, High(2, 9)) })
        {
            _given.Clear();
            _named.Clear();
            var turn = Play(pcm);
            // Nothing waits for the name: the words are on their way before anybody is recognised.
            Assert.Equal(turn.From, _given.Min(g => g.Index));
            Quiet(1);
            var slot = _given[0].To;
            Assert.True(VoiceRouter.IsSlot(slot));
            Assert.Equal((slot, 0UL), _named[0]);
            Assert.Equal((slot, user), _named[^1]);
            Assert.True(Share(slot, turn) + Share(user, turn) > .97);
        }
    }

    [Fact]
    public void Two_sentences_in_a_row_get_different_lines()
    {
        Meet();
        _router.Live = false;
        Play(Low(1.5, 4));
        Quiet(1);
        Play(High(1.5, 5));
        Quiet(1);
        Assert.Equal(2, _named.Where(n => n.User == 0).Select(n => n.Slot).Distinct().Count());
    }

    [Fact]
    public void The_only_other_person_needs_no_recognition()
    {
        _router.Place(A);
        var turn = Play(High(1));
        Assert.True(Share(A, turn) > .97);
        Assert.Empty(_named);
    }

    [Fact]
    public void A_sign_without_sound_is_the_user_under_another_name()
    {
        const ulong me = 1UL << 63 | 9;
        _router.Place(A);
        _router.Place(me);
        _router.Live = true;
        _router.Speaking(me, true);
        Quiet(1.5);
        Assert.Equal([(me, true)], _silent);
        // Talking over somebody does not take their words away.
        var turn = Play(Low(2), A);
        Assert.True(Share(A, turn) > .97);
    }

    [Fact]
    public void An_unknown_voice_is_named_once_its_owner_is_seen_speaking()
    {
        const ulong c = 1UL << 63 | 3;
        var strangers = new List<ulong>();
        var met = new List<(ulong, ulong)>();
        _router.StrangerHeard += strangers.Add;
        _router.Recognised += (s, u) => met.Add((s, u));
        foreach (var id in new[] { A, B, c }) _router.Place(id);
        _router.Live = true;
        Play(Low(2.5), A);
        Quiet(.8, A);
        // Neither B nor C has spoken yet, so nobody can say whose voice this is.
        _router.Live = false;
        Play(High(2.5, 1));
        Quiet(1);
        Assert.Single(strangers);
        _router.Live = true;
        Play(High(2.5, 2), B);
        Quiet(.5, B);
        Assert.Equal([(strangers[0], B)], met);
    }

    [Fact]
    public void The_same_name_always_has_the_same_number()
    {
        Assert.Equal(DiscordCall.Id("Алина"), DiscordCall.Id("Алина"));
        Assert.NotEqual(DiscordCall.Id("Алина"), DiscordCall.Id("Алинa"));
        Assert.False(VoiceRouter.IsSlot(DiscordCall.Id("x")));
        Assert.All(VoiceRouter.Slots, s => Assert.True(VoiceRouter.IsSlot(s)));
    }
}
