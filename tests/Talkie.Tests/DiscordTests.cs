using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Talkie.Discord;

namespace Talkie.Tests;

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
