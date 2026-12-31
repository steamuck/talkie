using System.IO;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Ipc;
using Talkie.Voices;

namespace Talkie.Model;

/// <summary>What one voice said in one go. Whose voice it was may turn out later, or turn out to be wrong.</summary>
public sealed class Turn(ulong number)
{
    /// <summary>By which the router knows it.</summary>
    public ulong Number => number;
    public Person? Who { get; set; }
    public List<LineView> Lines { get; } = [];
}

public sealed partial class Session
{
    /// <summary>
    /// A sound in which people are told apart by their voices: Discord's, or that of a program. What they say goes to a
    /// few tracks that all of them share, because the words come before the name.
    /// </summary>
    /// <param name="nobody">Stands there until the voice is recognised.</param>
    /// <param name="voices">Everybody by the number under which the router knows them.</param>
    sealed class Mix(int first, Person nobody, Dictionary<ulong, Person> voices, Person? program = null)
    {
        const int Kept = 400;
        readonly Turn?[] _now = new Turn?[VoiceRouter.Lines];
        readonly Queue<Turn> _turns = new();

        public Person Nobody => nobody;
        public Dictionary<ulong, Person> Voices => voices;
        public Person? Program { get; } = program;
        /// <summary>To whom all belongs that a program says with a single voice.</summary>
        public Person? Alone { get; set; } = program;
        public VoiceRouter? Router { get; init; }
        public Feed? Feed { get; init; }
        /// <summary>The language of all who were heard so far. Null if there are several, or if one voice is all there is to go by.</summary>
        public string? Common { get; private set; }
        /// <summary>Parts of what a single voice seemed to say, on the clock of the computer.</summary>
        public List<(long From, long Until, Person Who)> Moved { get; } = [];

        public IEnumerable<int> Tracks => Enumerable.Range(first, VoiceRouter.Lines);
        public IEnumerable<Turn> Turns => _turns;
        public bool Has(int track) => track >= first && track < first + VoiceRouter.Lines;
        public int Track(ulong id) => id == VoiceRouter.Whole ? Program!.Track : first + VoiceRouter.Line(id);
        /// <summary>What is being said on this track.</summary>
        public Turn? At(int track) => _now[track - first];
        public Turn? Find(ulong number) => _turns.LastOrDefault(t => t.Number == number);

        /// <summary>It became clearer what somebody speaks.</summary>
        public void Learned()
        {
            string[] all = [.. voices.Values.Select(v => v.Usual).OfType<string>()];
            Common = all.Length >= (Program == null ? 2 : 1) && all.All(l => l == all[0]) ? all[0] : null;
        }

        public void Begin(ulong number)
        {
            _turns.Enqueue(_now[VoiceRouter.Line(number)] = new(number));
            if (_turns.Count > Kept) _turns.Dequeue();
        }
    }

    readonly List<Mix> _mixes = [];
    /// <summary>The call, while names have to be found by ear.</summary>
    Mix? _call;
    /// <summary>Tracks on which somebody speaks right now.</summary>
    readonly HashSet<int> _speaking = [];
    /// <summary>One pair of ears for all programs. Lent out until the last of their routers has come to its end.</summary>
    Lazy<VoicePrints>? _prints;
    Task _ending = Task.CompletedTask;
    bool _splitting;

    Mix? MixOf(int track) => _mixes.Find(m => m.Has(track));

    // ---- what the router tells -----------------------------------------------------------------------------------------

    /// <summary>
    /// Only the languages are known until the voice is recognised. Comes from the router's thread when somebody new
    /// begins, so that the engine knows it before the first words arrive.
    /// </summary>
    void OpenLine(Mix mix, int track, Person? who, bool anew = false)
    {
        var program = mix.Program;
        var voice = (Settings.MyVoice + 1 + (who == null ? 0 : Place(who.Key)) % 9) % 10;
        // As long as nobody knows who it is, only a language that all of them speak is likely.
        var likely = who == null ? mix.Common : who.Usual ?? who.Heard;
        _engine?.Send(new Open(track, new TrackSettings(who?.Name ?? program?.Name ?? "", (program ?? who)?.Language, Settings.MyLanguage, Settings.SpeakIncoming, voice, likely), anew));
    }

    void OpenLines(Mix mix) { foreach (var t in mix.Tracks) OpenLine(mix, t, mix.At(t)?.Who); }

    /// <summary>Somebody new begins to speak, or a voice was recognised, perhaps much later.</summary>
    void Named(Mix mix, ulong number, ulong user)
    {
        if (!_mixes.Contains(mix)) return;
        if (user == 0) mix.Begin(number);
        else if (!mix.Voices.TryGetValue(user, out var who)) return;
        else if (number == VoiceRouter.Whole) mix.Alone = who;
        else if (mix.Find(number) is { } turn && turn.Who != who)
        {
            turn.Who = who;
            var track = mix.Track(number);
            if (mix.At(track) == turn && !who.Muted) OpenLine(mix, track, who);
            Give(turn.Lines, who);
        }
        ShowSpeaking();
    }

    /// <summary>A makeshift name was somebody else all along.</summary>
    void Recognised(Mix mix, ulong stranger, ulong user)
    {
        if (!mix.Voices.TryGetValue(stranger, out var unnamed) || !mix.Voices.TryGetValue(user, out var person)) return;
        foreach (var t in mix.Turns) if (t.Who == unnamed) t.Who = person;
        if (mix.Alone == unnamed) mix.Alone = person;
        Give(Lines.Where(l => l.Person == unnamed), person);
        if (mix.Program is not { } program) return;
        mix.Voices.Remove(stranger);
        if (mix.Voices.Count == 1) program.Number = 0;
        ShowSpeaking();
    }

    /// <summary>Everything a program says went to one line, and now a part of it turns out to be somebody else's.</summary>
    void Moved(Mix mix, ulong user, long from, long until)
    {
        if (!mix.Voices.TryGetValue(user, out var who)) return;
        mix.Moved.RemoveAll(m => m.From < until && m.Until > from || m.Until < until - 180_000);
        mix.Moved.Add((from, until, who));
        foreach (var l in Lines.Where(l => l.Turn == null && !l.Sure && mix.Voices.ContainsValue(l.Person) && l.Said.Until > from).ToArray())
        {
            var (begin, end) = l.Said;
            var most = mix.Moved.GroupBy(m => m.Who, m => Math.Max(0, Math.Min(m.Until, end) - Math.Max(m.From, begin))).MaxBy(g => g.Sum())!;
            Give([l], most.Sum() > (end - begin) / 2 ? most.Key : mix.Alone!);
        }
    }

    /// <summary>These words are somebody else's.</summary>
    void Give(IEnumerable<LineView> lines, Person who)
    {
        foreach (var l in lines.ToArray())
        {
            if (l.Person == who) continue;
            if (who.Muted) { Remove(l.Id); continue; }
            l.Person = who;
            if (l is { Counted: true, Language: { } language }) Learn(who, language, l.Source.Count(char.IsLetter));
        }
    }

    // ---- who speaks right now -----------------------------------------------------------------------------------------

    void Speaks(int track, bool active) { if (active ? _speaking.Add(track) : _speaking.Remove(track)) ShowSpeaking(); }

    /// <summary>The words of one person can be on several tracks, one after the other.</summary>
    void ShowSpeaking()
    {
        var now = new HashSet<Person>();
        foreach (var track in _speaking)
        {
            if (_byTrack.TryGetValue(track, out var own)) now.Add(own);
            if (_mixes.Find(m => m.Has(track) || m.Program?.Track == track) is not { } mix) continue;
            now.Add((mix.Has(track) ? mix.At(track)?.Who : mix.Alone) ?? mix.Nobody);
            if (mix.Program is { } program) now.Add(program);
        }
        foreach (var p in Everybody()) p.Speaking = now.Contains(p);
    }

    IEnumerable<Person> Everybody() => People.Concat(Programs).Concat(_byTrack.Values).Concat(_mixes.SelectMany(m => m.Voices.Values.Append(m.Nobody))).Distinct();

    // ---- programs -------------------------------------------------------------------------------------------------------

    /// <summary>Everybody who talks in a program gets lines of their own, as soon as this computer is ready for it.</summary>
    void Split()
    {
        foreach (var p in Programs)
        {
            var mix = _mixes.Find(m => m.Program == p);
            var wanted = _splitting && Settings.SplitPrograms && !p.Muted && _byTrack.ContainsKey(p.Track);
            if (!wanted && mix != null) Unmix(mix);
            else if (wanted && mix == null && _apart.Ready) Blend(p);
        }
        MapPrograms();
    }

    void Blend(Person program)
    {
        var router = new VoiceRouter(new VoicePrints(_prints!.Value), _apart, program: true);
        var nobody = new Person(program.Track, program.Key, program.Name, null, program.Shade, Origin.Desktop) { Icon = program.Icon };
        var mix = new Mix(_nextTrack, nobody, new() { [1] = program }, program) { Router = router, Feed = new(router) };
        _nextTrack += VoiceRouter.Lines;
        _mixes.Add(mix);
        void OnUi(Action a) => _ui.BeginInvoke(() => { if (_mixes.Contains(mix)) a(); });
        router.StrangerHeard += id => OnUi(() =>
        {
            var number = Enumerable.Range(2, 1000).First(n => !mix.Voices.Values.Any(v => v.Number == n));
            var key = program.Key + "#" + number;
            mix.Voices[id] = new Person(program.Track, key, program.Name, null, Tint.Of(Place(key)), Origin.Desktop) { Icon = program.Icon, Number = number };
            program.Number = 1;
        });
        router.Named += (turn, voice) =>
        {
            if (voice == 0) OpenLine(mix, mix.Track(turn), null, true);
            OnUi(() => Named(mix, turn, voice));
        };
        router.Recognised += (one, other) => OnUi(() => Recognised(mix, one, other));
        router.Moved += (voice, from, until) => { var now = Environment.TickCount64; OnUi(() => Moved(mix, voice, now - from / 16, now - until / 16)); };
        router.Waiting += (id, on) => _engine?.Send(new Hold(mix.Track(id), on));
        router.TakenBack += (id, samples) => { if (_ready) _engine?.Send(new TakeBack(mix.Track(id), samples)); };
        router.VoiceReceived += (id, pcm) => { if (_ready) _engine?.SendAudio(mix.Track(id), pcm); };
        OpenLines(mix);
    }

    void Unmix(Mix mix)
    {
        _mixes.Remove(mix);
        foreach (var t in mix.Tracks) { _engine?.Send(new Close(t)); _speaking.Remove(t); }
        if (mix.Program is { } program) (program.Number, program.Speaking) = (0, false);
        if (mix is { Router: { } router, Feed: { } feed }) _ending = Task.WhenAll(_ending, Task.Run(async () => { await feed.DisposeAsync(); lock (router) router.Close(); }));
    }

    void Unmix()
    {
        foreach (var m in _mixes.ToArray()) Unmix(m);
        if (_prints is { IsValueCreated: true, Value: var ears }) _ending = _ending.ContinueWith(_ => ears.Dispose());
        _prints = null;
    }

    // ---- what the user knows better -----------------------------------------------------------------------------------

    /// <summary>Members a voice without a name could belong to. Empty for everybody whose name is known.</summary>
    public IReadOnlyList<Person> Candidates(Person p) => IsStranger(p) ? [.. People.Where(o => !IsStranger(o))] : [];

    /// <summary>The user knows who the voice without a name is.</summary>
    public void Identify(Person unnamed, Person person)
    {
        if (_discord is not { } d || IdOf(unnamed) is not { } from || IdOf(person) is not { } to) return;
        Task.Run(() => d.Identify(from, to));
    }

    /// <summary>Everybody who may have said this. Nobody if there is no doubt, or no choice. In a program it may also be a voice that was not noticed yet.</summary>
    public (IReadOnlyList<Person> All, bool More) Speakers(LineView line) => line.Person.Origin switch
    {
        Origin.Discord when People.Any(p => p != line.Person) => ([.. People], false),
        Origin.Desktop when VoicesOf(line.Person) is { } mix => ([.. mix.Voices.Values.OrderBy(v => v.Number)], true),
        _ => ([], false),
    };

    /// <summary>
    /// The user knows that somebody else said this. What was said in one go changes with it, and both voices are known
    /// better from now on.
    /// </summary>
    /// <param name="right">Null = none of those who are known.</param>
    public void Correct(LineView line, Person? right)
    {
        var wrong = line.Person;
        if (wrong == right) return;
        // A voice without a name is one person throughout.
        if (right != null && IsStranger(wrong) && !IsStranger(right)) { Identify(wrong, right); return; }
        var (from, to) = (line.Turn?.Number ?? IdOf(wrong) ?? 0, right == null ? 0 : IdOf(right) ?? 0);
        var (since, until) = line.Said;
        void Hand(Person who)
        {
            if (line.Turn is { } turn) turn.Who = who;
            line.Sure = true;
            Give(line.Turn?.Lines ?? [line], who);
        }
        if (right != null)
        {
            if (to == 0) return;
            Hand(right);
        }
        if (VoicesOf(wrong) is { Router: { } router } mix) Task.Run(() =>
        {
            ulong who;
            lock (router) who = router.Correct(from, to, since, until);
            if (to == 0 && who != 0) _ui.BeginInvoke(() => { if (mix.Voices.TryGetValue(who, out var another)) Hand(another); });
        });
        else if (_discord is { } d) Task.Run(() => d.Correct(from, to, since, until));
    }

    Mix? VoicesOf(Person p) => p.Origin == Origin.Desktop ? _mixes.Find(m => m.Nobody == p || m.Voices.ContainsValue(p)) : _call;
    ulong? IdOf(Person p) => (p.Origin == Origin.Desktop ? VoicesOf(p)?.Voices : _byUser)?.Where(u => u.Value == p).Select(u => (ulong?)u.Key).FirstOrDefault();
    bool IsStranger(Person p) => p.Origin == Origin.Discord && _discord is DiscordCall && IdOf(p) < 1UL << 63;
}
