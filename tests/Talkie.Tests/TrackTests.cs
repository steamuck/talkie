using System.Runtime.InteropServices;
using Talkie.Engine;
using Xunit;

namespace Talkie.Tests;

/// <summary>From the sound of a speaker to finished captions. The listeners here know what is said, and write down whatever of it they were given.</summary>
public class TrackTests
{
    const int Rate = 16000;

    sealed record Word(string Text, int From, int To);

    /// <summary>Everything somebody says. Each word is a noise of its own, so the sound itself tells which words are in it.</summary>
    sealed class Speech
    {
        public readonly List<Word> Words = [];
        public readonly float[] Sound;
        readonly Dictionary<(float, float), int> _places = [];

        /// <param name="words">Seconds of silence before the word, and how long it takes.</param>
        public Speech(Random r, params (double Before, string Text, double Length)[] words)
        {
            var at = 0;
            foreach (var (before, text, length) in words) { var from = at + (int)(before * Rate); Words.Add(new(text, from, at = from + (int)(length * Rate))); }
            Sound = new float[at + Rate * 3 / 2];
            foreach (var w in Words) for (var i = w.From; i < w.To; i++) { Sound[i] = (r.NextSingle() - .5f) * .4f; if (i > w.From) _places[(Sound[i - 1], Sound[i])] = i - 1; }
        }

        /// <summary>The words of which at least half is in this sound, and where they begin and end in it.</summary>
        public List<(Word Word, int From, int To)> In(ReadOnlySpan<float> sound)
        {
            var found = new List<(Word Word, int From, int To)>();
            for (var i = 0; i + 1 < sound.Length; i += 32)
            {
                if (sound[i] == 0 || !_places.TryGetValue((sound[i], sound[i + 1]), out var place)) continue;
                var word = Words.Find(w => place >= w.From && place < w.To)!;
                if (found.Count > 0 && found[^1].Word == word) found[^1] = found[^1] with { To = i }; else found.Add((word, i, i));
            }
            return [.. found.Where(f => f.To - f.From >= (f.Word.To - f.Word.From) / 2)];
        }
    }

    /// <summary>Writes like the streaming model: every word a little after it was said, and a full stop only together with the next word.</summary>
    sealed class Writer(Speech speech, double late) : ISpeechStream
    {
        readonly List<float> _audio = [];
        int _done;
        bool _finished, _delivered;

        public void Push(ReadOnlySpan<float> samples) => _audio.AddRange(samples);
        public void Finish(bool silent = false) => _finished = true;
        public void Dispose() { }

        public AsrResult? Next()
        {
            if (_delivered || !_finished && _audio.Count - _done < Rate / 25) return null;
            (_done, _delivered) = (_audio.Count, _finished);
            var (text, stop) = ("", "");
            var times = new List<(int, int)>();
            foreach (var (word, from, to) in speech.In(CollectionsMarshal.AsSpan(_audio)))
            {
                var when = Math.Min(from + (int)(late * Rate), _done);
                if (!_finished && to + late * Rate > _done) break;
                if (stop.Length > 0) times.Add((text.Length, when));
                text += stop;
                times.Add((text.Length, when));
                var bare = word.Text.TrimEnd('.', '?', '!');
                (text, stop) = (text + (text.Length > 0 ? " " : "") + bare, word.Text[bare.Length..]);
            }
            if (_finished) text += stop;
            var settled = text.Length;
            for (var i = 0; i < 3 && settled > 0; i++) settled = text.LastIndexOf(' ', settled - 1);
            return new(text, _finished, "tr", _finished ? text.Length : Math.Max(0, settled), 1, times);
        }
    }

    /// <summary>Writes down at once, or after so many steps, what it is given.</summary>
    sealed class Second(Speech speech, int slow) : ISecondListener
    {
        readonly List<(Check Check, int At)> _open = [];
        int _now;

        public bool Knows(string? language) => slow >= 0;

        public Check? Start(ReadOnlySpan<float> audio, string? language, Action done)
        {
            if (slow < 0 || audio.Length < Rate * 3 / 10) return null;
            var check = new Check(audio.ToArray(), language!, done) { Text = string.Join(' ', speech.In(audio).Select(w => w.Word.Text)) };
            _open.Add((check, _now + slow));
            if (slow == 0) Step();
            return check;
        }

        public void Step()
        {
            foreach (var (c, _) in _open.Where(o => o.At <= _now)) if (c.Take()) c.Finish();
            _open.RemoveAll(o => o.At <= _now);
            _now++;
        }

        public string Improve(Check check, string first) => check.Text is { Length: > 0 } text ? text : first;
    }

    sealed class Listeners(Speech speech, double late, Second second) : IListeners
    {
        public ISpeechStream Open(string? language, string? usual, bool known) => new Writer(speech, late);
        public ISecondListener Second => second;
    }

    /// <summary>Notices a pause a tenth of a second late.</summary>
    sealed class Detector : IVoiceDetector
    {
        int _quiet = 100;
        public float Process(ReadOnlySpan<float> frame) => (_quiet = frame.IndexOfAnyExceptInRange(-.01f, .01f) >= 0 ? 0 : _quiet + 1) < 3 ? 1 : 0;
        public void Dispose() { }
    }

    sealed class Captions : ITrackSink
    {
        public readonly SortedDictionary<long, string> Lines = [];
        void ITrackSink.Speaking(Track track, bool active) { }
        void ITrackSink.Open(Track track, long id, string? language, string text, string settled, long stamp) => Lines[id] = text;
        void ITrackSink.Closed(Track track, long id, string? language, string text, long stamp, bool checking) => Lines[id] = text;
        void ITrackSink.Withdrawn(Track track, long id) => Lines.Remove(id);
        void ITrackSink.Wake() { }
    }

    /// <param name="late">Seconds between a word and its writing.</param>
    /// <param name="slow">Steps the second listener needs. Without it: -1.</param>
    /// <param name="back">Now and then so many samples are taken back and come once more.</param>
    /// <param name="until">Only so much is said, and what follows was a mistake: after so many samples it is taken back.</param>
    static string[] Hear(Speech speech, double late, int slow, int portion = 320, Func<int, int>? back = null, (int Theirs, int All)? until = null)
    {
        var (sink, second) = (new Captions(), new Second(speech, slow));
        var listeners = new Listeners(speech, late, second);
        using var track = new Track(1, new TrackSettings("", "tr", "en"), new Detector(), ["tr"], sink);
        var length = until?.All ?? speech.Sound.Length;
        for (var at = 0; at < length; track.Pump(listeners), second.Step())
        {
            if (back?.Invoke(at) is > 0 and var n) { track.TakeBack(n); at -= n; }
            var end = Math.Min(at + portion, length);
            track.Enqueue(speech.Sound[at..end]);
            at = end;
        }
        if (until is { } u) { track.TakeBack(u.All - u.Theirs); track.Pump(listeners); }
        for (var i = 0; i < 100 && (track.Pending || track.IsSpeaking); i++) { track.Enqueue(new float[portion]); track.Pump(listeners); second.Step(); }
        return [.. sink.Lines.Values];
    }

    static string Plain(IEnumerable<string> lines) => string.Join(' ', lines).ToLowerInvariant().Replace(".", "").Replace("?", "").Replace("!", "");

    /// <summary>The model writes the last word after the pause has begun, and only then the first sentence counts as finished.</summary>
    [Theory, InlineData(0), InlineData(3), InlineData(-1)]
    public void A_sentence_that_ends_only_after_the_pause_is_not_written_twice(int slow)
    {
        var speech = new Speech(new(1), (.7, "bu", .2), (.02, "ne", .2), (.02, "zaman", .4), (.02, "oldu?", .4), (.3, "şehrin", .5), (.02, "sonuna", .4), (.02, "geldim.", .5));
        foreach (var late in new[] { .1, .2, .3, .35, .4, .45 }) Assert.Equal(["bu ne zaman oldu?", "şehrin sonuna geldim."], Hear(speech, late, slow));
    }

    static Speech Sentences(Random r, int count)
    {
        string[] words = ["bir", "iki", "üç", "dört", "beş", "altı", "yedi", "sekiz", "dokuz", "on"];
        var said = new List<(double, string, double)>();
        for (var s = 0; s < count; s++)
        {
            var n = r.Next(1, 8);
            for (var w = 0; w < n; w++) said.Add((w > 0 ? r.NextDouble() * .08 : s == 0 ? .7 : .12 + r.NextDouble() * r.NextDouble(), words[r.Next(10)] + (w == n - 1 ? "." : ""), .18 + r.NextDouble() * .4));
        }
        return new(r, [.. said]);
    }

    /// <param name="taken">Voices were confused: now and then the last words are taken back, and come once more.</param>
    [Theory, InlineData(false), InlineData(true)]
    public void No_word_is_lost_or_written_twice(bool taken)
    {
        var wrong = new List<string>();
        for (var seed = 0; seed < 300; seed++)
        {
            var r = new Random(seed);
            var speech = Sentences(r, 5);
            var (late, slow, portion, next) = (r.NextDouble() * .4, r.Next(-1, 12), r.Next(1, 20) * 320, r.Next(1, 5) * Rate);
            var backs = "";
            var got = Hear(speech, late, slow, portion, at =>
            {
                if (!taken || at < next) return 0;
                next = at + r.Next(1, 5) * Rate;
                var n = Math.Min(at, r.Next(5, 80) * 320);
                backs += $" {at / 16}-{(at - n) / 16}";
                return n;
            });
            if (Plain(speech.Words.Select(w => w.Text)) != Plain(got)) wrong.Add($"{seed}: late {late:0.00} slow {slow} portion {portion}{backs}\nsaid {string.Join(' ', speech.Words.Select(w => $"{w.Text}({w.From / 16})"))}\ngot  {string.Join(" | ", got)}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong\n{string.Join('\n', wrong.Take(6))}");
    }

    /// <summary>The last words were somebody else's. All the others stay.</summary>
    [Fact]
    public void Words_that_are_taken_back_are_gone_and_no_others()
    {
        var wrong = new List<string>();
        for (var seed = 0; seed < 300; seed++)
        {
            var r = new Random(seed);
            var speech = Sentences(r, 4);
            // Theirs is only what was said until then; the rest came by mistake, and is taken back at some moment.
            var first = r.Next(1, speech.Words.Count);
            var (from, until) = (speech.Words[first].From, Math.Min(speech.Sound.Length, speech.Words[first].From + r.Next(1, 200) * 320));
            var (late, slow, portion) = (r.NextDouble() * .4, r.Next(-1, 12), r.Next(1, 20) * 320);
            var got = Hear(speech, late, slow, portion, until: (from, until));
            if (Plain(speech.Words.Take(first).Select(w => w.Text)) != Plain(got)) wrong.Add($"{seed}: late {late:0.00} slow {slow} portion {portion} wrong {from / 16}-{until / 16}\nsaid {string.Join(' ', speech.Words.Take(first + 3).Select(w => $"{w.Text}({w.From / 16})"))}\ngot  {string.Join(" | ", got)}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong\n{string.Join('\n', wrong.Take(6))}");
    }

    [Fact]
    public void A_sentence_is_cut_in_the_pause_and_not_inside_a_word()
    {
        var r = new Random(1);
        var sound = new float[Rate * 2];
        // "...ak" with the short silence of its "k", a pause, and the next word.
        foreach (var (from, to) in new[] { (0, 6000), (7000, 9000), (12200, 32000) }) for (var i = from; i < to; i++) sound[i] = (r.NextSingle() - .5f) * .3f;
        for (var i = 0; i < sound.Length; i++) sound[i] += (r.NextSingle() - .5f) * .002f;
        Assert.InRange(Track.Pause(sound, 4000, 16000), 9800, 11400);
        // Nobody pauses: it is somewhere in between.
        Assert.InRange(Track.Pause(sound, 20000, 24000), 20000, 24000);
        Assert.Equal(20100, Track.Pause(sound, 20000, 20100));
    }
}
