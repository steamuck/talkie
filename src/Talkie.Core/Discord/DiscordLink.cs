using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Talkie.Audio;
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
    static readonly string[] Scopes = ["rpc", "identify", "rpc.voice.read", "rpc.voice.write"];
    static readonly string[] CallEvents = ["VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP"];
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    readonly string _client, _api;
    readonly int? _onlyPipe;
    readonly bool _spread;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _switching = new(1);
    readonly Dictionary<ulong, (Member Member, int Place, double Left, double Right)> _members = [];
    readonly VoiceSplitter _splitter;
    DiscordPass? _pass;
    DiscordPipe? _pipe;
    AudioCapture? _capture;
    Task? _loop;
    string? _channel;
    ulong _me;
    bool _panRefused;

    public event Action<DiscordPhase, string>? PhaseChanged;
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

    /// <summary>False when voices cannot be told apart while several people speak at once.</summary>
    public bool Separates => !_panRefused && _splitter.Separates;
    public string? Advice => _spread && !Separates ? "Discord sesleri sağa sola yerleştirmedi. Aynı anda konuşanların bazı kelimeleri kaybolabilir." : null;
    /// <summary>Names are always known here.</summary>
    public event Action<ulong, ulong>? Recognised { add { } remove { } }
    public event Action<ulong, ulong>? Named { add { } remove { } }

    /// <param name="spread">Gives everybody a place between left and right, which is what makes simultaneous voices separable.</param>
    /// <param name="testPipe">Connects to this pipe number only, with <paramref name="api"/> in place of Discord's web address.</param>
    public DiscordLink(string clientId, DiscordPass? pass, bool spread, int? testPipe = null, string api = "https://discord.com")
    {
        (_client, _spread, _onlyPipe, _api) = (clientId.Trim(), spread, testPipe, api);
        _pass = pass?.ClientId == _client ? pass : null;
        _splitter = new VoiceSplitter((user, pcm) => VoiceReceived?.Invoke(user, pcm));
    }

    public static bool IsClientId(string text) => text.Trim() is { Length: >= 17 and <= 20 } t && t.All(char.IsAsciiDigit);

    /// <summary>
    /// Loudness left and right for the n-th person. The first one stays in the middle, so a call between two sounds as
    /// always; the quieter side never drops by more than 7 dB.
    /// </summary>
    public static (double Left, double Right) Pan(int place)
    {
        var x = 0.0;
        if (place > 0)
        {
            // 1, -1, 1/2, -1/2, 3/4, -3/4, 1/4, -1/4, ... : newcomers never move anybody else.
            var pair = (place - 1) / 2;
            var level = pair == 0 ? 0 : (int)Math.Log2(pair) + 1;
            x = pair == 0 ? 1 : 1 - (2 * (pair - (1 << level - 1)) + 1) / (double)(1 << level);
            if (place % 2 == 0) x = -x;
        }
        const double edge = .45;
        var angle = Math.PI / 4 + x * (Math.PI / 4 - Math.Atan(edge));
        double left = Math.Cos(angle), right = Math.Sin(angle), loud = Math.Max(left, right);
        return (left / loud, right / loud);
    }

    /// <param name="after">An earlier connection that still has to let go of Discord's voice settings.</param>
    public void Start(Task? after = null) => _loop ??= Task.Run(async () => { if (after != null) await after; await Run(); });

    void Phase(DiscordPhase phase, string text) => PhaseChanged?.Invoke(phase, text);

    async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Phase(DiscordPhase.Connecting, "Discord'a bağlanılıyor");
                var pipe = _pipe = await Connect(_client, _onlyPipe, _stop.Token);
                if (pipe == null) Phase(DiscordPhase.NoDiscord, "Discord masaüstü uygulaması kapalı. Açılınca kendiliğinden bağlanır.");
                else
                {
                    if (!await SignIn(pipe)) { await Leave(); return; }
                    pipe.Event += OnEvent;
                    await pipe.Call("SUBSCRIBE", null, _stop.Token, "VOICE_CHANNEL_SELECT");
                    await Switch();
                    await pipe.Closed.WaitAsync(_stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (DiscordException e) when (e.Code == 4000) { Phase(DiscordPhase.BadApp, "Discord bu uygulama numarasını tanımadı. Geliştirici sayfasındaki Application ID'yi kopyala."); return; }
            catch (Exception e) when (e is IOException or TimeoutException or DiscordException or ObjectDisposedException or JsonException) { Phase(DiscordPhase.Connecting, "Discord bağlantısı koptu, yeniden deneniyor"); }
            await Leave();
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

        Phase(DiscordPhase.Consent, "Discord penceresinde Talkie'ye izin ver");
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
            Phase(DiscordPhase.Refused, "Discord izni kabul etmedi. Yeniden dene.");
        }
        catch (DiscordException e) when (e.Message.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase)) { Phase(DiscordPhase.Refused, $"Geliştirici sayfasında OAuth2 > Redirects bölümüne {Redirect} ekleyip kaydet, sonra yeniden dene."); }
        catch (DiscordException e) when (e.Message.Contains("scope", StringComparison.OrdinalIgnoreCase)) { Phase(DiscordPhase.Refused, "Discord izin vermedi. Uygulamayı, Discord'da açık olan hesapla oluşturman gerekir."); }
        catch (DiscordException e) when (e.Message.Contains("access_denied")) { Phase(DiscordPhase.Refused, "Discord'da izin vermedin. Yeniden denemek için Başlat'a bas."); }
        catch (DiscordException e) { Phase(DiscordPhase.Refused, "Discord'da izin verilmedi: " + e.Message); }
        catch (TimeoutException) { Phase(DiscordPhase.Refused, "Discord'da izin verilmedi. Yeniden denemek için Başlat'a bas."); }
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
                _splitter.Speaking(Id(data, "user_id"), name == "SPEAKING_START");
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
            if (id == null) { Phase(DiscordPhase.Waiting, "Hazır. Bir ses kanalına ya da aramaya girince başlar."); return; }
            if (room.TryGetProperty("voice_states", out var states) && states.ValueKind == JsonValueKind.Array) foreach (var s in states.EnumerateArray()) Join(s);
            Phase(DiscordPhase.InCall, "Dinleniyor");
        }
        finally { _switching.Release(); }
    }

    async Task<string> RoomName(DiscordPipe pipe, JsonElement room)
    {
        var name = Text(room, "name");
        var type = Number(room, "type");
        if (type is 1 or 3) return string.IsNullOrEmpty(name) ? type == 1 ? "Özel arama" : "Grup araması" : name;
        try
        {
            if (Text(room, "guild_id") is { } guild && Text(await pipe.Call("GET_GUILD", new JsonObject { ["guild_id"] = guild }, _stop.Token), "name") is { Length: > 0 } server) return $"{server} · {name}";
        }
        catch (Exception e) when (e is DiscordException or TimeoutException) { }
        return name ?? "Ses kanalı";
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
        Member member;
        (double Left, double Right) pan;
        lock (_members)
        {
            if (_members.ContainsKey(id)) return;
            var name = NameOf(state, user) ?? "Kullanıcı " + id % 10000;
            var picture = Text(user, "avatar") is { Length: > 0 } hash ? $"https://cdn.discordapp.com/avatars/{id}/{hash}.png?size=64" : null;
            member = new Member(id, name, picture, user.TryGetProperty("bot", out var bot) && bot.ValueKind == JsonValueKind.True);
            var place = 0;
            while (_members.Values.Any(m => m.Place == place)) place++;
            pan = _spread ? Pan(place) : (1, 1);
            var (left, right) = state.TryGetProperty("pan", out var p) ? (Amount(p, "left"), Amount(p, "right")) : (1, 1);
            _members[id] = (member, place, left, right);
        }
        _splitter.Place(id, pan.Left, pan.Right);
        if (_spread) _ = SetPan(id, pan.Left, pan.Right);
        MemberJoined?.Invoke(member);

        static double Amount(JsonElement p, string side) => p.TryGetProperty(side, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 1;
    }

    async Task SetPan(ulong user, double left, double right)
    {
        try { await _pipe!.Call("SET_USER_VOICE_SETTINGS", new JsonObject { ["user_id"] = user.ToString(), ["pan"] = new JsonObject { ["left"] = Math.Round(left, 4), ["right"] = Math.Round(right, 4) } }, _stop.Token); }
        // Another program may hold Discord's voice settings. Voices then stay in the middle and are told apart one at a time.
        catch (DiscordException) { _panRefused = true; _splitter.Place(user, 1, 1); }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException or NullReferenceException) { }
    }

    void Forget(ulong id)
    {
        lock (_members) if (!_members.Remove(id)) return;
        _splitter.Remove(id);
        MemberLeft?.Invoke(id);
    }

    void StartCapture(int discord)
    {
        // The very Discord we talk to, so that a second one (Canary, PTB) cannot be mistaken for it.
        _capture = new AudioCapture(AudioCapture.Kind.App, null, _splitter.Push, stereo: true, ProcessTree.Root(discord, ProcessTree.Snapshot()));
        _capture.StatusChanged += s => { if (s != null) Phase(DiscordPhase.InCall, s); };
    }

    void EndCall()
    {
        if (_capture is { } c) { _capture = null; c.Dispose(); }
        ulong[] all;
        lock (_members) all = [.. _members.Keys];
        foreach (var id in all) Forget(id);
        if (_channel != null) RoomChanged?.Invoke(null);
        _channel = null;
        _panRefused = false;
    }

    async Task Leave()
    {
        // Discord resets these by itself when the connection ends; doing it as well also covers a Discord that does not.
        List<(ulong Id, double Left, double Right)> moved;
        lock (_members) moved = _spread ? [.. _members.Select(m => (m.Key, m.Value.Left, m.Value.Right))] : [];
        if (_pipe is { Closed.IsCompleted: false } pipe)
            try { await Task.WhenAll(moved.Select(m => pipe.Call("SET_USER_VOICE_SETTINGS", new JsonObject { ["user_id"] = m.Id.ToString(), ["pan"] = new JsonObject { ["left"] = m.Left, ["right"] = m.Right } }, CancellationToken.None, seconds: 2))); }
            catch (Exception e) when (e is IOException or TimeoutException or DiscordException or ObjectDisposedException) { }
        EndCall();
        _pipe?.Dispose();
        _pipe = null;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop != null) try { await _loop.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
    }
}
