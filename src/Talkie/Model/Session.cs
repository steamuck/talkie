using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Ipc;
using Talkie.Voices;

namespace Talkie.Model;

public enum RunState { Stopped, Starting, Running, Failed }

/// <summary>
/// Connects sources, engine and window. The Discord call, the programs and the user's microphone come and go
/// independently. Lives on the window's thread; background events are marshalled here.
/// </summary>
public sealed partial class Session : Observable, IDisposable
{
    const int MicTrack = 2, FirstLine = 10, FirstTrack = 100, MaxLines = 400;

    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly Dictionary<int, Person> _byTrack = [];
    readonly Dictionary<long, LineView> _byId = [];
    readonly DispatcherTimer _tick;
    /// <summary>Takes people who talk at once apart, for every source.</summary>
    readonly Apart _apart = new(Path.Combine(Paths.Root, "assets"));
    EngineClient? _engine;
    CancellationTokenSource? _demo;
    int _nextTrack = FirstTrack, _crashes;
    long _lastCrash;
    TimeSpan _cpuMark;
    long _cpuAt;
    long _saidAt;
    int _beats;
    bool _ready, _forceCpu, _reload;

    RunState _state;
    Phrase _status = new("status.ready");
    Phrase? _notice;
    (double Cpu, double Memory)? _load;
    EngineReport? _report;

    public Settings Settings { get; }
    /// <summary>Everybody in the call.</summary>
    public ObservableCollection<Person> People { get; } = [];
    public ObservableCollection<LineView> Lines { get; } = [];
    /// <summary>A line is new or got new words.</summary>
    public event Action<LineView>? Said;
    public event Action<LineView>? Unsaid;
    /// <summary>A choice may need other models than before.</summary>
    public event Action? Changed;
    public bool IsDemo => _demo != null;
    /// <summary>Somebody looks at the window, so the list of programs is kept current.</summary>
    public bool Watched { get; set; }

    public RunState State { get => _state; private set { if (Set(ref _state, value)) { Raise(nameof(IsActive)); Raise(nameof(IsStopped)); } } }
    public bool IsActive => State is RunState.Starting or RunState.Running;
    public bool IsStopped => !IsActive;
    public Phrase Status { get => _status; private set => Set(ref _status, value); }
    public Phrase? Notice { get => _notice; private set => Set(ref _notice, value); }
    /// <summary>What the engine runs with, once it does.</summary>
    public EngineReport? Report { get => _report; private set => Set(ref _report, value); }
    /// <summary>How busy the engine keeps the computer, in percent, and its memory in gigabytes.</summary>
    public (double Cpu, double Memory)? Load { get => _load; private set => Set(ref _load, value); }

    public Session(Settings settings)
    {
        Settings = settings;
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick(), _ui);
        // Loaded here, so that the window does not wait for it.
        _apart.Changed += () => { if (_apart.Ready) _ = _prints?.Value; _ui.BeginInvoke(() => { Split(); Raise(nameof(Separating)); }); };
        _apart.Failed += what => _ui.BeginInvoke(() => Notice = new("trouble." + Trouble.Worker, what));
    }

    // ---- start and stop ------------------------------------------------------------------------------------------

    public void Start(string? demoFolder = null)
    {
        if (IsActive) return;
        Notice = null;
        if (demoFolder == null && !Settings.HearDiscord && !Settings.HearDesktop && !Settings.HearMe) { Notice = new("notice.nothing"); return; }
        if (demoFolder == null && Settings is { HearDiscord: true, DiscordByApp: true, DiscordApp: null } && TestDiscord == null) { Notice = new("notice.noapp"); return; }
        State = RunState.Starting;
        StartEngine();
        if (demoFolder != null) StartDemo(demoFolder);
        else
        {
            if (Settings.HearDiscord) StartDiscord();
            if (Settings.HearDesktop) StartDesktop();
            RestartMic();
        }
        Separate();
    }

    public void Stop()
    {
        Clear();
        (State, Status) = (RunState.Stopped, new("status.stopped"));
    }

    public void Restart() { if (!IsActive) return; Stop(); Start(); }

    /// <summary>Decides how much of the computer may be spent on taking voices apart.</summary>
    void Separate()
    {
        _splitting = IsActive && Settings.Apart != Extra.Off && (_demo != null || Settings.HearDiscord || Settings.HearDesktop && Settings.SplitPrograms);
        if (_splitting) _prints ??= new(() => new VoicePrints(Path.Combine(Paths.Root, "assets", "voiceprint.onnx")));
        _apart.Use(_splitting ? Hardware.Separation(Settings.Level, Settings.Apart == Extra.On) : null);

        Split();
        Raise(nameof(Separating));
    }

    /// <summary>How many times faster than people talk this computer takes voices apart. Zero = too slow, null = nobody knows yet.</summary>
    public double? Separating => _apart.Ready ? Math.Max(1, _apart.Speed) : _splitting && _apart.TooSlow ? 0 : null;

    /// <summary>After a choice about several people talking at once.</summary>
    public void ApartChanged()
    {
        Settings.Save();
        Separate();
    }

    void Clear()
    {
        StopSources();
        StopEngine();
        _splitting = false;
        _apart.Use(null);
        Unmix();
        People.Clear();
        _byTrack.Clear();
        _byUser.Clear();
        _speaking.Clear();
        _voiceTracks = [];
        _programSounds = [];
        foreach (var p in Programs) p.Speaking = false;
        (Phase, Room, Load, Report) = (DiscordPhase.Offline, "", null, null);
    }

    public void Tell(Phrase? text) => Notice = text;

    void StopSources()
    {
        _demo?.Cancel();
        _demo = null;
        StopMic();
        StopDesktop();
        StopDiscord();
        _headphones?.Dispose();
        _cable?.Dispose();
        (_headphones, _cable) = (null, null);
    }

    void Fail(Phrase text)
    {
        Clear();
        (State, Status, Notice) = (RunState.Failed, new("status.failed"), text);
    }

    /// <summary>Switches one of the three sources, also while the others go on.</summary>
    public void Switch(Origin origin, bool on)
    {
        if (Settings.Hears(origin) == on) return;
        var known = Settings.Spoken;
        switch (origin)
        {
            case Origin.Discord: Settings.HearDiscord = on; break;
            case Origin.Desktop: Settings.HearDesktop = on; break;
            default: Settings.HearMe = on; break;
        }
        Settings.Save();
        Raise(nameof(Settings));
        if (!IsActive) return;
        if (!Settings.HearDiscord && !Settings.HearDesktop && !Settings.HearMe) { Stop(); return; }
        switch (origin)
        {
            case Origin.Discord:
                if (on && Settings is { DiscordByApp: true, DiscordApp: null }) Notice = new("notice.noapp");
                else if (on) StartDiscord(); else StopDiscord();
                // Discord is heard either as a call or like any other program.
                ChoosePrograms();
                RestartMic();
                break;
            case Origin.Desktop: if (on) StartDesktop(); else StopDesktop(); break;
            default: RestartMic(); break;
        }
        Separate();
        // The language of the user's own words may be new to the engine.
        if (Settings.Spoken.Except(known).Any() || origin == Origin.Me && Settings.Route == OutgoingRoute.Cable) EngineChanged();
        Tick();
    }

    // ---- engine ----------------------------------------------------------------------------------------------------

    /// <summary>What the choices of the user mean for the engine.</summary>
    public EngineSettings EngineSettings() => new()
    {
        Root = Paths.Root,
        Level = Settings.Level,
        Graphics = _forceCpu ? Extra.Off : Settings.Graphics,
        Polish = Settings.Polish,
        Speech = Settings.SpeakIncoming || Settings.SpeaksMe,
        Familiar = Settings.Familiar,
        Expected = Settings.Spoken,
    };

    void StartEngine()
    {
        _ready = false;
        // Every engine counts its captions from one, so lines of an earlier one must not be touched again.
        foreach (var line in _byId.Values) line.Settle();
        _byId.Clear();
        Status = new("status.starting");
        var engine = new EngineClient(Environment.ProcessPath!, EngineSettings());
        _engine = engine;
        (_cpuMark, _cpuAt) = (Environment.CpuUsage.TotalTime, Environment.TickCount64);
        engine.Received += m => _ui.BeginInvoke(DispatcherPriority.Normal, () => { if (_engine == engine) OnMessage(m); });
        engine.Speech += (track, rate, pcm) => _ui.BeginInvoke(() => { if (_engine == engine) OnSpeech(track, rate, pcm); });
        engine.Died += () => _ui.BeginInvoke(() => { if (_engine == engine) OnEngineDied(); });
        _speaking.Clear();
        ShowSpeaking();
        OpenTracks();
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
        if (_crashes > 3) { Fail(new("notice.crashes")); return; }
        // A graphics driver problem is the usual cause, so the second restart no longer touches the card.
        if (_crashes == 2) { _forceCpu = true; Notice = new("notice.card"); }
        StartEngine();
    }

    /// <summary>After a choice that the engine is built for: languages, power, reading aloud.</summary>
    public void EngineChanged()
    {
        Settings.Save();
        // Without its models the engine cannot start; the window fetches them first.
        Changed?.Invoke();
        ReloadEngine();
        Separate();
        Refresh();
        Raise(nameof(Settings));
    }

    /// <summary>A better model has arrived. It is used from the next silence on.</summary>
    public void ReloadWhenQuiet() => _reload = IsActive;

    /// <summary>Restarts only the engine; captured programs and the Discord call stay connected.</summary>
    void ReloadEngine()
    {
        if (!IsActive) return;
        (_forceCpu, _reload) = (false, false);
        StopEngine();
        State = RunState.Starting;
        StartEngine();
    }

    void OnMessage(Message m)
    {
        switch (m)
        {
            case Progress p: Status = new("status.loading", p.Done, p.Total); break;
            case Ready r:
                _ready = true;
                State = RunState.Running;
                Report = r.Report;
                Status = new("status.listening");
                break;
            case Fault f when f.Fatal: Fail(Explain(f)); break;
            case Fault f: Notice = Explain(f); break;
            case Speaking s: Speaks(s.Track, s.Active); break;
            case CaptionMessage c: OnCaption(c.Caption); break;
            case Withdrawn w: Remove(w.Id); break;
            case Stats s: OnStats(s.Value); break;
        }
    }

    static Phrase Explain(Fault f) => new("trouble." + f.Trouble, f.Detail);

    void OnStats(EngineStats s)
    {
        if (_engine is not { } e) return;
        // Voices are taken apart on this side.
        var cpu = e.ProcessorTime + Environment.CpuUsage.TotalTime;
        var now = Environment.TickCount64;
        var percent = (cpu - _cpuMark).TotalMilliseconds / Math.Max(1, now - _cpuAt) / Environment.ProcessorCount * 100;
        (_cpuMark, _cpuAt) = (cpu, now);
        Load = (Math.Clamp(percent, 0, 100), (e.WorkingSet + Environment.WorkingSet) / 1073741824.0);
        if (s.BacklogMs > 2500) Notice = new("notice.behind");
        else if (Notice?.Key == "notice.behind") Notice = null;
    }

    // ---- lines -----------------------------------------------------------------------------------------------------

    void OnCaption(Caption c)
    {
        if (!_byId.TryGetValue(c.Id, out var line))
        {
            var mix = MixOf(c.Track);
            var turn = mix?.At(c.Track);
            var who = mix != null ? turn?.Who ?? mix.Nobody : _mixes.Find(m => m.Program?.Track == c.Track)?.Alone ?? _byTrack.GetValueOrDefault(c.Track);
            if (who == null || who.Muted) return;
            _byId[c.Id] = line = new LineView(who, c.Id) { Turn = turn };
            Lines.Add(line);
            turn?.Lines.Add(line);
            if (Lines.Count > MaxLines) { _byId.Remove(Lines[0].Id); Lines.RemoveAt(0); }
        }
        var person = line.Person;
        if (person.Muted) return;
        if (c.Language != null) (VoicesOf(person)?.Program ?? person).Heard = person.Heard = c.Language;
        line.Apply(c);
        _saidAt = Environment.TickCount64;
        Said?.Invoke(line);
        if (person.IsMe || c.Language == null || c.Stage == CaptionStage.Live || line.Counted) return;
        line.Counted = true;
        Learn(person, c.Language, c.Source.Count(char.IsLetter));
    }

    void Remove(long id)
    {
        if (!_byId.Remove(id, out var line)) return;
        Lines.Remove(line);
        line.Turn?.Lines.Remove(line);
        Unsaid?.Invoke(line);
    }

    public void ClearLines()
    {
        foreach (var l in Lines) Unsaid?.Invoke(l);
        Lines.Clear();
        _byId.Clear();
    }

    // ---- several times a second ------------------------------------------------------------------------------------

    void Tick()
    {
        Advice = _discord?.Advice;
        MineHint = DescribeMine();
        DesktopLevel = _desktop?.TakeLevel() ?? 0;
        MineLevel = _mic?.TakeLevel() ?? 0;
        if (_reload && _saidAt < Environment.TickCount64 - 4000 && _speaking.Count == 0) ReloadEngine();
        if (++_beats % 10 == 0 && Watched && Settings.HearDesktop) LookAround();
    }

    /// <summary>After the language or the colours of the window changed.</summary>
    public void Repaint()
    {
        foreach (var p in Everybody().Concat(Lines.Select(l => l.Person)).ToHashSet()) p.Repaint();
        if (Me != null) Me.Name = MyName;
        Raise(null);
    }

    // ---- rehearsal without a Discord call -------------------------------------------------------------------------------

    /// <summary>
    /// Each sub-folder of 16 kHz WAV files plays one member of a call, or a program if its name ends with ".exe". Used to
    /// test the whole path.
    /// </summary>
    void StartDemo(string folder)
    {
        _demo = new CancellationTokenSource();
        var stop = _demo.Token;
        Room = "Demo";
        Phase = DiscordPhase.InCall;
        foreach (var dir in Directory.GetDirectories(folder).Order())
        {
            var name = Path.GetFileName(dir);
            var program = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var person = program ? AddProgram(new(name, Path.GetFileNameWithoutExtension(name), null, 0, true)) : AddPerson(_nextTrack++, "demo:" + name, name, null, Origin.Discord);
            if (program) Introduce(person);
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
                        var pcm = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(i, Math.Min(640, bytes.Length - i) & ~1));
                        if (program) _programSounds.GetValueOrDefault(name)?.Invoke(pcm); else _engine?.SendAudio(person.Track, pcm);
                        var wait = (i - 44 + 640) / 32.0 - clock.Elapsed.TotalMilliseconds;
                        if (wait > 1) await Task.Delay((int)wait, stop);
                    }
                    await Task.Delay(900, stop);
                }
            }, stop);
        }
    }

    public void Dispose()
    {
        _tick.Stop();
        StopSources();
        _apart.Dispose();
        _engine?.Dispose();
        _engine = null;
        _leaving.Wait(1500);
    }
}
