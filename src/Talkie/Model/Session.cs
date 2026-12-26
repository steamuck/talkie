using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using Talkie.Models;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Ipc;

namespace Talkie.Model;

public enum RunState { Stopped, Starting, Running, Failed }

/// <summary>Connects sources, engine and window. Lives on the window's thread; background events are marshalled here.</summary>
public sealed class Session : Observable, IDisposable
{
    const int IncomingTrack = 1, MicTrack = 2, FirstSlotTrack = 10, FirstMemberTrack = 100, MaxLines = 400;
    static readonly Color[] Palette = [.. ((string[])["#7CC4FF", "#FF9E6B", "#8EE08A", "#F58BC4", "#C7A6FF", "#5FD9D0", "#FF8A8A", "#C3D96A"]).Select(c => (Color)ColorConverter.ConvertFromString(c))];
    static readonly Color MyColor = (Color)ColorConverter.ConvertFromString("#F2F0E6");

    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<int, Person> _byTrack = [];
    readonly Dictionary<ulong, Person> _byUser = [];
    readonly Dictionary<long, LineView> _byId = [];

    /// <summary>A line of speech that is written down while its speaker is still being recognised.</summary>
    sealed class Slot(int track)
    {
        public readonly Person Nobody = new(track, "", "…", null, Color.FromRgb(0x8A, 0x8F, 0x8D), false);
        public Person? Who;
        public readonly List<LineView> Lines = [];
    }
    readonly Dictionary<int, Slot> _slots = [];
    readonly DispatcherTimer _tick;
    // Read on audio threads, replaced as a whole on the window's thread.
    volatile Dictionary<ulong, int> _voiceTracks = [];
    EngineClient? _engine;
    IDiscordSource? _discord;
    /// <summary>The previous Discord connection putting everybody's voice back in the middle.</summary>
    Task _leaving = Task.CompletedTask;
    AudioCapture? _incoming, _mic, _played;
    SpeechPlayer? _headphones, _cable;
    CancellationTokenSource? _demo;
    int _nextTrack = FirstMemberTrack, _crashes;
    /// <summary>In which order people were first met. Colour and voice follow from it, so they survive a restart or somebody leaving and coming back.</summary>
    readonly Dictionary<string, int> _places = [];
    long _lastCrash;
    TimeSpan _cpuMark;
    long _cpuAt;
    bool _ready, _forceCpu;

    RunState _state;
    string _status = "Hazır", _load = "", _room = "";
    string? _notice, _advice, _selfName;
    string _mineHint = "";
    string[] _into = [];
    double _level;
    DiscordPhase _phase;

    public Settings Settings { get; }
    public ObservableCollection<Person> People { get; } = [];
    public ObservableCollection<LineView> Lines { get; } = [];
    /// <summary>Lines currently on the overlay, oldest first.</summary>
    public ObservableCollection<LineView> OverlayLines { get; } = [];

    public RunState State { get => _state; private set { if (Set(ref _state, value)) { Raise(nameof(IsActive)); Raise(nameof(IsStopped)); } } }
    public bool IsActive => State is RunState.Starting or RunState.Running;
    public bool IsStopped => !IsActive;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string LoadText { get => _load; private set => Set(ref _load, value); }
    public string Room { get => _room; private set => Set(ref _room, value); }
    public string? Notice { get => _notice; private set => Set(ref _notice, value); }
    /// <summary>What stands in the way of the best result in this call.</summary>
    public string? Advice { get => _advice; private set => Set(ref _advice, value); }
    /// <summary>What happens to the user's own words right now.</summary>
    public string MineHint { get => _mineHint; private set => Set(ref _mineHint, value); }
    public DiscordPhase Phase { get => _phase; private set => Set(ref _phase, value); }
    public double Level { get => _level; private set => Set(ref _level, value); }

    public Session(Settings settings)
    {
        Settings = settings;
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick(), _ui);
    }

    // ---- start and stop ------------------------------------------------------------------------------------------

    public void Start(string? demoFolder = null)
    {
        if (IsActive) return;
        Notice = null;
        if (demoFolder == null && Settings is { Mode: AppMode.Discord, DiscordByApp: true, DiscordApp: null }) { Notice = "Ayarlarda gelişmiş bağlantı açık ama Application ID yok. Kimliği yaz ya da gelişmiş bağlantıyı kapat."; return; }
        if (demoFolder == null && Settings.Mode == AppMode.Desktop && Settings.Source == DesktopSource.App && Settings.AppExe == null) { Notice = "Dinlenecek uygulamayı seç."; return; }
        if (demoFolder == null && Settings.Mode == AppMode.Desktop && Settings.Source == DesktopSource.None && !Settings.HearsMe) { Notice = "Bir ses kaynağı seç ya da kendi sesini çevirmeyi aç."; return; }
        State = RunState.Starting;
        StartEngine();
        if (demoFolder != null) { StartDemo(demoFolder); return; }
        if (Settings.Mode == AppMode.Discord) StartDiscord();
        else StartDesktop();
    }

    public void Stop()
    {
        Clear();
        (State, Status) = (RunState.Stopped, "Durduruldu");
    }

    public void Restart() { if (!IsActive) return; Stop(); Start(); }

    void Clear()
    {
        StopSources();
        StopEngine();
        People.Clear();
        _byTrack.Clear();
        _byUser.Clear();
        _slots.Clear();
        _voiceTracks = [];
        Phase = DiscordPhase.Offline;
        (LoadText, Room, Level) = ("", "", 0);
    }

    public void Tell(string text) => Notice = text;

    void StopSources()
    {
        _demo?.Cancel();
        _demo = null;
        // Audio devices can take a moment to let go; the window does not wait for them.
        foreach (var c in new[] { _incoming, _mic, _played }) if (c != null) _ = Task.Run(c.Dispose);
        _headphones?.Dispose();
        _cable?.Dispose();
        (_incoming, _mic, _played, _headphones, _cable) = (null, null, null, null, null);
        if (_discord is { } d) { _discord = null; _leaving = Task.Run(async () => await d.DisposeAsync()); }
    }

    void Fail(string text)
    {
        Clear();
        (State, Status, Notice) = (RunState.Failed, "Durdu", text);
    }

    // ---- engine ----------------------------------------------------------------------------------------------------

    void StartEngine()
    {
        _ready = false;
        // Every engine counts its captions from one, so lines of an earlier one must not be touched again.
        foreach (var line in _byId.Values) line.Settle();
        _byId.Clear();
        Status = "Motor başlatılıyor";
        var mine = Settings.HearsMe && Settings.Route != OutgoingRoute.Text;
        var engine = new EngineClient(Environment.ProcessPath!, new EngineSettings
        {
            Root = Paths.Root,
            Device = _forceCpu ? DeviceChoice.Cpu : Settings.Device,
            Polish = _forceCpu ? PolishChoice.Off : Settings.Polish,
            Speech = Settings.SpeakIncoming || mine,
            Expected = Settings.Spoken,
        });
        _engine = engine;
        (_cpuMark, _cpuAt) = (TimeSpan.Zero, Environment.TickCount64);
        engine.Received += m => _ui.BeginInvoke(DispatcherPriority.Normal, () => { if (_engine == engine) OnMessage(m); });
        engine.Speech += (track, rate, pcm) => _ui.BeginInvoke(() => { if (_engine == engine) OnSpeech(track, rate, pcm); });
        engine.Died += () => _ui.BeginInvoke(() => { if (_engine == engine) OnEngineDied(); });
        foreach (var p in _byTrack.Values) OpenTrack(p);
    }

    void StopEngine()
    {
        if (_engine is not { } e) return;
        _engine = null;
        _ready = false;
        _ = Task.Run(e.Dispose);
    }

    void OnEngineDied()
    {
        StopEngine();
        if (!IsActive) return;
        _crashes = Environment.TickCount64 - _lastCrash > 10 * 60_000 ? 1 : _crashes + 1;
        _lastCrash = Environment.TickCount64;
        if (_crashes > 3) { Fail("Çeviri motoru art arda kapandı. Ayarlardan işlemci kipini deneyin."); return; }
        // A graphics driver problem is the usual cause, so the second restart no longer touches the GPU.
        if (_crashes == 2) { _forceCpu = true; Notice = "Ekran kartında sorun çıktı, işlemci kipine geçildi."; }
        StartEngine();
    }

    /// <summary>Restarts only the engine; captured applications and the Discord call stay connected.</summary>
    public void ReloadEngine()
    {
        if (!IsActive) return;
        _forceCpu = false;
        StopEngine();
        State = RunState.Starting;
        StartEngine();
    }

    void OnMessage(Message m)
    {
        switch (m)
        {
            case Progress p: Status = p.Text; break;
            case Ready r:
                _ready = true;
                State = RunState.Running;
                Profile = r.Profile;
                Status = _discord != null ? Status : "Dinleniyor";
                if (_discord != null) Status = _discordText;
                break;
            case Fault f when f.Fatal: Fail(f.Text); break;
            case Fault f: Notice = f.Text; break;
            case Speaking s when _byTrack.TryGetValue(s.Track, out var p): if (_slots.GetValueOrDefault(s.Track)?.Who is { } who) who.Speaking = s.Active; else p.Speaking = s.Active; break;
            case CaptionMessage c: OnCaption(c.Caption); break;
            case Withdrawn w: Remove(w.Id); break;
            case Stats s: OnStats(s.Value); break;
        }
    }

    string _discordText = "";
    public string Profile { get; private set; } = "";

    void OnStats(EngineStats s)
    {
        if (_engine is not { } e) return;
        var cpu = e.ProcessorTime;
        var now = Environment.TickCount64;
        var percent = (cpu - _cpuMark).TotalMilliseconds / Math.Max(1, now - _cpuAt) / Environment.ProcessorCount * 100;
        (_cpuMark, _cpuAt) = (cpu, now);
        LoadText = $"İşlemci %{Math.Clamp(percent, 0, 100):0}  ·  Bellek {e.WorkingSet / 1073741824.0:0.0} GB  ·  {Profile}";
        if (s.BacklogMs > 2500) Notice = "Bilgisayar şu an yetişemiyor, altyazılar gecikebilir.";
    }

    void OnCaption(Caption c)
    {
        if (!_byTrack.TryGetValue(c.Track, out var person)) return;
        var slot = _slots.GetValueOrDefault(c.Track);
        person = slot?.Who ?? person;
        if (person.Muted) return;
        if (c.Language != null) person.Heard = c.Language;
        if (!_byId.TryGetValue(c.Id, out var line))
        {
            _byId[c.Id] = line = new LineView(person, c.Id);
            Lines.Add(line);
            slot?.Lines.Add(line);
            if (Lines.Count > MaxLines) { _byId.Remove(Lines[0].Id); Lines.RemoveAt(0); }
        }
        line.Apply(c);
        if (!OverlayLines.Contains(line)) OverlayLines.Add(line);
        while (OverlayLines.Count > Settings.OverlayLines) OverlayLines.RemoveAt(0);
        if (person.IsMe || c.Language == null || c.Stage == CaptionStage.Live || line.Counted) return;
        line.Counted = true;
        Learn(person, c.Language, c.Source.Count(char.IsLetter));
    }

    void Remove(long id)
    {
        if (!_byId.Remove(id, out var line)) return;
        Lines.Remove(line);
        OverlayLines.Remove(line);
    }

    void Tick()
    {
        var limit = Environment.TickCount64 - (long)(Settings.OverlaySeconds * 1000);
        for (var i = OverlayLines.Count - 1; i >= 0; i--)
            if (OverlayLines[i].TouchedAt < limit && !(OverlayLines[i].IsLive && OverlayLines[i].Person.Speaking)) OverlayLines.RemoveAt(i);
        Advice = _discord?.Advice;
        MineHint = DescribeMine();
        if (_incoming != null || _mic != null) Level = Math.Max(_incoming?.TakeLevel() ?? 0, _mic?.TakeLevel() ?? 0);
    }

    // ---- speakers ----------------------------------------------------------------------------------------------------

    int Place(string key) => _places.TryGetValue(key, out var place) ? place : _places[key] = _places.Count;

    Person AddPerson(int track, string key, string name, string? avatar, bool isMe)
    {
        var p = new Person(track, key, name, avatar, isMe ? MyColor : Palette[Place(key) % Palette.Length], isMe);
        if (Settings.Speakers.TryGetValue(key, out var choice)) (p.Language, p.Muted) = (choice.Language, choice.Muted);
        if (isMe && choice?.Language == null) p.Language = Settings.MyLanguage;
        // Friends usually speak what they spoke last time, so already the first sentence to them is in the right language.
        if (choice?.Usual is { } usual && Languages.Find(usual) != null) p.Hear(usual, 10);
        _byTrack[track] = p;
        if (isMe) People.Insert(0, p); else People.Add(p);
        OpenTrack(p);
        if (!isMe) Retarget();
        return p;
    }

    // ---- the user's own words ---------------------------------------------------------------------------------------

    /// <summary>The languages the others speak, or the chosen one as long as those are unknown.</summary>
    string[] Targets(Person me)
    {
        var mine = me.Language ?? Settings.MyLanguage;
        if (!Settings.FollowTheirs) return [Settings.TheirLanguage];
        var usual = Settings.TheirLanguage != mine ? Settings.TheirLanguage : Settings.Expected.FirstOrDefault(l => l != mine) ?? mine;
        var chosen = Audience.Choose(mine, usual, [.. _byTrack.Values.Where(p => !p.IsMe && !p.Muted && (p.Key.Length > 0 || p.Spoken.Count > 0)).Select(p => p.Spoken)]);
        // The same two stay in the same order, or the lines would swap places all the time.
        return chosen.Length == _into.Length && chosen.All(_into.Contains) ? _into : chosen;
    }

    void Retarget() { if (_byTrack.TryGetValue(MicTrack, out var me) && !Targets(me).SequenceEqual(_into)) OpenTrack(me); }

    void Learn(Person p, string language, int letters)
    {
        p.Hear(language, letters);
        Retarget();
        if (_discord == null || p.Key.Length == 0 || _discord is DiscordCall && IsStranger(p) || p.Usual == null || Settings.Speakers.GetValueOrDefault(p.Key)?.Usual == p.Usual) return;
        Remember(p);
    }

    string DescribeMine()
    {
        if (!Settings.HearsMe) return "Kapalı. Yalnızca onların sözleri çevrilir.";
        if (!_byTrack.TryGetValue(MicTrack, out var me)) return Settings.FollowTheirs ? "Sen konuşunca sözlerin karşındakilerin dilinde yazılır." : $"Sen konuşunca sözlerin {Names([Settings.TheirLanguage])} yazılır.";
        if (_selfMuted) return "Discord'da mikrofonun kapalı, Talkie de dinlemiyor.";
        if (_into is [var only] && only == me.Language) return "Karşındakiler de seninle aynı dili konuşuyor, çeviri gerekmiyor.";
        var known = !Settings.FollowTheirs || _byTrack.Values.Any(p => !p.IsMe && !p.Muted && p.Spoken.Keys.Any(_into.Contains));
        return $"Sözlerin {me.Into} yazılıyor." + (known ? "" : " Karşındakiler konuşunca dil kendiliğinden seçilir.");
    }

    static string Names(IEnumerable<string> codes) => string.Join(" ve ", codes.Select(c => Languages.Find(c)?.Name ?? c));

    string MyName => Settings.MyName ?? _selfName ?? "Sen";

    /// <summary>After the user switched the translation of their own words on or off, or changed anything about it.</summary>
    public void MineChanged(bool engine = false, bool microphone = false)
    {
        Settings.Save();
        if (engine) ReloadEngine();
        if (microphone && _mic != null) RestartMic();
        Refresh();
        MineHint = DescribeMine();
        Raise(nameof(MineHint));
    }

    void OpenTrack(Person p)
    {
        if (_slots.TryGetValue(p.Track, out var slot)) { OpenSlot(p.Track, slot.Who); return; }
        if (p.Muted) { _engine?.Send(new Close(p.Track)); return; }
        var speak = p.IsMe ? Settings.HearsMe && Settings.Route != OutgoingRoute.Text : Settings.SpeakIncoming;
        // Everybody gets a voice of their own; ten are available and the user keeps the chosen one.
        var voice = p.IsMe ? Settings.MyVoice : (Settings.MyVoice + 1 + Place(p.Key) % 9) % 10;
        if (p.IsMe) p.Into = (_into = Targets(p)) is [var only] && only == p.Language ? "" : Names(_into);
        _engine?.Send(new Open(p.Track, new TrackSettings(p.Name, p.Language, p.IsMe ? _into[0] : Settings.MyLanguage, speak, voice, Second: p.IsMe ? _into.ElementAtOrDefault(1) : null)));
    }

    /// <summary>Until the speaker is known, only the languages of the call are.</summary>
    void OpenSlot(int track, Person? who) => _engine?.Send(new Open(track, new TrackSettings(who?.Name ?? "", who?.Language, Settings.MyLanguage, Settings.SpeakIncoming, (Settings.MyVoice + 1 + (who == null ? 0 : Place(who.Key)) % 9) % 10, who == null ? "" : who.Heard)));

    void NameSlot(int track, Person? who)
    {
        var slot = _slots[track];
        (slot.Who ?? slot.Nobody).Speaking = false;
        slot.Who = who;
        if (who == null) { slot.Lines.Clear(); return; }
        OpenSlot(track, who);
        foreach (var line in slot.Lines.ToArray()) if (who.Muted) Remove(line.Id); else line.Person = who;
        if (!who.Muted && slot.Lines.Exists(l => l.IsLive)) who.Speaking = true;
    }

    void RemovePerson(Person p)
    {
        _engine?.Send(new Close(p.Track));
        _byTrack.Remove(p.Track);
        People.Remove(p);
        Retarget();
    }

    /// <summary>Members a voice without a name could belong to. Empty for everybody whose name is known.</summary>
    public IEnumerable<Person> Candidates(Person p) => _discord is DiscordCall && IsStranger(p) ? People.Where(o => !o.IsMe && !IsStranger(o)) : [];

    /// <summary>The user knows who the voice without a name is.</summary>
    public void Identify(Person unnamed, Person person)
    {
        if (_discord is not DiscordCall call) return;
        var (from, to) = (_byUser.First(u => u.Value == unnamed).Key, _byUser.First(u => u.Value == person).Key);
        Task.Run(() => call.Identify(from, to));
    }

    bool IsStranger(Person p) => _byUser.Any(u => u.Value == p && u.Key < 1UL << 63);

    public void SetLanguage(Person p, string? language) { p.Language = language; p.Heard = null; Remember(p); OpenTrack(p); Retarget(); }
    public void SetMuted(Person p, bool muted) { p.Muted = muted; p.Speaking = false; Remember(p); OpenTrack(p); Retarget(); RebuildVoiceMap(); }

    void Remember(Person p)
    {
        // "Bilinmeyen 1" is somebody else next time.
        if (_discord is DiscordCall && IsStranger(p)) return;
        Settings.Speakers[p.Key] = new SpeakerChoice { Language = p.Language, Muted = p.Muted, Usual = p.IsMe ? null : p.Usual };
        Settings.Save();
    }

    /// <summary>Applies language, voice and routing choices without interrupting anything.</summary>
    public void Refresh()
    {
        if (!IsActive) return;
        foreach (var p in _byTrack.Values)
        {
            if (p.IsMe && Settings.Speakers.GetValueOrDefault(p.Key)?.Language == null) p.Language = Settings.MyLanguage;
            if (p.IsMe) p.Name = MyName;
            OpenTrack(p);
        }
        RebuildVoiceMap();
        _headphones?.Dispose();
        _cable?.Dispose();
        (_headphones, _cable) = (null, null);
        if (_mic != null != (Settings.HearsMe && _demo == null)) RestartMic();
    }

    // ---- desktop -------------------------------------------------------------------------------------------------------

    void StartDesktop()
    {
        if (Settings.Source != DesktopSource.None)
        {
            var app = Settings.Source == DesktopSource.App;
            var name = app ? AudioDevices.Apps().FirstOrDefault(a => a.Exe.Equals(Settings.AppExe, StringComparison.OrdinalIgnoreCase))?.Name ?? Path.GetFileNameWithoutExtension(Settings.AppExe!) : "Bilgisayar sesi";
            AddPerson(IncomingTrack, app ? "app:" + Settings.AppExe : "system", name, null, false);
            _incoming = Capture(app ? AudioCapture.Kind.App : AudioCapture.Kind.System, app ? Settings.AppExe : null, IncomingTrack);
        }
        RestartMic();
    }

    void RestartMic()
    {
        foreach (var c in new[] { _mic, _played }) if (c != null) _ = Task.Run(c.Dispose);
        (_mic, _played) = (null, null);
        if (_byTrack.TryGetValue(MicTrack, out var old)) RemovePerson(old);
        // Outside a call there is nobody to translate for.
        if (!Settings.HearsMe || Settings.Mode == AppMode.Discord && Room.Length == 0) return;
        if (Settings.Route == OutgoingRoute.Cable && AudioDevices.Cable() is { } cable && AudioDevices.InputName(Settings.MicrophoneId)?.Contains(cable.Microphone, StringComparison.OrdinalIgnoreCase) == true)
        {
            Notice = "Mikrofon olarak sanal kablo seçili, Talkie kendi sesini duyar. Ayarlardan gerçek mikrofonunu seç.";
            return;
        }
        AddPerson(MicTrack, "me", MyName, null, true);
        // Whoever uses loudspeakers would otherwise see the words of the others once more as their own.
        var gate = new EchoGate();
        _played = new AudioCapture(AudioCapture.Kind.Speakers, null, gate.Played);
        _mic = Capture(AudioCapture.Kind.Microphone, Settings.MicrophoneId, MicTrack, gate);
    }

    AudioCapture Capture(AudioCapture.Kind kind, string? target, int track, EchoGate? gate = null)
    {
        void Send(ReadOnlySpan<short> pcm) => _engine?.SendAudio(track, pcm);
        var capture = new AudioCapture(kind, target, pcm => { if (!_ready || track == MicTrack && _selfMuted) return; if (gate != null) gate.Heard(pcm, Send); else Send(pcm); });
        capture.StatusChanged += s => _ui.BeginInvoke(() => { if (_ready || s != null) Status = s ?? "Dinleniyor"; });
        return capture;
    }

    // ---- discord -------------------------------------------------------------------------------------------------------

    /// <summary>Stands in for Discord during tests: pipe number and web address, or a process whose window is read.</summary>
    public (int Pipe, string Api)? TestDiscord { get; set; }
    public int TestWindow { get; set; }

    void StartDiscord()
    {
        IDiscordSource d;
        if (Settings.DiscordByApp || TestDiscord != null)
        {
            var link = new DiscordLink(Settings.DiscordApp!, Settings.Pass, Settings.SpreadVoices, TestDiscord?.Pipe, TestDiscord?.Api ?? "https://discord.com");
            link.PassChanged += pass => _ui.BeginInvoke(() => { Settings.Pass = pass; Settings.Save(); });
            d = link;
        }
        else
        {
            d = new DiscordCall(Path.Combine(Paths.Root, "assets"), TestWindow);
            foreach (var id in VoiceRouter.Slots) { var slot = new Slot(SlotTrack(id)); _slots[slot.Nobody.Track] = slot; _byTrack[slot.Nobody.Track] = slot.Nobody; OpenTrack(slot.Nobody); }
            RebuildVoiceMap();
        }
        _discord = d;
        void OnUi(Action a) => _ui.BeginInvoke(() => { if (_discord == d) a(); });
        _selfMuted = false;
        d.PhaseChanged += (phase, text) => OnUi(() =>
        {
            Phase = phase;
            _discordText = text;
            if (phase == DiscordPhase.BadApp) Settings.DiscordApp = null; // brings the input box back
            if (phase is DiscordPhase.Refused or DiscordPhase.BadApp) { Settings.Save(); Fail(text); return; }
            if (_ready || phase is not DiscordPhase.InCall) Status = text;
        });
        d.RoomChanged += room => OnUi(() => { Room = room ?? ""; RestartMic(); });
        d.MemberJoined += m => OnUi(() =>
        {
            // Music bots only sing.
            if (m.IsBot) return;
            _byUser[m.Id] = AddPerson(_nextTrack++, "discord:" + m.Id, m.Name, m.AvatarUrl, false);
            RebuildVoiceMap();
        });
        d.MemberLeft += id => OnUi(() => { if (_byUser.Remove(id, out var p)) { RemovePerson(p); RebuildVoiceMap(); } });
        d.Recognised += (stranger, user) => OnUi(() =>
        {
            if (!_byUser.TryGetValue(stranger, out var unnamed) || !_byUser.TryGetValue(user, out var person)) return;
            foreach (var line in Lines) if (line.Person == unnamed) line.Person = person;
        });
        d.Named += (slot, user) =>
        {
            // The engine has to forget the previous speaker's language before the first words of the next one arrive.
            if (user == 0) OpenSlot(SlotTrack(slot), null);
            OnUi(() => { if (_slots.ContainsKey(SlotTrack(slot))) NameSlot(SlotTrack(slot), user == 0 ? null : _byUser.GetValueOrDefault(user)); });
        };
        d.SelfMuted += muted => _selfMuted = muted;
        d.SelfNamed += name => OnUi(() => { _selfName = name; if (_byTrack.TryGetValue(MicTrack, out var me)) me.Name = MyName; });
        // Straight from the audio thread to the engine: nothing waits for the window.
        d.VoiceReceived += (user, pcm) => { if (_ready && _voiceTracks.TryGetValue(user, out var track)) _engine?.SendAudio(track, pcm); };
        d.Start(_leaving);
    }

    /// <summary>Muted in Discord means nobody is meant to hear it, so Talkie does not listen either.</summary>
    volatile bool _selfMuted;

    static int SlotTrack(ulong slot) => FirstSlotTrack + (int)(slot & 3);

    void RebuildVoiceMap()
    {
        var map = _byUser.Where(p => !p.Value.Muted).ToDictionary(p => p.Key, p => p.Value.Track);
        if (_slots.Count > 0) foreach (var id in VoiceRouter.Slots) map[id] = SlotTrack(id);
        _voiceTracks = map;
    }

    // ---- synthetic speech -----------------------------------------------------------------------------------------------

    void OnSpeech(int track, int rate, short[] pcm)
    {
        var mine = _byTrack.TryGetValue(track, out var p) && p.IsMe;
        if (mine && Settings.Route == OutgoingRoute.Cable)
        {
            if (AudioDevices.Cable() is not { } cable) { Notice = "VB-CABLE bulunamadı. Kurulumdan sonra yeniden deneyin."; return; }
            if (_cable == null) { _cable = new SpeechPlayer(cable.Id); _cable.Failed += t => _ui.BeginInvoke(() => Notice = t); }
            _cable.Play(pcm, rate);
            return;
        }
        if (_headphones == null) { _headphones = new SpeechPlayer(Settings.HeadphonesId); _headphones.Failed += t => _ui.BeginInvoke(() => Notice = t); }
        _headphones.Volume = (float)Settings.SpeechVolume;
        _headphones.Play(pcm, rate);
    }

    public bool CanPreviewVoice => _ready && (Settings.SpeakIncoming || Settings.HearsMe && Settings.Route != OutgoingRoute.Text);
    public void PreviewVoice() => _engine?.Send(new Say(0, Settings.TheirLanguage switch { "ru" => "Привет! Так звучит мой голос.", "en" => "Hi! This is how I will sound.", "tr" => "Merhaba! Sesim böyle duyulacak.", _ => "Hello!" }, Settings.TheirLanguage is "ru" or "en" or "tr" ? Settings.TheirLanguage : "en", Settings.MyVoice));

    // ---- rehearsal without a Discord call -------------------------------------------------------------------------------

    /// <summary>Each sub-folder of 16 kHz WAV files plays one member of a voice channel. Used to test the whole path.</summary>
    void StartDemo(string folder)
    {
        _demo = new CancellationTokenSource();
        var stop = _demo.Token;
        Room = "Deneme sunucusu · Genel";
        foreach (var dir in Directory.GetDirectories(folder).Order())
        {
            var person = AddPerson(_nextTrack++, "demo:" + Path.GetFileName(dir), Path.GetFileName(dir), null, false);
            var files = Directory.GetFiles(dir, "*.wav").Order().ToArray();
            _ = Task.Run(async () =>
            {
                while (!_ready) await Task.Delay(50, stop);
                foreach (var f in files)
                {
                    var bytes = await File.ReadAllBytesAsync(f, stop);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (var i = 44; i < bytes.Length; i += 640)
                    {
                        _engine?.SendAudio(person.Track, MemoryMarshal.Cast<byte, short>(bytes.AsSpan(i, Math.Min(640, bytes.Length - i) & ~1)));
                        var wait = (i - 44 + 640) / 32.0 - clock.Elapsed.TotalMilliseconds;
                        if (wait > 1) await Task.Delay((int)wait, stop);
                    }
                    await Task.Delay(900, stop);
                }
            }, stop);
        }
    }

    public void ClearLines() { Lines.Clear(); OverlayLines.Clear(); _byId.Clear(); }

    public void Dispose()
    {
        _tick.Stop();
        StopSources();
        _engine?.Dispose();
        _engine = null;
        _leaving.Wait(1500);
    }
}
