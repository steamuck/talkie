using System.IO;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Ipc;
using Talkie.Voices;

namespace Talkie.Model;

public sealed partial class Session
{
    IDiscordSource? _discord;
    /// <summary>The previous Discord connection saying goodbye.</summary>
    Task _leaving = Task.CompletedTask;
    DesktopSound? _desktop;
    AudioCapture? _mic, _played;
    SpeechPlayer? _headphones, _cable;
    // Read on audio threads, replaced as a whole on the window's thread.
    volatile Dictionary<ulong, int> _voiceTracks = [];
    /// <summary>Where the sound of every program goes.</summary>
    volatile Dictionary<string, AudioCapture.DataHandler> _programSounds = [];
    /// <summary>Muted in Discord means nobody is meant to hear it, so Talkie does not listen either.</summary>
    volatile bool _selfMuted;
    string? _selfName;
    string _room = "";
    DiscordPhase _phase;
    Phrase? _advice, _discordText;
    double _desktopLevel, _mineLevel;

    /// <summary>Name of the call, empty outside of one.</summary>
    public string Room { get => _room; private set => Set(ref _room, value); }
    public DiscordPhase Phase { get => _phase; private set => Set(ref _phase, value); }
    public Phrase? DiscordText { get => _discordText; private set => Set(ref _discordText, value); }
    /// <summary>What stands in the way of the best result in this call.</summary>
    public Phrase? Advice { get => _advice; private set => Set(ref _advice, value); }
    public double DesktopLevel { get => _desktopLevel; private set => Set(ref _desktopLevel, value); }
    public double MineLevel { get => _mineLevel; private set => Set(ref _mineLevel, value); }

    // ---- programs ------------------------------------------------------------------------------------------------------

    void StartDesktop()
    {
        if (_desktop != null || _demo != null) return;
        foreach (var p in Programs) Introduce(p);
        Split();
        var desktop = new DesktopSound((exe, pcm) => { if (_programSounds.TryGetValue(exe, out var hear)) hear(pcm); }, Settings.Wanted());
        _desktop = desktop;
        desktop.Changed += apps => _ui.BeginInvoke(() => { if (_desktop == desktop) ShowPrograms(apps); });
    }

    void StopDesktop()
    {
        if (_desktop is not { } d) return;
        _desktop = null;
        // Audio devices can take a moment to let go; the window does not wait for them.
        _ = Task.Run(d.Dispose);
        foreach (var p in Programs) RemovePerson(p);
        MapPrograms();
    }

    void MapPrograms() => _programSounds = Programs.Where(p => !p.Muted && _byTrack.ContainsKey(p.Track)).ToDictionary(Exe, p => _mixes.Find(m => m.Program == p)?.Feed is { } feed ? feed.Push : new AudioCapture.DataHandler(pcm => { if (_ready) _engine?.SendAudio(p.Track, pcm); }), StringComparer.OrdinalIgnoreCase);

    // ---- microphone ----------------------------------------------------------------------------------------------------

    void StopMic()
    {
        foreach (var c in new[] { _mic, _played }) if (c != null) _ = Task.Run(c.Dispose);
        (_mic, _played) = (null, null);
        if (Me is not { } me) return;
        Me = null;
        RemovePerson(me);
    }

    void RestartMic()
    {
        StopMic();
        // Outside a call there is nobody to translate for, unless some other program is used to talk.
        if (!IsActive || !Settings.HearMe || _demo != null || Settings.HearDiscord && Room.Length == 0) return;
        if (Settings.Route == OutgoingRoute.Cable && AudioDevices.Cable() is { } cable && AudioDevices.InputName(Settings.MicrophoneId)?.Contains(cable.Microphone, StringComparison.OrdinalIgnoreCase) == true)
        {
            Notice = new("notice.loop");
            return;
        }
        Me = AddPerson(MicTrack, "me", MyName, null, Origin.Me);
        // Whoever uses loudspeakers would otherwise see the words of the others once more as their own.
        var gate = new EchoGate();
        _played = new AudioCapture(AudioCapture.Kind.Speakers, null, gate.Played);
        void Send(ReadOnlySpan<short> pcm) => _engine?.SendAudio(MicTrack, pcm);
        _mic = new AudioCapture(AudioCapture.Kind.Microphone, Settings.MicrophoneId, pcm => { if (_ready && !_selfMuted) gate.Heard(pcm, Send); });
        _mic.StatusChanged += s => _ui.BeginInvoke(() => { if (s != null) Notice = s; });
    }

    // ---- discord -------------------------------------------------------------------------------------------------------

    /// <summary>Stands in for Discord during tests: pipe number and web address, or a process whose window is read.</summary>
    public (int Pipe, string Api)? TestDiscord { get; set; }
    public int TestWindow { get; set; }

    void StartDiscord()
    {
        if (_discord != null) return;
        IDiscordSource d;
        var assets = Path.Combine(Paths.Root, "assets");
        if (Settings.DiscordByApp || TestDiscord != null)
        {
            var link = new DiscordLink(Settings.DiscordApp ?? "", Settings.Pass, assets, _apart, TestDiscord?.Pipe, TestDiscord?.Api ?? "https://discord.com");
            link.PassChanged += pass => _ui.BeginInvoke(() => { Settings.Pass = pass; Settings.Save(); });
            d = link;
        }
        else
        {
            d = new DiscordCall(assets, _apart, TestWindow);
            _mixes.Add(_call = new(FirstLine, new(FirstLine, "", "…", null, Tint.Nobody, Origin.Discord), _byUser));
            OpenLines(_call);
        }
        _discord = d;
        var call = _call;
        void OnUi(Action a) => _ui.BeginInvoke(() => { if (_discord == d) a(); });
        int? Track(ulong id) => VoiceRouter.IsSlot(id) ? call?.Track(id) : _voiceTracks.TryGetValue(id, out var own) ? own : null;
        _selfMuted = false;
        d.PhaseChanged += (phase, text) => OnUi(() =>
        {
            (Phase, DiscordText) = (phase, text);
            if (phase == DiscordPhase.BadApp) Settings.DiscordApp = null; // brings the input box back
            if (phase is not (DiscordPhase.Refused or DiscordPhase.BadApp)) return;
            Settings.Save();
            // The other sources go on.
            if (Settings.HearDesktop) { StopDiscord(); Notice = text; } else Fail(text);
        });
        d.RoomChanged += room => OnUi(() => { Room = room ?? ""; _selfMuted &= room != null; RestartMic(); });
        d.MemberJoined += m => OnUi(() =>
        {
            // Music bots only sing.
            if (m.IsBot) return;
            _byUser[m.Id] = AddPerson(_nextTrack++, "discord:" + m.Id, m.Name, m.AvatarUrl, Origin.Discord);
            RebuildVoiceMap();
        });
        d.MemberLeft += id => OnUi(() => { if (_byUser.Remove(id, out var p)) { RemovePerson(p); RebuildVoiceMap(); } });
        d.Recognised += (stranger, user) => OnUi(() => { if (call != null) Recognised(call, stranger, user); });
        d.Named += (turn, user) =>
        {
            if (call == null) return;
            if (user == 0) OpenLine(call, call.Track(turn), null, true);
            OnUi(() => Named(call, turn, user));
        };
        // In step with the sound, which goes the same way.
        d.Waiting += (user, on) => { if (Track(user) is { } track) _engine?.Send(new Hold(track, on)); };
        d.TakenBack += (user, samples) => { if (_ready && Track(user) is { } track) _engine?.Send(new TakeBack(track, samples)); };
        d.SelfMuted += muted => _selfMuted = muted;
        d.SelfNamed += name => OnUi(() => { _selfName = name; if (Me is { } me) me.Name = MyName; });
        // Straight from the audio thread to the engine: nothing waits for the window.
        d.VoiceReceived += (user, pcm) => { if (_ready && Track(user) is { } track) _engine?.SendAudio(track, pcm); };
        d.Start(_leaving);
    }

    void StopDiscord()
    {
        if (_discord is not { } d) return;
        _discord = null;
        _leaving = Task.Run(async () => await d.DisposeAsync());
        foreach (var p in People.ToArray()) RemovePerson(p);
        if (_call is { } call) Unmix(call);
        _call = null;
        _byUser.Clear();
        RebuildVoiceMap();
        _selfMuted = false;
        (Phase, Room, DiscordText, Advice) = (DiscordPhase.Offline, "", null, null);
    }

    void RebuildVoiceMap() => _voiceTracks = _byUser.Where(p => !p.Value.Muted).ToDictionary(p => p.Key, p => p.Value.Track);

    // ---- synthetic speech -----------------------------------------------------------------------------------------------

    void OnSpeech(int track, int rate, short[] pcm)
    {
        if (track == MicTrack && Settings.Route == OutgoingRoute.Cable)
        {
            if (AudioDevices.Cable() is not { } cable) { Notice = new("notice.nocable"); return; }
            if (_cable == null) { _cable = new SpeechPlayer(cable.Id); _cable.Failed += t => _ui.BeginInvoke(() => Notice = t); }
            _cable.Play(pcm, rate);
            return;
        }
        if (_headphones == null) { _headphones = new SpeechPlayer(Settings.HeadphonesId); _headphones.Failed += t => _ui.BeginInvoke(() => Notice = t); }
        _headphones.Volume = (float)Settings.SpeechVolume;
        _headphones.Play(pcm, rate);
    }

    public bool CanPreviewVoice => _ready && Report?.Voice == true;

    public void PreviewVoice()
    {
        var first = Settings.Chosen.FirstOrDefault() ?? Settings.TheirLanguage;
        var language = SpeechSynthesizer.Supports(first) ? first : "en";
        _engine?.Send(new Say(0, Texts.In(language, "voice.sample"), language, Settings.MyVoice));
    }
}
