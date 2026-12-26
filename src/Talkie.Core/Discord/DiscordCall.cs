using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Talkie.Audio;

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
    readonly Channel<(short[] Pcm, int Length)> _sound = Channel.CreateBounded<(short[], int)>(new BoundedChannelOptions(300) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    readonly VoicePrints _prints;
    readonly VoiceRouter _router;
    readonly Dictionary<ulong, string> _people = [];
    readonly HashSet<ulong> _shown = [];
    Task? _looking, _hearing;
    AudioCapture? _capture;
    int _listeningTo;
    string? _room;
    bool _muted, _raised, _quiet = true;
    long _unreadSince;
    volatile bool _live;
    (DiscordPhase, string) _phase;

    public event Action<DiscordPhase, string>? PhaseChanged;
    public event Action<string?>? RoomChanged;
    public event Action<Member>? MemberJoined;
    public event Action<ulong>? MemberLeft;
    public event Action<ulong, ulong>? Recognised;
    public event Action<ulong, ulong>? Named;
    public event Action<bool>? SelfMuted;
    /// <summary>The window does not say which of the names is the user's.</summary>
    public event Action<string>? SelfNamed { add { } remove { } }
    public event VoiceHandler? VoiceReceived;

    public string? Advice => _live || _room == null || _people.Count == 1 ? null : "Discord arkada kaldı. Kişileri seslerinden tanıyorum; pencerenin bir kenarı görünürse daha hızlı ve kesin olur.";

    /// <param name="only">Follows this process instead of Discord, for tests.</param>
    public DiscordCall(string assets, int only = 0)
    {
        (_assets, _only) = (assets, only);
        _prints = new VoicePrints(Path.Combine(assets, "voiceprint.onnx"));
        _router = new VoiceRouter(_prints);
        _router.VoiceReceived += (user, pcm) => VoiceReceived?.Invoke(user, pcm);
        _router.Named += (slot, user) => Named?.Invoke(slot, user);
        _router.StrangerHeard += id => Show(id, $"Bilinmeyen {id}");
        _router.Recognised += (stranger, user) => { Recognised?.Invoke(stranger, user); Hide(stranger); };
        // The user under a server nickname, or somebody they muted: a sign without any sound.
        _router.SilentChanged += (id, silent) => { if (silent) Hide(id); else if (_people.TryGetValue(id, out var name)) Show(id, name); };
    }

    public void Start(Task? after = null)
    {
        _looking ??= Task.Factory.StartNew(() => { after?.Wait(); Look(); }, TaskCreationOptions.LongRunning);
        _hearing ??= Task.Run(Hear);
    }

    /// <summary>The user says who a makeshift name really is.</summary>
    public void Identify(ulong stranger, ulong user) { lock (_router) _router.Merge(stranger, user); }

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
                if (_room != null) pause = !view.Live ? 300 : _router.Busy ? 40 : 250;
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

    void Tell(DiscordPhase phase, string text) { if (_phase != (phase, text)) { _phase = (phase, text); PhaseChanged?.Invoke(phase, text); } }

    void Apply(CallView view, DiscordWindow window)
    {
        if (view.ProcessId == 0) { End(); Tell(DiscordPhase.NoDiscord, "Discord açık değil. Açıldığında kendiliğinden bağlanırım."); return; }
        if (!view.Readable)
        {
            End();
            var now = Environment.TickCount64;
            if (_unreadSince == 0) _unreadSince = now;
            // Discord prepares its page for reading only while it is on screen, so it is shown once behind Talkie.
            if (now - _unreadSince > 800 && !_raised) { _raised = true; window.Raise(); }
            if (now - _unreadSince > 2500)
                Tell(DiscordPhase.Hidden, view.Shown && now - _unreadSince > 15000
                    ? "Discord penceresi okunamadı. Ayarlar sayfası açıksa kapat. Sürerse Masaüstü kipinde Discord'u seç: herkes tek ses olarak çevrilir."
                    : "Discord penceresini bir kez öne getir. Sonra oyuna ya da başka pencereye geçebilirsin.");
            return;
        }
        _unreadSince = 0;
        if (view.Room == null) { End(); Tell(DiscordPhase.Waiting, "Discord'da bir ses kanalına ya da aramaya gir."); return; }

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
        }
        Tell(DiscordPhase.InCall, "Dinleniyor");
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
            _router.Live = _live = false;
        }
        _room = null;
        RoomChanged?.Invoke(null);
    }

    // ---- ears --------------------------------------------------------------------------------------------------------

    void OnSound(ReadOnlySpan<short> pcm)
    {
        var copy = ArrayPool<short>.Shared.Rent(pcm.Length);
        pcm.CopyTo(copy);
        _sound.Writer.TryWrite((copy, pcm.Length));
        // The first sound after a pause: look at once who it is.
        var quiet = pcm.IndexOfAnyExceptInRange((short)-150, (short)150) < 0;
        if (_quiet && !quiet) _wake.Set();
        _quiet = quiet;
    }

    async Task Hear()
    {
        try
        {
            await foreach (var (pcm, length) in _sound.Reader.ReadAllAsync(_stop.Token))
            {
                lock (_router) _router.Push(pcm.AsSpan(0, length));
                ArrayPool<short>.Shared.Return(pcm);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await Task.WhenAll(_looking ?? Task.CompletedTask, _hearing ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { return; }
        _prints.Dispose();
        _wake.Dispose();
    }
}
