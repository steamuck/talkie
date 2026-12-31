using Talkie.Voices;
using Xunit;

namespace Talkie.Tests;

/// <summary>Several people at once. In place of the networks somebody works here who knows the solution.</summary>
public abstract class Talks : IDisposable
{
    private protected const int Frame = 320;
    private protected const ulong A = 1UL << 63 | 1, B = 1UL << 63 | 2, C = 1UL << 63 | 3;

    /// <summary>Knows what everybody really said, and finds the place in it by the sound.</summary>
    private protected sealed class Knowing(Talks test) : ISplitter
    {
        public int Looks, Untold;
        /// <summary>Whom it had to find before the last two.</summary>
        public readonly List<int> Before = [];
        /// <summary>Between these moments (seconds) it takes every voice for the other one.</summary>
        public (double From, double Until) Mistaken;
        public int Mistakes;
        /// <summary>Whoever has no place gets the one of somebody who is silent.</summary>
        public bool Careless;
        /// <summary>In the place of somebody silent one hears a little of the others.</summary>
        public bool Echoes;
        long _end;
        bool _more;

        public void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known)
        {
            Looks++;
            // The last frame that is not silent tells where this is. Without the strongest voice it is still the same place.
            var end = _more ? _end : -1;
            for (var at = mix.Length - Frame; at >= 0 && end < 0; at -= Frame) if (test._index.TryGetValue(Key(mix.Slice(at, Frame)), out var i)) end = (i + 1) * Frame + mix.Length - Frame - at;
            Assert.True(end >= 0);
            (_more, _end) = (second.Whose == Talkie.Voices.Whose.Others, end);
            var start = end - mix.Length;
            var (others, whole) = (second.Whose == Talkie.Voices.Whose.Others, mix.Length);
            int? told1 = Whose(first, a, start, known), told2 = others ? null : Whose(second, b, start, known);
            var one = told1 ?? Unknown(told2);
            var two = others ? -1 : told2 ?? Unknown(one);
            if (others) Before.Add(one);
            if (first.Whose == Talkie.Voices.Whose.Unknown && told1 == null) Untold++;

            // Somebody of whom nothing is known can only be who speaks next and has not said anything yet.
            int Unknown(int? other)
            {
                int Words(int v, int from, int to) => Enumerable.Range(from / Frame, (to - from) / Frame).Count(f => !test.Silent(v, start + f * Frame));
                int First(int v) => Enumerable.Range(known / Frame, (whole - known) / Frame).FirstOrDefault(f => !test.Silent(v, start + f * Frame), 9999);
                return Enumerable.Range(0, test._voices.Count).Where(v => v != other).OrderBy(First).ThenBy(v => Words(v, 0, known)).First();
            }

            // What it is told about the past has to be right as well.
            if (Mistakes == 0 && !Careless && !Echoes && test._trouble.Until < 0) for (var i = 0; i < known; i++) if (start + i >= 0) Assert.Equal(test.Said(one, start + i), a[i], 3);
            if (two >= 0 && start + known > Mistaken.From * 16000 && start + known < Mistaken.Until * 16000) (one, two, Mistakes) = (two, one, Mistakes + 1);
            for (var i = known; i < mix.Length; i++)
            {
                a[i] = test.Said(one, start + i);
                b[i] = two < 0 ? mix[i] - a[i] : test.Said(two, start + i);
            }
            if (Echoes && two >= 0)
                for (var i = known; i < mix.Length; i++) if (test.Silent(one, start + i)) a[i] = b[i] * .4f; else if (test.Silent(two, start + i)) b[i] = a[i] * .4f;
            if (!Careless || two < 0) return;
            for (var i = known; i < mix.Length; i += Frame)
            {
                var n = Math.Min(Frame, mix.Length - i);
                var place = a.Slice(i, n).IndexOfAnyExcept(0) < 0 ? a : b.Slice(i, n).IndexOfAnyExcept(0) < 0 ? b : default;
                if (place.Length == 0) continue;
                for (var k = i; k < i + n; k++) place[k] = mix[k] - a[k] - b[k];
            }
        }

        /// <summary>By the voiceprint, or by what is already known of it.</summary>
        int? Whose(Guide g, Span<float> past, long start, int known)
        {
            if (g.Print is { } print) return Enumerable.Range(0, test._voices.Count).MaxBy(v => Dot(test._prints2[v], print));
            for (var i = known - 1; i >= 0; i--) if (Math.Abs(past[i]) > .02f) { var (at, x) = (start + i, past[i]); return Enumerable.Range(0, test._voices.Count).MinBy(v => Math.Abs(test.Said(v, at) - x)); }
            return null;
        }

        static float Dot(float[] a, float[] b) => a.Zip(b, (x, y) => x * y).Sum();

        public void Dispose() { }
    }

    /// <summary>Knows how many speak in everything together, and in what is left when only one is.</summary>
    private protected sealed class Counting(Talks test) : IEars
    {
        long _heard;
        int _only = -1, _plays;

        public (float None, float More) Hear(ReadOnlySpan<float> sound)
        {
            if (_plays != test._plays) (_plays, _heard, _only) = (test._plays, -1000, -1);
            // Late, like the real one.
            var key = Key(sound);
            if (test._index.TryGetValue(key, out var i)) (_heard, _only) = (i, -1); else if (test._single.TryGetValue(key, out var one)) (_only, _heard) = one; else _heard++;
            var at = (_heard - WhoSpeaks.Late) * Frame + 40;
            var voices = at < 0 ? 0 : test._deaf ? 1 : Enumerable.Range(0, test._voices.Count).Count(v => (_only < 0 || v == _only) && Enumerable.Range(0, 200).Any(k => Math.Abs(test.Said(v, at + k)) > .01f));
            return (voices == 0 ? 1 : 0, voices > 1 ? 1 : 0);
        }

        public void Forget() { }
        public void Dispose() { }
    }

    private protected readonly VoicePrints _prints;
    private protected VoiceRouter _router = null!;
    private protected readonly Knowing _knowing;
    private protected readonly List<short[]> _voices = [];
    private protected readonly List<float[]> _prints2 = [];
    private protected readonly Dictionary<string, long> _index = [];
    /// <summary>The same for everybody alone.</summary>
    private protected readonly Dictionary<string, (int Voice, long Frame)> _single = [];
    private protected readonly Dictionary<ulong, List<short>> _given = [];
    private protected readonly List<(ulong Slot, ulong User)> _named = [];
    /// <summary>The lines that were there before this was played.</summary>
    private protected readonly HashSet<ulong> _before = [];
    private protected readonly HashSet<ulong> _waiting = [];
    private protected readonly List<ulong> _strangers = [];
    /// <summary>Milliseconds as they would have gone by.</summary>
    private protected long _time;
    private protected int _plays;
    /// <summary>What the user does after every frame.</summary>
    private protected Action? _meanwhile;
    /// <summary>The window is out of sight: only every so many frames one sees who speaks.</summary>
    private protected int _looks;
    /// <summary>Nobody hears that there are several.</summary>
    private protected bool _deaf;
    private protected Apart _apart = null!;
    /// <summary>Between which frames this computer has no time to take anything apart, and from when on it cannot.</summary>
    private protected (int From, int Until, int Over) _trouble = (-1, -1, int.MaxValue);

    protected Talks()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "assets", "voiceprint.onnx"))) root = root.Parent!;
        _prints = VoiceRouterTests.Buzzing(Path.Combine(root.FullName, "assets", "voiceprint.onnx"));
        _knowing = new(this);
        Hear(false);
    }

    /// <summary>A call, or the sound of a program.</summary>
    private protected void Hear(bool program, float confused = 5, float strange = 4)
    {
        _router = new VoiceRouter(_prints, _apart = new Apart(_knowing, () => new Counting(this)), program) { Clock = () => _time, Confused = confused, Strange = strange };
        _router.VoiceReceived += (to, pcm) => { if (!_given.TryGetValue(to, out var g)) _given[to] = g = []; g.AddRange(pcm); };
        // Whatever was played before is forgotten.
        _router.TakenBack += (from, samples) => { var n = Math.Min(samples, _given[from].Count); Assert.True(n == samples || _before.Contains(from) || from == VoiceRouter.Whole); _given[from].RemoveRange(_given[from].Count - n, n); };
        _router.Named += (slot, user) => _named.Add((slot, user));
        _router.Waiting += (to, on) => Assert.True(on ? _waiting.Add(to) : _waiting.Remove(to));
        _router.StrangerHeard += _strangers.Add;
    }

    /// <summary>Every line that belongs to this person now.</summary>
    private protected ulong[] LinesOf(ulong user) => [.. _named.Where(n => VoiceRouter.IsSlot(n.Slot)).GroupBy(n => n.Slot).Where(g => g.Last().User == user).Select(g => g.Key), user];

    public void Dispose() => _prints.Dispose();

    private protected static string Key(ReadOnlySpan<short> pcm) => string.Join(',', pcm[..24].ToArray());
    private protected static string Key(ReadOnlySpan<float> sound) { var s = new short[24]; for (var i = 0; i < 24; i++) s[i] = (short)Math.Round(sound[i] * 32768); return Key(s); }
    private protected float Said(int voice, long at) => at < 0 || at >= _voices[voice].Length ? 0 : _voices[voice][at] / 32768f;
    private protected bool Silent(int voice, long at) => at < 0 || at >= _voices[voice].Length || _voices[voice].AsSpan((int)(at / Frame) * Frame, Frame).IndexOfAnyExcept((short)0) < 0;

    /// <summary>Words: from when to when (seconds) somebody speaks.</summary>
    private protected static short[] Say(int voice, double length, params (double From, double To)[] words)
    {
        var all = new short[(int)(length * 50) * Frame];
        foreach (var (w, (from, to)) in words.Index())
        {
            var (pitch, mouth) = VoiceRouterTests.People[voice];
            var sound = VoiceRouterTests.Voice(pitch, mouth, to - from, w);
            for (var i = 0; i < sound.Length; i++) all[(int)(from * 50) * Frame + i] = (short)(sound[i] / 2);
        }
        return all;
    }

    /// <summary>Everybody at once; the signs follow the words by a sixth of a second and stay on for a quarter.</summary>
    private protected void Play(short[][] voices, params ulong?[] signs)
    {
        _plays++;
        _voices.Clear();
        _voices.AddRange(voices);
        _prints2.Clear();
        _index.Clear();
        _single.Clear();
        _given.Clear();
        _before.UnionWith(_named.Select(n => n.Slot));
        foreach (var v in voices) _prints2.Add(v.Any(s => s != 0) ? _prints.Print(v.Where(s => s != 0).ToArray()) : new float[192]);
        var frames = voices[0].Length / Frame;
        var on = new bool[voices.Length][];
        for (var v = 0; v < voices.Length; v++) on[v] = [.. Enumerable.Range(0, frames).Select(f => voices[v].AsSpan(f * Frame, Frame).IndexOfAnyExceptInRange((short)-60, (short)60) >= 0)];
        for (var f = 0; f < frames; f++)
        {
            List<ulong> seen = [];
            for (var v = 0; v < voices.Length; v++)
            {
                if (v >= signs.Length || signs[v] is not { } id) continue;
                var speaks = Enumerable.Range(Math.Max(0, f - 20), Math.Min(f, 13)).Any(k => k <= f - 8 && on[v][k]);
                if (_looks == 0) _router.Speaking(id, speaks); else if (speaks) seen.Add(id);
            }
            if (_looks > 0 && f % _looks == _looks - 1) _router.Glimpse(seen);
            var mix = new short[Frame];
            for (var i = 0; i < Frame; i++) mix[i] = (short)voices.Sum(v => v[f * Frame + i]);
            if (mix.AsSpan(0, 24).IndexOfAnyExcept((short)0) >= 0) _index[Key(mix)] = f;
            for (var v = 0; v < voices.Length; v++) if (voices[v].AsSpan(f * Frame, 24).IndexOfAnyExcept((short)0) >= 0) _single[Key(voices[v].AsSpan(f * Frame, Frame))] = (v, f);
            _time += 20;
            _apart.Trouble = (f >= _trouble.From && f < _trouble.Until, f >= _trouble.Over);
            _router.Push(mix);
            _meanwhile?.Invoke();
        }
    }

    /// <summary>How much of what somebody said arrived where it belongs, and nothing else with it.</summary>
    private protected double Clean(int voice, params ulong[] at)
    {
        var got = at.Where(_given.ContainsKey).SelectMany(a => Frames([.. _given[a]])).ToHashSet();
        var all = Frames(_voices[voice]).ToList();
        return all.Count(got.Contains) / (double)all.Count;

        static IEnumerable<string> Frames(short[] x) => Enumerable.Range(0, x.Length / Frame).Where(f => x.AsSpan(f * Frame, Frame).IndexOfAnyExceptInRange((short)-300, (short)300) >= 0).Select(f => string.Join(',', Enumerable.Range(0, 24).Select(i => x[f * Frame + 100 + i * 7] / 8)));
    }

    /// <summary>Frames of what somebody said that arrived more than once.</summary>
    private protected int Twice(int voice, params ulong[] at)
    {
        var got = at.Where(_given.ContainsKey).SelectMany(a => _given[a].Chunk(Frame)).Where(x => x.AsSpan().IndexOfAnyExceptInRange((short)-300, (short)300) >= 0).GroupBy(x => string.Join(',', x)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return _voices[voice].Chunk(Frame).Count(x => got.Contains(string.Join(',', x)));
    }

    private protected void Meet(params ulong[] ids) => Meet(0, ids);

    /// <param name="first">The voice of the first one. The others have those that follow.</param>
    private protected void Meet(int first, params ulong[] ids)
    {
        foreach (var id in ids) _router.Place(id);
        _router.Live = true;
        for (var i = 0; i < ids.Length; i++) for (var round = 0; round < 2; round++) Play([Say(first + i, 3.4, (.1, 2.6))], ids[i]);
    }
}
