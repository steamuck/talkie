using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Talkie.Audio;
using Talkie.Voices;
using static Talkie.Discord.DiscordPipe;

namespace Talkie.Discord;


/// <summary>Permission given once inside Discord. Belongs to one application and one Discord account.</summary>
public sealed record DiscordPass(string ClientId, string Access, string? Refresh, DateTimeOffset Expires);

/// <summary>
/// Follows the user's own Discord app from call to call: server channels, group calls and direct calls alike. Nothing
/// joins the call. Discord tells who is there and who speaks; their voices come from the sound Discord itself plays.
/// </summary>
public sealed class DiscordLink : IDiscordSource
{
    /// <summary>Has to be registered in the developer portal word for word, although nothing ever listens there.</summary>
    public const string Redirect = "http://127.0.0.1";
    static readonly string[] Scopes = ["rpc", "identify", "rpc.voice.read"];
    static readonly string[] CallEvents = ["VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP"];
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    readonly string _client, _api;
    readonly int? _onlyPipe;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _switching = new(1);
    readonly HashSet<ulong> _members = [];
    readonly VoicePrints _prints;
    readonly VoiceRouter _router;
    readonly Feed _sound;
    DiscordPass? _pass;
    DiscordPipe? _pipe;
    AudioCapture? _capture;
    Task? _loop;
    string? _channel;
    ulong _me;

    public event Action<DiscordPhase, Phrase>? PhaseChanged;
    /// <summary>Name of the call, null after leaving it.</summary>
    public event Action<string?>? RoomChanged;
    public event Action<Member>? MemberJoined;
    public event Action<ulong>? MemberLeft;
    /// <summary>The user muted or unmuted their own microphone in Discord.</summary>
    public event Action<bool>? SelfMuted;
    public event Action<string>? SelfNamed;
    public event VoiceHandler? VoiceReceived;
    /// <summary>New permission to store; null when the stored one is no longer valid.</summary>
    public event Action<DiscordPass?>? PassChanged;

    public Phrase? Advice => null;
    /// <summary>Names are always known here.</summary>
    public event Action<ulong, ulong>? Recognised { add { } remove { } }
    public event Action<ulong, ulong>? Named { add { } remove { } }
    public event Action<ulong, bool>? Waiting;
    public event Action<ulong, int>? TakenBack;

    /// <param name="testPipe">Connects to this pipe number only, with <paramref name="api"/> in place of Discord's web address.</param>
    public DiscordLink(string clientId, DiscordPass? pass, string assets, Apart? apart = null, int? testPipe = null, string api = "https://discord.com")
    {
        (_client, _onlyPipe, _api) = (clientId.Trim(), testPipe, api);
        _pass = pass?.ClientId == _client ? pass : null;
        _prints = new VoicePrints(Path.Combine(assets, "voiceprint.onnx"));
        _router = new VoiceRouter(_prints, apart) { Live = true };
        _sound = new(_router);
        _router.VoiceReceived += (user, pcm) => VoiceReceived?.Invoke(user, pcm);
        _router.Waiting += (user, on) => Waiting?.Invoke(user, on);
        _router.TakenBack += (user, samples) => TakenBack?.Invoke(user, samples);
    }

    public static bool IsClientId(string text) => text.Trim() is { Length: >= 17 and <= 20 } t && t.All(char.IsAsciiDigit);

    public void Start(Task? after = null) => _loop ??= Task.Run(async () => { if (after != null) await after; await Run(); });
    public void Identify(ulong stranger, ulong user) { }
    public void Correct(ulong from, ulong to, long since, long until) { lock (_router) _router.Correct(from, to, since, until); }

    void Phase(DiscordPhase phase, string key, params object?[] values) => PhaseChanged?.Invoke(phase, new(key, values));

    async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Phase(DiscordPhase.Connecting, "discord.connecting");
                var pipe = _pipe = await Connect(_client, _onlyPipe, _stop.Token);
                if (pipe == null) Phase(DiscordPhase.NoDiscord, "discord.closed");
                else
                {
                    if (!await SignIn(pipe)) { Leave(); return; }
                    pipe.Event += OnEvent;
                    await pipe.Call("SUBSCRIBE", null, _stop.Token, "VOICE_CHANNEL_SELECT");
                    await Switch();
                    await pipe.Closed.WaitAsync(_stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (DiscordException e) when (e.Code == 4000) { Phase(DiscordPhase.BadApp, "discord.badapp"); return; }
            catch (Exception e) when (e is IOException or TimeoutException or DiscordException or ObjectDisposedException or JsonException) { Phase(DiscordPhase.Connecting, "discord.lost"); }
            Leave();
            try { await Task.Delay(3000, _stop.Token); } catch (OperationCanceledException) { }
        }
    }

    // ---- permission ---------------------------------------------------------------------------------------------------

    /// <summary>Stored permission first, then a silent renewal, and only then a question inside Discord.</summary>
    async Task<bool> SignIn(DiscordPipe pipe)
    {
        if (_pass is { } known)
        {
            if (known.Expires > DateTimeOffset.UtcNow.AddHours(1) && await Authenticate(pipe, known.Access)) return true;
            if (known.Refresh != null)
                try
                {
                    Keep(await Token(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = known.Refresh }));
                    if (await Authenticate(pipe, _pass!.Access)) return true;
                }
                catch (DiscordException) { }
            Keep(null);
        }

        Phase(DiscordPhase.Consent, "discord.consent");
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        try
        {
            var answer = await pipe.Call("AUTHORIZE", new JsonObject
            {
                ["client_id"] = _client,
                ["scopes"] = new JsonArray([.. Scopes.Select(s => (JsonNode)s)]),
                ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                ["code_challenge_method"] = "S256",
            }, _stop.Token, seconds: 300);
            Keep(await Token(new() { ["grant_type"] = "authorization_code", ["code"] = Text(answer, "code") ?? "", ["code_verifier"] = verifier, ["redirect_uri"] = Redirect }));
            if (await Authenticate(pipe, _pass!.Access)) return true;
            Phase(DiscordPhase.Refused, "discord.refused");
        }
        catch (DiscordException e) when (e.Message.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase)) { Phase(DiscordPhase.Refused, "discord.redirect", Redirect); }
        catch (DiscordException e) when (e.Message.Contains("scope", StringComparison.OrdinalIgnoreCase)) { Phase(DiscordPhase.Refused, "discord.account"); }
        catch (DiscordException e) when (e.Message.Contains("access_denied")) { Phase(DiscordPhase.Refused, "discord.denied"); }
        catch (DiscordException e) { Phase(DiscordPhase.Refused, "discord.error", e.Message); }
        catch (TimeoutException) { Phase(DiscordPhase.Refused, "discord.denied"); }
        return false;
    }

    void Keep(DiscordPass? pass) => PassChanged?.Invoke(_pass = pass);

    async Task<bool> Authenticate(DiscordPipe pipe, string access)
    {
        try
        {
            var data = await pipe.Call("AUTHENTICATE", new JsonObject { ["access_token"] = access }, _stop.Token);
            _me = data.TryGetProperty("user", out var user) ? Id(user, "id") : 0;
            return true;
        }
        catch (DiscordException) { return false; }
    }

    async Task<DiscordPass> Token(Dictionary<string, string> form)
    {
        form["client_id"] = _client;
        HttpResponseMessage response;
        JsonElement body;
        try
        {
            response = await Http.PostAsync(_api + "/api/oauth2/token", new FormUrlEncodedContent(form), _stop.Token);
            body = await response.Content.ReadFromJsonAsync<JsonElement>(_stop.Token);
        }
        catch (HttpRequestException e) { throw new IOException(e.Message, e); }
        using (response)
        {
            if (!response.IsSuccessStatusCode) throw new DiscordException((int)response.StatusCode, $"{Text(body, "error")} {Text(body, "error_description")}".Trim());
            return new(_client, Text(body, "access_token")!, Text(body, "refresh_token"), DateTimeOffset.UtcNow.AddSeconds(Number(body, "expires_in")));
        }
    }

    static string Base64Url(byte[] x) => Convert.ToBase64String(x).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- the call -----------------------------------------------------------------------------------------------------

    void OnEvent(string name, JsonElement data)
    {
        switch (name)
        {
            case "VOICE_CHANNEL_SELECT": _ = Task.Run(SwitchSafely); break;
            case "VOICE_STATE_CREATE": Join(data); break;
            case "VOICE_STATE_UPDATE": Join(data); break;
            case "VOICE_STATE_DELETE": if (data.TryGetProperty("user", out var gone)) Forget(Id(gone, "id")); break;
            case "SPEAKING_START" or "SPEAKING_STOP":
                lock (_router) _router.Speaking(Id(data, "user_id"), name == "SPEAKING_START");
                break;
        }
    }

    async Task SwitchSafely()
    {
        try { await Switch(); }
        catch (Exception e) when (e is IOException or TimeoutException or DiscordException or OperationCanceledException or ObjectDisposedException) { _pipe?.Dispose(); }
    }

    /// <summary>Brings everything in line with the call the user is in right now.</summary>
    async Task Switch()
    {
        await _switching.WaitAsync(_stop.Token);
        try
        {
            if (_pipe is not { } pipe) return;
            var room = await pipe.Call("GET_SELECTED_VOICE_CHANNEL", null, _stop.Token);
            var id = Text(room, "id");
            if (id != _channel)
            {
                if (_channel is { } old)
                    foreach (var e in CallEvents)
                        try { await pipe.Call("UNSUBSCRIBE", new JsonObject { ["channel_id"] = old }, _stop.Token, e); } catch (DiscordException) { }
                EndCall();
                _channel = id;
                if (id != null)
                {
                    // Subscribing first means nobody can slip in between the list and the events.
                    foreach (var e in CallEvents) await pipe.Call("SUBSCRIBE", new JsonObject { ["channel_id"] = id }, _stop.Token, e);
                    room = await pipe.Call("GET_SELECTED_VOICE_CHANNEL", null, _stop.Token);
                    RoomChanged?.Invoke(await RoomName(pipe, room));
                    StartCapture(pipe.ProcessId);
                }
            }
            if (id == null) { Phase(DiscordPhase.Waiting, "discord.join"); return; }
            if (room.TryGetProperty("voice_states", out var states) && states.ValueKind == JsonValueKind.Array) foreach (var s in states.EnumerateArray()) Join(s);
            Phase(DiscordPhase.InCall, "status.listening");
        }
        finally { _switching.Release(); }
    }

    async Task<string> RoomName(DiscordPipe pipe, JsonElement room)
    {
        var name = Text(room, "name");
        var type = Number(room, "type");
        if (type is 1 or 3) return string.IsNullOrEmpty(name) ? type == 1 ? Texts.T("discord.direct") : Texts.T("discord.group") : name;
        try
        {
            if (Text(room, "guild_id") is { } guild && Text(await pipe.Call("GET_GUILD", new JsonObject { ["guild_id"] = guild }, _stop.Token), "name") is { Length: > 0 } server) return $"{server} · {name}";
        }
        catch (Exception e) when (e is DiscordException or TimeoutException) { }
        return name ?? Texts.T("discord.channel");
    }

    static ulong Id(JsonElement e, string name) => ulong.TryParse(Text(e, name), out var id) ? id : 0;

    static string? NameOf(JsonElement state, JsonElement user) => new[] { Text(state, "nick"), Text(user, "global_name"), Text(user, "username") }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

    void Join(JsonElement state)
    {
        if (!state.TryGetProperty("user", out var user) || Id(user, "id") is not (> 0 and var id)) return;
        if (id == _me)
        {
            if (state.TryGetProperty("voice_state", out var v)) SelfMuted?.Invoke(new[] { "mute", "self_mute", "deaf", "self_deaf" }.Any(k => v.TryGetProperty(k, out var on) && on.ValueKind == JsonValueKind.True));
            if (NameOf(state, user) is { } mine) SelfNamed?.Invoke(mine);
            return;
        }
        lock (_members) if (!_members.Add(id)) return;
        var name = NameOf(state, user) ?? Texts.T("discord.user", id % 10000);
        var picture = Text(user, "avatar") is { Length: > 0 } hash ? $"https://cdn.discordapp.com/avatars/{id}/{hash}.png?size=64" : null;
        lock (_router) _router.Place(id);
        MemberJoined?.Invoke(new Member(id, name, picture, user.TryGetProperty("bot", out var bot) && bot.ValueKind == JsonValueKind.True));
    }

    void Forget(ulong id)
    {
        lock (_members) if (!_members.Remove(id)) return;
        lock (_router) _router.Remove(id);
        MemberLeft?.Invoke(id);
    }

    void StartCapture(int discord)
    {
        // The very Discord we talk to, so that a second one (Canary, PTB) cannot be mistaken for it.
        _capture = new AudioCapture(AudioCapture.Kind.App, null, _sound.Push, process: ProcessTree.Root(discord, ProcessTree.Snapshot()));
        _capture.StatusChanged += s => { if (s != null) PhaseChanged?.Invoke(DiscordPhase.InCall, s); };
    }

    void EndCall()
    {
        if (_capture is { } c) { _capture = null; c.Dispose(); }
        ulong[] all;
        lock (_members) all = [.. _members];
        foreach (var id in all) Forget(id);
        lock (_router) _router.Clear();
        if (_channel != null) RoomChanged?.Invoke(null);
        _channel = null;
    }

    void Leave()
    {
        EndCall();
        _pipe?.Dispose();
        _pipe = null;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await Task.WhenAll(_loop ?? Task.CompletedTask, _sound.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { return; }
        lock (_router) { _router.Close(); _prints.Dispose(); }
    }
}
