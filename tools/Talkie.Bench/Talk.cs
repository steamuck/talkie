using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Talkie.Engine;
using Talkie.Voices;

namespace Talkie.Bench;

/// <summary>
/// Whole conversations in which people interrupt each other, on the way they take in a call: router, voices taken apart,
/// recognition. Only the clock is missing, so that it runs as fast as the computer can. Every folder holds the mixture,
/// and in talk.json who is said to speak when, and what was really said.
/// </summary>
sealed class Talk : ITrackSink
{
    sealed class Line { public required Group Group; public string Text = ""; public string? Language; public long Frame; }
    /// <summary>What was said in one go by somebody whose name may still change.</summary>
    sealed class Group { public ulong Who; }

    readonly Dictionary<long, Line> _lines = [];
    readonly Dictionary<Track, Group> _now = [];
    readonly Dictionary<ulong, Group> _groups = [];
    /// <summary>What everybody spoke last.</summary>
    readonly Dictionary<ulong, string> _spoke = [];
    Track? _whole;
    ulong _alone = 1;
    long _frame;

    /// <param name="mode">off = as before, one = with the signs of the call, blind = without them after everybody was heard once, glance = seen once a second from then on, program = nobody ever says anything</param>
    /// <param name="among">The languages it could be, for finding out as well which one is spoken.</param>
    public static void Run(string root, string folder, Recognizer ears, string mode, string? splitter, string? counter, int threads, string output, string? noise, double db, string[]? among = null)
    {
        var behind = noise == null ? null : MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(noise)).ToArray();
        var assets = Path.Combine(root, "assets");
        using var vad = new VadModel(Path.Combine(assets, "vad.onnx"));
        using var prints = new VoicePrints(Path.Combine(assets, "voiceprint.onnx"));
        var oracle = splitter == "oracle" ? new Oracle(prints) : null;
        var timer = new Timer((ISplitter?)oracle ?? new Splitter(splitter ?? Path.Combine(assets, "apart.bin"), threads));
        var who = counter == "oracle" ? null : new WhoSpeaks(counter ?? Path.Combine(assets, "voices.bin"));
        using var text = new StreamWriter(output);
        double seconds = 0, own = 0;
        foreach (var scene in Directory.GetDirectories(folder).Order())
        {
            var talk = new Talk();
            var mix = Wav.Read(Path.Combine(scene, "mix.wav"));
            if (behind != null)
            {
                // Something plays behind the words, as in a film or a game.
                double a = 0, b = 0; var at = new Random(scene.Length + scene[^1]).Next(behind.Length - mix.Length);
                for (var i = 0; i < mix.Length; i++) { a += mix[i] * mix[i]; b += behind[at + i] / 32768.0 * behind[at + i] / 32768.0; }
                var gain = (float)(Math.Sqrt(a / (b + 1e-9)) * Math.Pow(10, -db / 20));
                for (var i = 0; i < mix.Length; i++) mix[i] = Math.Clamp(mix[i] + behind[at + i] / 32768f * gain, -1, .9999f);
            }
            var truth = oracle != null || who == null ? new Truth(scene, prints, mix) : null;
            if (oracle != null) oracle.Truth = truth!;
            var (took, length) = talk.Play(scene, mix, ears, vad, prints, mode == "off" ? null : new Apart(timer, () => who == null ? new Counter(truth!) : new WhoSpeaks(who)), mode, folder, among);
            own += took; seconds += length;
            if (among != null) foreach (var l in talk._lines.Values.Where(l => l.Text.Length > 0 && l.Language != Spoken(folder))) Console.WriteLine($"! {Path.GetFileName(scene)} {l.Frame / 50.0:0.0} s: {l.Language} instead of {Spoken(folder)}: {l.Text}");
            foreach (var person in talk._lines.Values.Where(l => l.Text.Length > 0).GroupBy(l => l.Group.Who).OrderBy(g => g.Key))
            {
                text.WriteLine($"{Path.GetFileName(scene)}\t{person.Key}\t{string.Join(' ', person.OrderBy(l => l.Frame).Select(l => l.Text))}");
                foreach (var l in person.OrderBy(l => l.Frame)) Console.WriteLine($"  {Path.GetFileName(scene)} {l.Frame / 50.0,5:0.0} s  {(VoiceRouter.IsSlot(l.Group.Who) ? "?" : l.Group.Who)}: {l.Text}");
            }
        }
        Console.WriteLine($"# {seconds:0} s of talk; {timer.Runs} looks of {1000 * timer.Seconds / Math.Max(1, timer.Runs):0} ms on {threads} threads = {timer.Seconds / seconds:0.000} s per second; everything else in the router {(own - timer.Seconds) / seconds:0.0000} s per second");
    }

    /// <summary>How alike the same person and different ones sound after a moment of speech, with other sound behind it.</summary>
    public static void Alike(string root, string[] folders, string? noise, double db)
    {
        using var prints = new VoicePrints(Path.Combine(root, "assets", "voiceprint.onnx"));
        var random = new Random(4);
        var behind = noise == null ? null : MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(noise)).ToArray();
        var people = new List<List<short[]>>();
        foreach (var scene in folders.SelectMany(Directory.GetDirectories).Order())
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(scene, "talk.json")));
            foreach (var p in json.RootElement.GetProperty("people").EnumerateArray())
            {
                var voice = Wav.Read(Path.Combine(scene, p.GetProperty("id").GetInt32() + ".wav"));
                var says = new List<short[]>();
                foreach (var s in p.GetProperty("says").EnumerateArray())
                {
                    var x = voice[(int)(s[0].GetDouble() * 16000)..Math.Min(voice.Length, (int)(s[1].GetDouble() * 16000))];
                    // Only what is speech, as in the router.
                    x = [.. x.Chunk(320).Where(c => c.Length == 320 && c.Sum(v => v * v) / 320 > 1e-5f).SelectMany(c => c)];
                    if (x.Length < 12000) continue;
                    if (behind != null)
                    {
                        var at = random.Next(behind.Length - x.Length); double a = 0, b = 0;
                        for (var i = 0; i < x.Length; i++) { a += x[i] * x[i]; b += behind[at + i] / 32768.0 * behind[at + i] / 32768.0; }
                        var gain = (float)(Math.Sqrt(a / (b + 1e-9)) * Math.Pow(10, -db / 20));
                        for (var i = 0; i < x.Length; i++) x[i] += behind[at + i] / 32768f * gain;
                    }
                    says.Add([.. x.Select(v => (short)Math.Clamp(v * 32767, short.MinValue, short.MaxValue))]);
                }
                if (says.Count >= 3) people.Add(says);
            }
        }
        foreach (var learned in (int[])[2, 6])
        foreach (var size in (double[])[.4, .6, 1, 1.5, 2])
        {
            var n = (int)(size * 16000); List<float> same = [], other = [];
            // Every moment is looked at once and compared with everybody.
            var moments = people.Select(p => p.Skip(3).Take(4).Where(s => s.Length >= n).Select(s => prints.Hear(s.AsSpan(random.Next(s.Length - n + 1), n))).ToArray()).ToArray();
            for (var w = 0; w < people.Count; w++)
            {
                // The first sentences are known, the later ones are compared.
                var known = people[w].Take(learned == 2 ? 1 : 3).SelectMany(s => s).ToArray(); if (known.Length < 16000) continue;
                using var ears = new VoicePrints(prints);
                foreach (var c in known.Chunk(24000)) if (c.Length > 9000) ears.Learn(1, prints.Hear(c));
                for (var v = 0; v < people.Count; v++) foreach (var m in moments[v]) (v == w ? same : other).Add(ears.Same(1, m));
            }
            if (same.Count == 0) continue;
            same.Sort(); other.Sort(); float Q(List<float> l, double q) => l[Math.Clamp((int)(l.Count * q), 0, l.Count - 1)];
            Console.WriteLine($"known from {(learned == 2 ? "one sentence " : "three        ")} {size:0.0} s: same person 1 % {Q(same, .01):0.00}  5 % {Q(same, .05):0.00}  half {Q(same, .5):0.00}   somebody else half {Q(other, .5):0.00}  95 % {Q(other, .95):0.00}  99 % {Q(other, .99):0.00}   ({same.Count}, {other.Count})");
        }
    }

    /// <summary>What everybody really said.</summary>
    sealed class Truth
    {
        public readonly float[] Mix; public readonly float[][] Voices, Prints;
        public Truth(string scene, VoicePrints prints, float[] mix)
        {
            Mix = mix;
            Voices = [.. Enumerable.Range(1, 9).Select(i => Path.Combine(scene, i + ".wav")).Where(File.Exists).Select(Wav.Read)];
            Prints = [.. Voices.Select(v => prints.Print([.. v.Chunk(320).Where(c => c.Any(x => Math.Abs(x) > .02f)).Take(400).SelectMany(c => c).Select(x => (short)(x * 32767))])!)];
        }
        public float At(int voice, long i) => i < 0 || i >= Voices[voice].Length ? 0 : Voices[voice][i];
        /// <summary>Where this sound is in the mixture.</summary>
        public long Find(ReadOnlySpan<float> sound, long near)
        {
            for (var start = near; start > near - 60000; start -= 320)
            {
                var same = true;
                for (var i = sound.Length - 1; i >= 0 && same; i -= 37) { var x = start + i < 0 || start + i >= Mix.Length ? 0 : Mix[start + i]; same = Math.Abs(x - sound[i]) < 1e-4f; }
                if (same) return start;
            }
            return -1;
        }
    }

    /// <summary>In place of the network somebody who knows the solution. Whatever is still wrong then has other reasons.</summary>
    sealed class Oracle(VoicePrints prints) : ISplitter
    {
        public Truth Truth = null!;
        public static long Now;
        long _when = -1, _where;
        public void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known)
        {
            _ = prints;
            // Of three voices the first one is already gone when the others are looked for.
            var start = Truth.Find(mix, (Now + 2) * 320 - mix.Length);
            if (start != -1) (_when, _where) = (Now, start); else if (_when == Now) start = _where; else { Console.WriteLine("! place not found"); return; }
            var one = Who(first, a, start, known, -1);
            var two = second.Whose == Whose.Others ? -1 : Who(second, b, start, known, one);
            if (one < 0) one = Who(first, a, start, known, two);
            // Nothing is known of either: the network gives them back in some order.
            if (one < 0 && two < 0 && second.Whose != Whose.Others)
            {
                var loud = Enumerable.Range(0, Truth.Voices.Length).OrderByDescending(v => { double e = 0; for (var i = known; i < 40800; i++) { var t = Truth.At(v, start + i); e += t * t; } return e; }).ToArray();
                (one, two) = (loud[0], loud[1]);
            }
            for (var i = known; i < mix.Length; i++) { a[i] = one < 0 ? 0 : Truth.At(one, start + i); b[i] = second.Whose == Whose.Others ? mix[i] - a[i] : two < 0 ? 0 : Truth.At(two, start + i); }
        }
        int Who(Guide g, Span<float> before, long start, int known, int other)
        {
            var past = before[..known].ToArray();
            var all = Enumerable.Range(0, Truth.Voices.Length).Where(v => v != other).ToList();
            if (all.Count == 0) return -1;
            if (g.Print is { } p) return all.MaxBy(v => Truth.Prints[v].Zip(p, (x, y) => x * y).Sum());
            var said = all.Select(v => { double d = 0; var n = 0; for (var i = Math.Max(0, known - 24000); i < known; i++) { var t = Truth.At(v, start + i); d += t * past[i]; if (Math.Abs(past[i]) > .01f) n++; } return n < 800 ? 0 : d; }).ToList();
            if (said.Max() > 1) return all[said.IndexOf(said.Max())];
            if (other < 0) return -1;
            return all.MaxBy(v => { double e = 0; for (var i = known; i < 40800; i++) { var t = Truth.At(v, start + i); e += t * t; } return e; });
        }
        public void Dispose() { }
    }

    /// <summary>The same for the number of voices.</summary>
    sealed class Counter(Truth truth) : IEars
    {
        long _at = -1;
        public (float None, float More) Hear(ReadOnlySpan<float> sound)
        {
            _at = _at < 0 || Oracle.Now - _at > 60 ? Math.Max(0, Oracle.Now - 50) : _at + 1;
            var n = 0; for (var v = 0; v < truth.Voices.Length; v++) { var e = 0f; for (var i = 0; i < 320; i++) { var x = truth.At(v, (_at - WhoSpeaks.Late) * 320 + i); e += x * x; } if (e / 320 > 1e-5f) n++; }
            return (n == 0 ? 1 : 0, n > 1 ? 1 : 0);
        }
        public void Forget() => _at = -1;
        public void Dispose() { }
    }

    /// <summary>Measures the network.</summary>
    sealed class Timer(ISplitter real) : ISplitter
    {
        public double Seconds; public int Runs; public bool Few { get => real.Few; set => real.Few = value; }
        public void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known) { var t = Stopwatch.GetTimestamp(); real.Run(mix, first, second, a, b, known); Seconds += Stopwatch.GetElapsedTime(t).TotalSeconds; Runs++; }
        public void Dispose() { }
    }

    /// <summary>A folder is named after the language that is spoken in it.</summary>
    static string Spoken(string folder) => Path.GetFileName(folder.TrimEnd('/', '\\')).Split('-')[^1];

    (double Router, double Seconds) Play(string scene, float[] mix, Recognizer ears, VadModel vad, VoicePrints model, Apart? apart, string mode, string folder, string[]? among)
    {
        var (blind, program) = (mode is "blind" or "glance", mode == "program");
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(scene, "talk.json")));
        var people = json.RootElement.GetProperty("people").EnumerateArray().Select(p => (Id: 1UL << 63 | p.GetProperty("id").GetUInt32(), Signs: p.GetProperty("signs").EnumerateArray().Select(s => (On: s[0].GetDouble(), Off: s[1].GetDouble())).ToArray())).ToArray();
        var learned = json.RootElement.GetProperty("learned").GetDouble();
        var language = among == null ? Spoken(folder) : null;
        var router = new VoiceRouter(new VoicePrints(model), apart, program) { Live = !program };
        var tracks = new Dictionary<ulong, Track>(); var fed = new HashSet<ulong>();
        Track Of(ulong id) { if (VoiceRouter.IsSlot(id)) id = (ulong)VoiceRouter.Line(id); if (!tracks.TryGetValue(id, out var t)) { tracks[id] = t = new Track((int)(id & 0xffff), new TrackSettings("", language, "en"), vad.CreateState(), among ?? [language!], this); _now[t] = new() { Who = id }; if (id == VoiceRouter.Whole) _whole = t; } return t; }
        // As in the program: before the name is known, only a language that all of them speak is likely.
        void Expect(Track t, string? likely) { if (among == null || t.Settings.Likely == likely) return; t.Settings = t.Settings with { Likely = likely }; t.Relearn(); }
        router.VoiceReceived += (id, pcm) => { var t = Of(id); fed.Add((ulong)t.Id); t.Enqueue([.. pcm.ToArray().Select(s => s / 32768f)]); };
        router.TakenBack += (id, samples) => Of(id).TakeBack(samples);
        router.Waiting += (id, on) => Of(id).Held = on;
        router.Named += (slot, user) =>
        {
            if (slot == VoiceRouter.Whole) { _alone = user; return; }
            if (user == 0) { _groups[slot] = _now[Of(slot)] = new() { Who = slot }; Expect(Of(slot), _spoke.Count > 1 && _spoke.Values.Distinct().Count() == 1 ? _spoke.Values.First() : null); Of(slot).Renew(); return; }
            if (_now[Of(slot)] == _groups[slot]) Expect(Of(slot), _spoke.GetValueOrDefault(user));
            if (_groups[slot].Who is var was && !VoiceRouter.IsSlot(was) && was != user) Console.WriteLine($"  {Path.GetFileName(scene)} {_frame / 50.0:0.0} s: words of {was & 0xffff} were {user & 0xffff}");
            _groups[slot].Who = user;
        };
        router.StrangerHeard += id => Console.WriteLine($"  {Path.GetFileName(scene)} {_frame / 50.0:0.0} s: a voice nobody knows, {id}");
        router.Recognised += (from, to) => { Console.WriteLine($"  {Path.GetFileName(scene)} {_frame / 50.0:0.0} s: {from} was {to & 0xffff}"); foreach (var g in _now.Values.Concat(_lines.Values.Select(l => l.Group))) if (g.Who == from) g.Who = to; };
        // The first words are written down about half a second after they were said.
        router.Moved += (to, from, until) => { foreach (var l in _lines.Values) if (l.Group.Who == _alone && l.Frame - 25 > _frame - from / 320 - 20 && l.Frame - 25 < _frame - until / 320) l.Group.Who = to; };
        if (!program) foreach (var p in people) router.Place(p.Id);
        var silence = new float[320]; var frame = new short[320]; double took = 0;
        for (_frame = 0; (_frame + 1) * 320 <= mix.Length + 32000; _frame++)
        {
            var at = _frame / 50.0;
            if (blind && at >= learned && router.Live) router.Live = false;
            if (router.Live) foreach (var p in people) router.Speaking(p.Id, p.Signs.Any(s => at >= s.On && at < s.Off));
            // The page of a window out of sight is brought up to date once a second.
            else if (mode == "glance" && _frame % 50 == 17) router.Glimpse([.. people.Where(p => p.Signs.Any(s => at >= s.On && at < s.Off)).Select(p => p.Id)]);
            for (var i = 0; i < 320; i++) frame[i] = _frame * 320 + i < mix.Length ? (short)Math.Clamp(mix[_frame * 320 + i] * 32768f, short.MinValue, short.MaxValue) : (short)0;
            fed.Clear(); Oracle.Now = _frame;
            var t = Stopwatch.GetTimestamp();
            router.Push(frame);
            took += Stopwatch.GetElapsedTime(t).TotalSeconds;
            foreach (var (id, track) in tracks) { if (!fed.Contains((ulong)track.Id) && !track.Held) track.Enqueue(silence); track.Pump(ears); }
        }
        // The second listener may still be at it.
        for (var i = 0; i < 200 && tracks.Values.Any(t => t.Pending); i++) { Thread.Sleep(30); foreach (var t in tracks.Values) t.Pump(ears); }
        foreach (var t in tracks.Values) t.Dispose();
        return (took, mix.Length / 16000.0);
    }

    void ITrackSink.Speaking(Track track, bool active) { }
    void ITrackSink.Open(Track track, long id, string? language, string text, string settled, long stamp) => Set(track, id, language, text);
    void ITrackSink.Closed(Track track, long id, string? language, string text, long stamp, bool checking)
    {
        Set(track, id, language, text);
        if (language != null && text.Length > 0) _spoke[_lines[id].Group.Who] = language;
    }
    void ITrackSink.Withdrawn(Track track, long id) => _lines.Remove(id);
    void ITrackSink.Wake() { }
    void Set(Track track, long id, string? language, string text) { if (!_lines.TryGetValue(id, out var l)) _lines[id] = l = new() { Group = track == _whole ? new() { Who = _alone } : _now[track], Frame = _frame }; (l.Language, l.Text) = (language, text); }
}
