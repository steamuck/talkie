using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Talkie.Discord;

namespace Talkie.Tests;

public class VoiceSplitterTests
{
    readonly Dictionary<ulong, List<short>> _heard = [];
    readonly VoiceSplitter _splitter;

    public VoiceSplitterTests() => _splitter = new((user, pcm) =>
    {
        if (!_heard.TryGetValue(user, out var all)) _heard[user] = all = [];
        all.AddRange(pcm);
    });

    /// <summary>A buzzing tone each, so that it can be found again in a mixture.</summary>
    void Play(double seconds, params (double Hertz, double Left, double Right)[] voices)
    {
        var pcm = new short[(int)(16000 * seconds) * 2];
        for (var t = 0; t < pcm.Length / 2; t++)
        {
            double l = 0, r = 0;
            foreach (var v in voices)
            {
                var x = 0.0;
                for (var h = 1; h <= 5; h++) x += Math.Sin(2 * Math.PI * v.Hertz * h * t / 16000) / h;
                (l, r) = (l + x * v.Left, r + x * v.Right);
            }
            (pcm[2 * t], pcm[2 * t + 1]) = ((short)(l * 4000), (short)(r * 4000));
        }
        _splitter.Push(pcm);
    }

    double Loudness(ulong user, double hertz)
    {
        if (!_heard.TryGetValue(user, out var pcm) || pcm.Count < 4000) return 0;
        var part = pcm.TakeLast(4000).ToArray();
        double c = 0, s = 0;
        for (var t = 0; t < part.Length; t++) (c, s) = (c + part[t] * Math.Cos(2 * Math.PI * hertz * t / 16000), s + part[t] * Math.Sin(2 * Math.PI * hertz * t / 16000));
        return Math.Sqrt(c * c + s * s) / part.Length;
    }

    [Fact]
    public void Two_people_at_once_are_told_apart()
    {
        var (a, b) = (DiscordLink.Pan(0), DiscordLink.Pan(1));
        _splitter.Place(1, a.Left, a.Right);
        _splitter.Place(2, b.Left, b.Right);
        _splitter.Speaking(1, true);
        _splitter.Speaking(2, true);
        Play(1, (200, a.Left, a.Right), (310, b.Left, b.Right));
        Assert.True(Loudness(1, 200) > 50 * Loudness(1, 310));
        Assert.True(Loudness(2, 310) > 50 * Loudness(2, 200));
    }

    [Fact]
    public void Places_are_learned_when_Discord_pans_differently_than_expected()
    {
        _splitter.Place(1, 1, 1);
        _splitter.Place(2, .45, 1);
        (double, double) one = (.9, .7), two = (.6, 1);
        foreach (var (user, hertz, at) in new[] { (1ul, 200, one), (2ul, 310, two) })
        {
            _splitter.Speaking(user, true);
            Play(1.5, (hertz, at.Item1, at.Item2));
            _splitter.Speaking(user, false);
            Play(.5);
        }
        _splitter.Speaking(1, true);
        _splitter.Speaking(2, true);
        Play(1, (200, .9, .7), (310, .6, 1));
        Assert.True(_splitter.Separates);
        Assert.True(Loudness(1, 200) > 20 * Loudness(1, 310));
        Assert.True(Loudness(2, 310) > 20 * Loudness(2, 200));
    }

    [Fact]
    public void Without_different_places_whoever_started_first_is_heard_and_nobody_twice()
    {
        _splitter.Place(1, 1, 1);
        _splitter.Place(2, .45, 1);
        foreach (var (user, hertz) in new[] { (1ul, 200), (2ul, 310) })
        {
            _splitter.Speaking(user, true);
            Play(1.5, (hertz, 1, 1));
            _splitter.Speaking(user, false);
            Play(.5);
        }
        Assert.False(_splitter.Separates);
        Assert.True(Loudness(2, 310) >= 0 && _heard[2].Count > 16000); // the wrong guess did not cost the second one anything
        _heard.Clear();
        _splitter.Speaking(1, true);
        Play(.5, (200, 1, 1));
        _splitter.Speaking(2, true);
        Play(.5, (200, 1, 1), (310, 1, 1));
        Assert.False(_heard.ContainsKey(2));
        _splitter.Speaking(1, false);
        Play(.05, (310, 1, 1));
        Assert.InRange(_heard[2].Count, 16000 * .35, 16000 * .55); // the start of the sentence comes along
    }

    [Fact]
    public void Nothing_is_passed_on_while_nobody_speaks()
    {
        _splitter.Place(1, 1, 1);
        Play(1, (440, 1, 1));
        Assert.Empty(_heard);
    }

    [Fact]
    public void The_first_sound_before_Discords_notice_is_kept()
    {
        _splitter.Place(1, 1, 1);
        Play(.3, (200, 1, 1));
        _splitter.Speaking(1, true);
        Play(.1, (200, 1, 1));
        Assert.InRange(_heard[1].Count, 16000 * .3, 16000 * .45);
    }

    [Fact]
    public void Everybody_gets_a_place_of_their_own_and_stays_audible()
    {
        var places = Enumerable.Range(0, 12).Select(DiscordLink.Pan).ToArray();
        Assert.Equal((1, 1), (Math.Round(places[0].Left, 6), Math.Round(places[0].Right, 6)));
        Assert.All(places, p => { Assert.Equal(1, Math.Max(p.Left, p.Right), 6); Assert.InRange(Math.Min(p.Left, p.Right), .449, 1); });
        for (var i = 0; i < 7; i++) for (var j = 0; j < i; j++) Assert.True(Math.Abs(Math.Atan2(places[i].Right, places[i].Left) - Math.Atan2(places[j].Right, places[j].Left)) > .08);
        Assert.Equal(12, places.Select(p => Math.Round(p.Left / p.Right, 4)).Distinct().Count());
    }
}

public class DiscordPipeTests
{
    static async Task<(int Kind, JsonElement Body)> Receive(Stream s)
    {
        var head = new byte[8];
        await s.ReadExactlyAsync(head);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4))];
        await s.ReadExactlyAsync(body);
        return (BinaryPrimitives.ReadInt32LittleEndian(head), JsonDocument.Parse(body).RootElement);
    }

    static async Task Send(Stream s, int kind, string json, bool torn = false)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, kind);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        var cut = torn ? 5 : frame.Length;
        await s.WriteAsync(frame.AsMemory(0, cut));
        if (torn) { await Task.Delay(30); await s.WriteAsync(frame.AsMemory(cut)); }
    }

    static NamedPipeServerStream Server(int n) => new("discord-ipc-" + n, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    [Fact]
    public async Task Answers_events_errors_and_pings_find_their_way()
    {
        await using var server = Server(71);
        var fake = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var (kind, hello) = await Receive(server);
            Assert.Equal((0, "42"), (kind, hello.GetProperty("client_id").GetString()));
            await Send(server, 1, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1}}""");
            var first = (await Receive(server)).Body.GetProperty("nonce").GetString();
            var second = (await Receive(server)).Body;
            Assert.Equal("SPEAKING_START", second.GetProperty("evt").GetString());
            await Send(server, 3, """{"x":1}""");
            Assert.Equal(4, (await Receive(server)).Kind);
            await Send(server, 1, """{"cmd":"DISPATCH","evt":"SPEAKING_STOP","data":{"user_id":"5"}}""", torn: true);
            await Send(server, 1, $$"""{"cmd":"SUBSCRIBE","evt":"ERROR","data":{"code":4005,"message":"no"},"nonce":"{{second.GetProperty("nonce").GetString()}}"}""");
            await Send(server, 1, $$"""{"cmd":"GET_GUILD","evt":null,"data":{"name":"Çay"},"nonce":"{{first}}"}""");
        });
        using var pipe = (await DiscordPipe.Connect("42", 71, default))!;
        var events = new List<string>();
        pipe.Event += (name, data) => events.Add(name + DiscordPipe.Text(data, "user_id"));
        var one = pipe.Call("GET_GUILD", null, default);
        await Task.Delay(50);
        var two = pipe.Call("SUBSCRIBE", null, default, "SPEAKING_START");
        Assert.Equal(4005, (await Assert.ThrowsAsync<DiscordException>(() => two)).Code);
        Assert.Equal("Çay", DiscordPipe.Text(await one, "name"));
        await fake;
        Assert.Equal(["SPEAKING_STOP5"], events);
        Assert.Equal(Environment.ProcessId, pipe.ProcessId);
        server.Disconnect();
        await pipe.Closed.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task An_unknown_application_is_refused_with_its_reason()
    {
        await using var server = Server(72);
        _ = Task.Run(async () => { await server.WaitForConnectionAsync(); await Receive(server); await Send(server, 2, """{"code":4000,"message":"Invalid Client ID"}"""); });
        Assert.Equal(4000, (await Assert.ThrowsAsync<DiscordException>(() => DiscordPipe.Connect("1", 72, default))).Code);
    }

    [Fact] public async Task A_closed_Discord_is_no_error() => Assert.Null(await DiscordPipe.Connect("1", 73, default));

    [Theory]
    [InlineData("123456789012345678", true)]
    [InlineData(" 1234567890123456789 ", true)]
    [InlineData("12345", false)]
    [InlineData("a3f0c2d1e4b5968778695a4b3c2d1e0f", false)]
    public void Only_application_numbers_are_accepted(string text, bool good) => Assert.Equal(good, DiscordLink.IsClientId(text));
}
