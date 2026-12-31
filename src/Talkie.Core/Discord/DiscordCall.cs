using System.Runtime.InteropServices;
using Talkie.Audio;
using Talkie.Voices;

namespace Talkie.Discord;

/// <summary>
/// Follows the user's Discord call without any set-up, sign-in or change to Discord: names and speaking signs are read
/// from Discord's window, the sound is what Discord plays on this computer, and voices are recognised while the window
/// is out of sight.
/// </summary>
public sealed class DiscordCall : IDiscordSource
{
    readonly string _assets;
    readonly int _only;
    readonly CancellationTokenSource _stop = new();
    readonly AutoResetEvent _wake = new(false);
    readonly VoicePrints _prints;
    readonly VoiceRouter _router;
    readonly Feed _sound;
    readonly Dictionary<ulong, string> _people = [];
    readonly HashSet<ulong> _shown = [];
    Task? _looking;
    AudioCapture? _capture;
    int _listeningTo;
    string? _room;
    bool _muted, _raised, _quiet = true;
    long _unreadSince, _fresh;
    volatile bool _live;
    (DiscordPhase Phase, string Key) _told = (DiscordPhase.Offline, "");

    public event Action<DiscordPhase, Phrase>? PhaseChanged;
    public event Action<string?>? RoomChanged;
    public event Action<Member>? MemberJoined;
    public event Action<ulong>? MemberLeft;
    public event Action<ulong, ulong>? Recognised;
    public event Action<ulong, ulong>? Named;
    public event Action<ulong, bool>? Waiting;
    public event Action<ulong, int>? TakenBack;
    public event Action<bool>? SelfMuted;
    /// <summary>The window does not say which of the names is the user's.</summary>
    public event Action<string>? SelfNamed { add { } remove { } }
    public event VoiceHandler? VoiceReceived;

    public Phrase? Advice => _live || _room == null || _people.Count == 1 ? null : new("discord.behind");

    /// <param name="only">Follows this process instead of Discord, for tests.</param>
    public DiscordCall(string assets, Apart? apart = null, int only = 0)
    {
        (_assets, _only) = (assets, only);
        _prints = new VoicePrints(Path.Combine(assets, "voiceprint.onnx"));
        _router = new VoiceRouter(_prints, apart);
        _sound = new(_router);
        _router.VoiceReceived += (user, pcm) => VoiceReceived?.Invoke(user, pcm);
        _router.Named += (slot, user) => Named?.Invoke(slot, user);
        _router.Waiting += (user, on) => Waiting?.Invoke(user, on);
        _router.TakenBack += (user, samples) => TakenBack?.Invoke(user, samples);
        _router.StrangerHeard += id => Show(id, Texts.T("discord.stranger", id));
        _router.Recognised += (stranger, user) => { Recognised?.Invoke(stranger, user); Hide(stranger); };
        // The user under a server nickname, or somebody they muted: a sign without any sound.
        _router.SilentChanged += (id, silent) => { if (silent) Hide(id); else if (_people.TryGetValue(id, out var name)) Show(id, name); };
    }

    public void Start(Task? after = null) => _looking ??= Task.Factory.StartNew(() => { after?.Wait(); Look(); }, TaskCreationOptions.LongRunning);

    public void Identify(ulong stranger, ulong user) { lock (_router) _router.Identify(stranger, user); }
    public void Correct(ulong from, ulong to, long since, long until) { lock (_router) _router.Correct(from, to, since, until); }

    void Show(ulong id, string name) { if (_shown.Add(id)) MemberJoined?.Invoke(new Member(id, name, null, false)); }
    void Hide(ulong id) { if (_shown.Remove(id)) MemberLeft?.Invoke(id); }

    // ---- eyes --------------------------------------------------------------------------------------------------------

    void Look()
    {
        DiscordWindow? window = null;
        var signals = new[] { _stop.Token.WaitHandle, _wake };
        while (!_stop.IsCancellationRequested)
        {
            var pause = 500;
            try
            {
                window ??= new DiscordWindow(Path.Combine(_assets, "discord.json"), _only);
                var view = window.Look();
                Apply(view, window);
                if (view.Fresh) _fresh = Environment.TickCount64;
                if (_room != null) pause = !view.Live && Environment.TickCount64 - _fresh > 2500 ? 300 : _router.Busy ? 40 : 250;
            }
            catch (Exception e) when (e is COMException or InvalidCastException)
            {
                window?.Dispose();
                window = null;
                pause = 1500;
            }
            WaitHandle.WaitAny(signals, pause);
        }
        window?.Dispose();
        End();
    }

    void Tell(DiscordPhase phase, string key) { if (_told != (phase, key)) { _told = (phase, key); PhaseChanged?.Invoke(phase, new(key)); } }

    void Apply(CallView view, DiscordWindow window)
    {
        if (view.ProcessId == 0) { End(); Tell(DiscordPhase.NoDiscord, "discord.closed"); return; }
        if (!view.Readable)
        {
            End();
            var now = Environment.TickCount64;
            if (_unreadSince == 0) _unreadSince = now;
            // Discord prepares its page for reading only while it is on screen, so it is shown once behind Talkie.
            if (now - _unreadSince > 800 && !_raised) { _raised = true; window.Raise(); }
            if (now - _unreadSince > 2500)
                Tell(DiscordPhase.Hidden, view.Shown && now - _unreadSince > 15000
                    ? "discord.unreadable"
                    : "discord.show");
            return;
        }
        _unreadSince = 0;
        if (view.Room == null) { End(); Tell(DiscordPhase.Waiting, "discord.join"); return; }

        if (view.Room != _room) RoomChanged?.Invoke(_room = view.Room);
        if (_listeningTo != view.ProcessId)
        {
            Deafen();
            _listeningTo = view.ProcessId;
            _capture = new AudioCapture(AudioCapture.Kind.App, null, OnSound, process: view.ProcessId);
        }
        if (view.Muted != _muted) SelfMuted?.Invoke(_muted = view.Muted);
        lock (_router)
        {
            if (view.People is { } people)
            {
                var ids = people.Select(p => Id(p.Name)).ToHashSet();
                foreach (var gone in _people.Keys.Where(k => !ids.Contains(k)).ToList()) { _people.Remove(gone); _router.Remove(gone); Hide(gone); }
                foreach (var (name, _) in people) if (_people.TryAdd(Id(name), name)) { _router.Place(Id(name)); Show(Id(name), name); }
            }
            _router.Live = _live = view.Live;
            if (view.Live) foreach (var (name, speaking) in view.People!) _router.Speaking(Id(name), speaking);
            else if (view.Fresh) _router.Glimpse([.. view.People!.Where(p => p.Speaking).Select(p => Id(p.Name))]);
        }
        Tell(DiscordPhase.InCall, "status.listening");
    }

    /// <summary>A lasting number for a name, so that language choices are found again. Small numbers are strangers.</summary>
    public static ulong Id(string name)
    {
        var h = 14695981039346656037UL;
        foreach (var c in name) h = (h ^ c) * 1099511628211UL;
        return h | 1UL << 63;
    }

    void Deafen()
    {
        if (_capture is { } c) _ = Task.Run(c.Dispose);
        (_capture, _listeningTo) = (null, 0);
    }

    void End()
    {
        if (_room == null) return;
        Deafen();
        lock (_router)
        {
            foreach (var id in _shown.Concat(_people.Keys).ToHashSet()) { _router.Remove(id); Hide(id); }
            _people.Clear();
            _router.Clear();
            _router.Live = _live = false;
        }
        _room = null;
        RoomChanged?.Invoke(null);
    }

    // ---- ears --------------------------------------------------------------------------------------------------------

    void OnSound(ReadOnlySpan<short> pcm)
    {
        _sound.Push(pcm);
        // The first sound after a pause: look at once who it is.
        var quiet = pcm.IndexOfAnyExceptInRange((short)-150, (short)150) < 0;
        if (_quiet && !quiet) _wake.Set();
        _quiet = quiet;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await Task.WhenAll(_looking ?? Task.CompletedTask, _sound.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { return; }
        lock (_router) { _router.Close(); _prints.Dispose(); }
        _wake.Dispose();
    }
}
