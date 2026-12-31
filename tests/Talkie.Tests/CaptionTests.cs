using System.Diagnostics;
using Talkie.Engine;

namespace Talkie.Tests;

/// <summary>What stands on the screen while words, languages and translations arrive in any order.</summary>
public class CaptionTests
{
    /// <summary>Tells what it was asked for. Now and then it needs its time.</summary>
    sealed class Telling : ITranslator
    {
        readonly Random _random = new(1);
        public volatile int Senseless;

        public string Translate(string text, string source, string target, CancellationToken cancel = default, bool familiar = true)
        {
            if (source == target) Senseless++;
            var until = Stopwatch.GetTimestamp() + _random.Next(0, _random.Next(8) == 0 ? 8000 : 600) * Stopwatch.Frequency / 1_000_000;
            while (Stopwatch.GetTimestamp() < until) { cancel.ThrowIfCancellationRequested(); Thread.SpinWait(20); }
            return $"{source}>{target}:{text}";
        }

        public void Dispose() { }
    }

    sealed class Deaf : IVoiceDetector
    {
        public float Process(ReadOnlySpan<float> frame) => 0;
        public void Dispose() { }
    }

    static string Root
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root.FullName, "assets", "glossary.json"))) root = root.Parent!;
            return root.FullName;
        }
    }

    readonly Telling _telling = new();
    readonly List<Caption> _shown = [];
    readonly EngineCore _core;
    readonly Track[] _tracks;
    ITrackSink Sink => _core;

    public CaptionTests()
    {
        _core = new(new EngineSettings { Root = Root, Expected = ["tr", "ru", "en"] }, _telling);
        _core.CaptionReady += c => { lock (_shown) _shown.Add(c); };
        _tracks = [.. Enumerable.Range(0, 3).Select(i => new Track(i, new TrackSettings("", null, "tr", false, 0), new Deaf(), ["tr", "ru", "en"], _core))];
    }

    Caption Last(long id) { lock (_shown) return _shown.Last(c => c.Id == id); }

    static void Rest(Random random) { var until = Stopwatch.GetTimestamp() + random.Next(0, 500) * Stopwatch.Frequency / 1_000_000; while (Stopwatch.GetTimestamp() < until) Thread.SpinWait(20); }

    /// <param name="more">The words go into a second language as well.</param>
    [Theory, InlineData(1, false), InlineData(2, false), InlineData(3, false), InlineData(4, true), InlineData(5, true)]
    public void The_translation_always_belongs_to_the_words(int seed, bool more)
    {
        var random = new Random(seed);
        if (more) foreach (var one in _tracks) one.Settings = one.Settings with { More = ["en", "tr"] };
        var id = 0L;
        List<(long Id, string Language, string Text)> expected = [];
        for (var round = 0; round < 400; round++)
        {
            var (track, language, text) = (_tracks[random.Next(3)], new[] { "tr", "ru", "en" }[random.Next(3)], "");
            id++;
            void Say(bool final, bool checking = false)
            {
                if (final) Sink.Closed(track, id, language, text + ".", Stopwatch.GetTimestamp(), checking);
                else Sink.Open(track, id, language, text, text, Stopwatch.GetTimestamp());
                Rest(random);
            }
            for (var w = random.Next(2, 6); w > 0; w--)
            {
                text += (text.Length > 0 ? " " : "") + "word" + random.Next(100);
                // Now it sounds more like another language.
                if (random.Next(4) == 0) language = new[] { "tr", "ru", "en" }[random.Next(3)];
                Say(false);
            }
            // The second listener may understand something else, and the speaker may go on after a breath.
            if (random.Next(2) == 0)
            {
                Say(true, true);
                if (random.Next(3) == 0) { text += " more" + random.Next(100); Say(false); }
                if (random.Next(3) == 0) language = new[] { "tr", "ru", "en" }[random.Next(3)];
                if (random.Next(3) == 0) text += " heard";
            }
            Say(true);
            if (random.Next(10) == 0) Sink.Withdrawn(track, id); else expected.Add((id, language, text + "."));
        }
        var t = Stopwatch.StartNew();
        while (expected.Any(e => Last(e.Id).Stage < CaptionStage.Final) && t.Elapsed.TotalSeconds < 10) Thread.Sleep(5);
        Thread.Sleep(80);
        var wrong = expected.Where(e => Last(e.Id) is var c && (c.Source, c.Language, c.Translation, c.Stage >= CaptionStage.Final, c.More)
            != (e.Text, e.Language, e.Language == "tr" ? e.Text : $"{e.Language}>tr:{e.Text}", true, more && e.Language == "ru" ? $"ru>en:{e.Text}" : "")).Select(e => $"{e} but {Last(e.Id)}").ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {expected.Count}:\n{string.Join('\n', wrong.Take(5))}");
        // The user's own language needs no translation, at no time.
        lock (_shown) Assert.DoesNotContain(_shown, c => c.Language == "tr" && c.Translation != c.Source);
        Assert.Equal(0, _telling.Senseless);
        _core.Dispose();
    }
}
