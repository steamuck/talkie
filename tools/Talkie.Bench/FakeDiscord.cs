using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Talkie.Bench;

/// <summary>
/// Behaves like the Discord app towards other programs, as documented: permission, calls, members, speaking events and
/// the place of every person between left and right. Plays one call per given folder; each sub-folder is one person.
/// </summary>
sealed class FakeDiscord(int pipe, int port, bool ignorePan, string device) : IWaveProvider
{
    sealed class Person
    {
        public required string Id, Name; public required float[] Voice; public required bool Bot;
        public double Left = 1, Right = 1; public bool Speaking; public int Quiet;
    }

    const int Block = 320, EventDelay = 3; // 20 ms; events reach the client 60 ms after the sound
    readonly Lock _gate = new();
    readonly Queue<(int Due, string Event, JsonObject Data)> _events = new();
    List<Person> _people = [];
    NamedPipeServerStream? _client;
    HashSet<string> _subscribed = [];
    string? _challenge, _channel;
    bool _direct, _allowed;
    int _position, _block, _pans;
    WasapiPlayer? _player;

    /// <summary>What goes wrong: known, short (permission runs out), deny, redirect, badid, late (one joins later, one leaves early), busy (voice settings held by another program).</summary>
    readonly string[] _case = (Environment.GetEnvironmentVariable("FAKE_CASE") ?? "").Split(',');

    public WaveFormat WaveFormat { get; } = new(16000, 16, 2);

    public void Run(string[] calls)
    {
        _ = Task.Run(Web);
        _ = Task.Run(Serve);
        while (true) { lock (_gate) if (_subscribed.Contains("VOICE_CHANNEL_SELECT")) break; Thread.Sleep(50); }
        Thread.Sleep(int.Parse(Environment.GetEnvironmentVariable("FAKE_WAIT") ?? "3500"));
        for (var i = 0; i < calls.Length; i++)
        {
            var people = Directory.GetDirectories(calls[i]).Order().Select((d, k) => new Person { Id = (200000000000000000 + (ulong)(i * 10 + k)).ToString(), Name = Path.GetFileName(d), Bot = Path.GetFileName(d).EndsWith("Bot"), Voice = Wav.Read(Directory.GetFiles(d, "*.wav").Order().First()) }).ToList();
            var later = _case.Contains("late") ? people[^1] : null; if (later != null) people.Remove(later);
            lock (_gate) (_people, _channel, _direct, _position, _block, _pans) = (people, (100000000000000001 + (ulong)i).ToString(), people.Count == 1, 0, 0, 0);
            Console.WriteLine($"call {i}: {string.Join(", ", people.Select(p => p.Name))}");
            Send("VOICE_CHANNEL_SELECT", new JsonObject { ["channel_id"] = _channel, ["guild_id"] = _direct ? null : "42" });
            Thread.Sleep(700);
            Console.WriteLine($"  places set: {_pans}  " + string.Join("  ", people.Select(p => $"{p.Name} {p.Left:0.00}/{p.Right:0.00}")));
            using var devices = new MMDeviceEnumerator();
            var output = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.FriendlyName.Contains(device));
            _player = new WasapiPlayerBuilder().WithDevice(output).WithSharedMode().WithLatency(40).Build();
            _player.Init(this); _player.Play();
            if (_case.Contains("late"))
            {
                var (first, last) = (people[0], later!);
                Thread.Sleep(2500); lock (_gate) people.Add(last); Send("VOICE_STATE_CREATE", State(last)); Console.WriteLine("  joined: " + last.Name);
                Thread.Sleep(4500); lock (_gate) people.Remove(first); Send("VOICE_STATE_DELETE", State(first)); Console.WriteLine("  left: " + first.Name);
            }
            Thread.Sleep(people.Max(p => p.Voice.Length) / 16 + 1500);
            _player.Dispose();
        }
        lock (_gate) (_people, _channel) = ([], null);
        Send("VOICE_CHANNEL_SELECT", new JsonObject { ["channel_id"] = null, ["guild_id"] = null });
        Console.WriteLine("left the call");
        Thread.Sleep(2500);
    }

    public int Read(Span<byte> buffer)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(buffer);
        lock (_gate)
            for (var i = 0; i + 1 < pcm.Length; i += 2)
            {
                double l = 0, r = 0;
                foreach (var p in _people) if (_position < p.Voice.Length) { l += p.Voice[_position] * p.Left; r += p.Voice[_position] * p.Right; }
                // Quiet, as with a low output volume, and with the limiter a real mixer has.
                pcm[i] = (short)(Math.Tanh(l * .6) * 14000); pcm[i + 1] = (short)(Math.Tanh(r * .6) * 14000);
                if (++_position % Block == 0) Notice();
            }
        return buffer.Length;
    }

    void Notice()
    {
        _block++;
        foreach (var p in _people)
        {
            var from = _position - Block;
            var loud = from < p.Voice.Length && p.Voice.AsSpan(from, Math.Min(Block, p.Voice.Length - from)).ToArray().Max(Math.Abs) > .02f;
            p.Quiet = loud ? 0 : p.Quiet + 1;
            var now = loud || p.Speaking && p.Quiet < 10;
            if (now == p.Speaking) continue;
            p.Speaking = now;
            _events.Enqueue((_block + EventDelay, now ? "SPEAKING_START" : "SPEAKING_STOP", new JsonObject { ["channel_id"] = _channel, ["user_id"] = p.Id }));
        }
        while (_events.TryPeek(out var e) && e.Due <= _block) { _events.Dequeue(); if (_subscribed.Contains(e.Event)) _ = Task.Run(() => Send(e.Event, e.Data)); }
    }

    void Send(string evt, JsonObject data) => Write(1, new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = evt, ["data"] = data });

    readonly Lock _writing = new();
    void Write(int kind, JsonObject body)
    {
        var json = Encoding.UTF8.GetBytes(body.ToJsonString()); var frame = new byte[8 + json.Length];
        BitConverter.TryWriteBytes(frame, kind); BitConverter.TryWriteBytes(frame.AsSpan(4), json.Length); json.CopyTo(frame, 8);
        lock (_writing) try { _client?.Write(frame); } catch (IOException) { }
    }

    JsonObject State(Person p) => new()
    {
        ["nick"] = p.Name, ["mute"] = false, ["volume"] = 100, ["pan"] = new JsonObject { ["left"] = p.Left, ["right"] = p.Right },
        ["voice_state"] = new JsonObject { ["mute"] = false, ["deaf"] = false, ["self_mute"] = false, ["self_deaf"] = false, ["suppress"] = false },
        ["user"] = new JsonObject { ["id"] = p.Id, ["username"] = p.Name.ToLowerInvariant(), ["global_name"] = p.Name, ["avatar"] = null, ["bot"] = p.Bot },
    };

    void Serve()
    {
        while (true)
        {
            var server = _client = new NamedPipeServerStream("discord-ipc-" + pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            server.WaitForConnection();
            try
            {
                var head = new byte[8]; var signedIn = false;
                while (true)
                {
                    server.ReadExactly(head);
                    var body = new byte[BitConverter.ToInt32(head, 4)]; server.ReadExactly(body);
                    var m = JsonNode.Parse(body)!.AsObject();
                    if (BitConverter.ToInt32(head) == 0) { if (_case.Contains("badid")) { Write(2, new JsonObject { ["code"] = 4000, ["message"] = "Invalid Client ID" }); continue; } Write(1, new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = "READY", ["data"] = new JsonObject { ["v"] = 1 } }); continue; }
                    var (cmd, a) = ((string)m["cmd"]!, m["args"]!.AsObject());
                    void Reply(JsonNode? data, bool error = false) => Write(1, new JsonObject { ["cmd"] = cmd, ["evt"] = error ? "ERROR" : null, ["data"] = data, ["nonce"] = (string)m["nonce"]! });
                    if (!signedIn && cmd is not ("AUTHORIZE" or "AUTHENTICATE")) { Reply(new JsonObject { ["code"] = 4006, ["message"] = "Not authenticated or invalid scope" }, true); continue; }
                    switch (cmd)
                    {
                        case "AUTHORIZE":
                            _challenge = (string)a["code_challenge"]!; Console.WriteLine("asked for permission: " + a["scopes"]!.ToJsonString());
                            Thread.Sleep(1200);
                            if (_case.Contains("deny")) Reply(new JsonObject { ["code"] = 5000, ["message"] = "OAuth2 Error: access_denied: The resource owner or authorization server denied the request" }, true);
                            else if (_case.Contains("redirect")) Reply(new JsonObject { ["code"] = 5000, ["message"] = "OAuth2 Error: invalid_request: Missing \"redirect_uri\" in request." }, true);
                            else Reply(new JsonObject { ["code"] = "one-time-code" }); break;
                        case "AUTHENTICATE":
                            signedIn = _allowed && (string)a["access_token"]! == "test-access" || (string)a["access_token"]! == "test-access" && _case.Contains("known");
                            Console.WriteLine("signed in: " + signedIn);
                            if (signedIn) Reply(new JsonObject { ["user"] = new JsonObject { ["id"] = "7", ["username"] = "ben" } }); else Reply(new JsonObject { ["code"] = 4009, ["message"] = "Invalid token" }, true); break;
                        case "SUBSCRIBE": lock (_gate) _subscribed.Add((string)m["evt"]!); Reply(new JsonObject { ["evt"] = (string)m["evt"]! }); break;
                        case "UNSUBSCRIBE": lock (_gate) _subscribed.Remove((string)m["evt"]!); Reply(new JsonObject()); break;
                        case "GET_GUILD": Reply(new JsonObject { ["id"] = "42", ["name"] = "Oyun Gecesi" }); break;
                        case "GET_SELECTED_VOICE_CHANNEL":
                            lock (_gate) Reply(_channel == null ? null : new JsonObject { ["id"] = _channel, ["guild_id"] = _direct ? null : "42", ["type"] = _direct ? 1 : 2, ["name"] = _direct ? "" : "Genel",
                                ["voice_states"] = new JsonArray([State(new Person { Id = "7", Name = "ben", Bot = false, Voice = [] }), .. _people.Select(State)]) }); break;
                        case "SET_USER_VOICE_SETTINGS":
                            if (_case.Contains("busy")) { Reply(new JsonObject { ["code"] = 5009, ["message"] = "Voice settings are locked by another application" }, true); break; }
                            lock (_gate) if (_people.Find(p => p.Id == (string)a["user_id"]!) is { } who && !ignorePan) (who.Left, who.Right) = ((double)a["pan"]!["left"]!, (double)a["pan"]!["right"]!);
                            _pans++; Reply(a.DeepClone()); break;
                        default: Reply(new JsonObject { ["code"] = 4002, ["message"] = "Invalid command " + cmd }, true); break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or EndOfStreamException) { Console.WriteLine("client left; places now " + string.Join(" ", _people.Select(p => $"{p.Left:0.00}/{p.Right:0.00}"))); }
            lock (_gate) _subscribed = [];
            server.Dispose();
        }
    }

    /// <summary>The token address, strict about the things the real one is strict about.</summary>
    void Web()
    {
        var listener = new TcpListener(IPAddress.Loopback, port); listener.Start();
        while (true)
        {
            using var c = listener.AcceptTcpClient(); using var s = c.GetStream(); var text = ""; var buffer = new byte[8192];
            while (!(text.IndexOf("\r\n\r\n") is >= 0 and var h && text.Length >= h + 4 + int.Parse(System.Text.RegularExpressions.Regex.Match(text, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value))) { var n = s.Read(buffer); if (n == 0) break; text += Encoding.ASCII.GetString(buffer, 0, n); }
            var form = text[(text.IndexOf("\r\n\r\n") + 4)..].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => WebUtility.UrlDecode(p[1]));
            var good = form["grant_type"] == "authorization_code" ? form["code"] == "one-time-code" && form["redirect_uri"] == "http://127.0.0.1" && Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_') == _challenge : form.GetValueOrDefault("refresh_token") == "test-refresh";
            _allowed |= good; Console.WriteLine($"token by {form["grant_type"]}: {good}");
            var json = good ? """{"access_token":"test-access","refresh_token":"test-refresh","expires_in":LIFE,"token_type":"Bearer"}""".Replace("LIFE", _case.Contains("short") ? "60" : "604800") : """{"error":"invalid_grant","error_description":"Invalid code"}""";
            s.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {(good ? "200 OK" : "400 Bad Request")}\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"));
        }
    }
}
