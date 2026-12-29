using System.Collections.ObjectModel;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Ipc;

namespace Talkie.Model;

public sealed partial class Session
{
    /// <summary>In which order people were first met. Colour and voice follow from it, so they survive a restart or somebody leaving and coming back.</summary>
    readonly Dictionary<string, int> _places = [];
    readonly Dictionary<ulong, Person> _byUser = [];

    /// <summary>A line of speech that is written down while its speaker is still being recognised.</summary>
    sealed class Slot(int track)
    {
        public readonly Person Nobody = new(track, "", "…", null, Tint.Nobody, Origin.Discord);
        public Person? Who;
        public readonly List<LineView> Lines = [];
    }
    readonly Dictionary<int, Slot> _slots = [];
    string[] _into = [];
    Phrase _mineHint = new("mine.off");
    Person? _me;

    /// <summary>Programs that opened a player, whether they are translated or not. Known before Talkie is started, so that they can be chosen.</summary>
    public ObservableCollection<Person> Programs { get; } = [];
    /// <summary>The user, while the microphone is listened to.</summary>
    public Person? Me { get => _me; private set => Set(ref _me, value); }
    /// <summary>What happens to the user's own words right now.</summary>
    public Phrase MineHint { get => _mineHint; private set => Set(ref _mineHint, value); }

    int Place(string key) => _places.TryGetValue(key, out var place) ? place : _places[key] = _places.Count;

    Person AddPerson(int track, string key, string name, string? picture, Origin origin)
    {
        var p = new Person(track, key, name, picture, origin == Origin.Me ? Tint.Mine : Tint.Of(Place(key)), origin);
        var choice = Settings.Speakers.GetValueOrDefault(key);
        if (choice != null) (p.Language, p.Muted) = (choice.Language, choice.Muted);
        if (p.IsMe) (p.Language, p.Muted) = (choice?.Language ?? Settings.MyLanguage, false);
        // Friends usually speak what they spoke last time, so already the first sentence to them is in the right language.
        if (choice?.Usual is { } usual) p.Hear(usual, 10);
        if (origin == Origin.Discord) People.Add(p);
        Introduce(p);
        return p;
    }

    /// <summary>From now on the engine listens to this person.</summary>
    void Introduce(Person p)
    {
        _byTrack[p.Track] = p;
        OpenTrack(p);
        if (!p.IsMe) Retarget();
    }

    void RemovePerson(Person p)
    {
        _engine?.Send(new Close(p.Track));
        _byTrack.Remove(p.Track);
        p.Speaking = false;
        if (p.Origin == Origin.Discord) People.Remove(p);
        if (!p.IsMe) Retarget();
    }

    // ---- programs ----------------------------------------------------------------------------------------------------

    readonly SoundSources _sources = new();
    IReadOnlyList<AudioApp> _apps = [];
    bool _looking;

    static string Exe(Person program) => program.Key["app:".Length..];

    Person AddProgram(AudioApp app)
    {
        var key = "app:" + app.Exe;
        var p = new Person(_nextTrack++, key, app.Name, null, Tint.Of(Place(key)), Origin.Desktop) { Icon = Views.Icons.Of(app.Path), Language = Settings.Speakers.GetValueOrDefault(key)?.Language, Muted = !Settings.Wanted()(app.Exe), Playing = app.Active };
        Programs.Add(p);
        return p;
    }

    /// <summary>Keeps the list current while nothing is being translated.</summary>
    public async void LookAround()
    {
        if (_desktop != null || _looking || _demo != null) return;
        _looking = true;
        var apps = await Task.Run(_sources.Look);
        _looking = false;
        if (_desktop == null && _demo == null && apps != null) ShowPrograms(apps);
    }

    void ShowPrograms(IReadOnlyList<AudioApp> apps)
    {
        _apps = apps;
        var shown = apps.Where(a => !Settings.HearDiscord || !SoundSources.IsDiscord(a.Exe)).ToArray();
        foreach (var gone in Programs.Where(p => !shown.Any(a => p.Key.Equals("app:" + a.Exe, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            Programs.Remove(gone);
            if (_byTrack.ContainsKey(gone.Track)) RemovePerson(gone);
        }
        foreach (var a in shown)
        {
            if (Programs.FirstOrDefault(p => p.Key.Equals("app:" + a.Exe, StringComparison.OrdinalIgnoreCase)) is { } known) known.Playing = a.Active;
            else if (AddProgram(a) is var added && _desktop != null) Introduce(added);
        }
        MapPrograms();
    }

    /// <summary>Applies what the user decided about programs.</summary>
    void ChoosePrograms()
    {
        var wanted = Settings.Wanted();
        _desktop?.Choose(wanted);
        if (_demo == null) ShowPrograms(_apps);
        foreach (var p in Programs)
        {
            if (p.Muted == !wanted(Exe(p))) continue;
            (p.Muted, p.Speaking) = (!p.Muted, false);
            if (_byTrack.ContainsKey(p.Track)) OpenTrack(p);
        }
        MapPrograms();
        Retarget();
    }

    public void SetEveryProgram(bool every)
    {
        Settings.EveryProgram = every;
        Settings.Save();
        ChoosePrograms();
    }

    // ---- the user's own words ---------------------------------------------------------------------------------------

    /// <summary>The chosen languages. Without a choice those the others speak, or the usual one as long as they are unknown.</summary>
    string[] Targets(Person me)
    {
        if (Settings.Chosen is { Length: > 0 } wanted) return wanted;
        var mine = me.Language ?? Settings.MyLanguage;
        var usual = Settings.TheirLanguage != mine ? Settings.TheirLanguage : Settings.Expected.FirstOrDefault(l => l != mine) ?? mine;
        // In a call the words are meant for the people there, not for a video that runs beside it.
        var origin = Room.Length > 0 ? Origin.Discord : Origin.Desktop;
        var chosen = Audience.Choose(mine, usual, [.. _byTrack.Values.Where(p => p.Origin == origin && !p.Muted && (p.Key.Length > 0 || p.Spoken.Count > 0)).Select(p => p.Spoken)]);
        // The same two stay in the same order, or the lines would swap places all the time.
        return chosen.Length == _into.Length && chosen.All(_into.Contains) ? _into : chosen;
    }

    void Retarget() { if (Me is { } me && !Targets(me).SequenceEqual(_into)) OpenTrack(me); }

    void Learn(Person p, string language, int letters)
    {
        p.Hear(language, letters);
        Retarget();
        if (_discord == null || p.Origin != Origin.Discord || p.Key.Length == 0 || _discord is DiscordCall && IsStranger(p) || p.Usual == null || Settings.Speakers.GetValueOrDefault(p.Key)?.Usual == p.Usual) return;
        Remember(p);
    }

    Phrase DescribeMine()
    {
        if (!Settings.HearMe) return new("mine.off");
        var chosen = Settings.Chosen;
        if (Me is not { } me) return IsActive && Settings.HearDiscord ? new("mine.nocall") : chosen.Length == 0 ? new("mine.follow") : new("mine.into", string.Join(" + ", chosen.Select(Texts.Name)));
        if (_selfMuted) return new("mine.muted");
        if (_into is [var only] && only == me.Language) return new("mine.same");
        var known = chosen.Length > 0 || _byTrack.Values.Any(p => !p.IsMe && !p.Muted && p.Spoken.Keys.Any(_into.Contains));
        return new(known ? "mine.into" : "mine.guess", string.Join(" + ", _into.Select(Texts.Name)));
    }

    string MyName => Settings.MyName ?? _selfName ?? Texts.T("person.me");

    /// <summary>Adds a language the user's words go into, or takes it away again; null = whatever the others speak.</summary>
    public void TranslateMeInto(string? language)
    {
        var known = Settings.Spoken;
        Settings.Choose(language);
        MineChanged(Settings.Spoken.Except(known).Any());
        Raise(nameof(Settings));
    }

    /// <summary>After anything about the user's own words was changed.</summary>
    public void MineChanged(bool engine = false, bool microphone = false)
    {
        if (engine) EngineChanged(); else Settings.Save();
        if (microphone) RestartMic();
        Refresh();
        MineHint = DescribeMine();
    }

    // ---- everybody ---------------------------------------------------------------------------------------------------

    void OpenTrack(Person p)
    {
        if (_slots.TryGetValue(p.Track, out var slot)) { OpenSlot(p.Track, slot.Who); return; }
        if (p.Muted) { _engine?.Send(new Close(p.Track)); return; }
        var speak = p.IsMe ? Settings.SpeaksMe : Settings.SpeakIncoming;
        // Everybody gets a voice of their own; ten are available and the user keeps the chosen one.
        var voice = p.IsMe ? Settings.MyVoice : (Settings.MyVoice + 1 + Place(p.Key) % 9) % 10;
        if (p.IsMe) p.Into = (_into = Targets(p)) is [var only] && only == p.Language ? [] : _into;
        _engine?.Send(new Open(p.Track, new TrackSettings(p.Name, p.Language, p.IsMe ? _into[0] : Settings.MyLanguage, speak, voice, More: p.IsMe ? _into[1..] : null)));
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

    /// <summary>Members a voice without a name could belong to. Empty for everybody whose name is known.</summary>
    public IEnumerable<Person> Candidates(Person p) => _discord is DiscordCall && IsStranger(p) ? People.Where(o => !IsStranger(o)) : [];

    /// <summary>The user knows who the voice without a name is.</summary>
    public void Identify(Person unnamed, Person person)
    {
        if (_discord is not DiscordCall call) return;
        var (from, to) = (_byUser.First(u => u.Value == unnamed).Key, _byUser.First(u => u.Value == person).Key);
        Task.Run(() => call.Identify(from, to));
    }

    bool IsStranger(Person p) => _byUser.Any(u => u.Value == p && u.Key < 1UL << 63);

    public void SetLanguage(Person p, string? language)
    {
        (p.Language, p.Heard) = (language, null);
        Remember(p);
        if (_byTrack.ContainsKey(p.Track)) OpenTrack(p);
        Retarget();
    }

    public void SetMuted(Person p, bool muted)
    {
        if (p.Origin == Origin.Desktop)
        {
            Settings.Programs[Exe(p)] = !muted;
            Settings.Save();
            ChoosePrograms();
            return;
        }
        (p.Muted, p.Speaking) = (muted, false);
        Remember(p);
        OpenTrack(p);
        Retarget();
        RebuildVoiceMap();
    }

    void Remember(Person p)
    {
        // "Unknown 1" is somebody else next time.
        if (_discord is DiscordCall && IsStranger(p)) return;
        var known = Settings.Speakers.GetValueOrDefault(p.Key);
        Settings.Speakers[p.Key] = new SpeakerChoice { Language = p.Language, Muted = p.Origin == Origin.Discord && p.Muted, Usual = p.Origin == Origin.Discord ? p.Usual ?? known?.Usual : null };
        Settings.Save();
    }

    /// <summary>Applies language, voice and routing choices without interrupting anything.</summary>
    public void Refresh()
    {
        if (!IsActive) return;
        if (Me is { } me)
        {
            if (Settings.Speakers.GetValueOrDefault(me.Key)?.Language == null) me.Language = Settings.MyLanguage;
            me.Name = MyName;
        }
        foreach (var p in _byTrack.Values) OpenTrack(p);
        RebuildVoiceMap();
        _headphones?.Dispose();
        _cable?.Dispose();
        (_headphones, _cable) = (null, null);
    }
}
