using Talkie.Voices;

namespace Talkie.Tests;

/// <summary>Voices that exist only as numbers, spread in the way in which real ones differ.</summary>
public class PuzzleTests
{
    static readonly Likeness Like = new(Path.Combine(Root(), "assets", "likeness.bin"));
    readonly Random _chance = new(5);
    readonly List<Heard> _pieces = [];
    readonly List<int> _lines = [], _truth = [];

    static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "assets", "likeness.bin"))) root = root.Parent!;
        return root.FullName;
    }

    float Normal() => (float)(Math.Sqrt(-2 * Math.Log(1 - _chance.NextDouble())) * Math.Cos(2 * Math.PI * _chance.NextDouble()));
    float[] Somebody() => [.. Like.Apart.Select(a => MathF.Sqrt(a) * Normal())];
    /// <summary>Somebody who sounds almost the same.</summary>
    float[] Alike(float[] voice, float how) => [.. voice.Zip(Somebody(), (v, o) => how * v + MathF.Sqrt(1 - how * how) * o)];

    Heard Say(float[] voice, float seconds)
    {
        var heard = Like.Nothing;
        (heard.Seconds, heard.Worth) = (seconds, 1 / (.27f + .66f / seconds));
        for (var i = 0; i < voice.Length; i++) heard.Sum[i] = heard.Worth * (voice[i] + MathF.Sqrt(.66f / seconds) * Normal());
        return heard;
    }

    /// <summary>One line, a piece of a second and a half for everybody who is named here.</summary>
    void Line(params (int Who, float[] Voice)[] pieces)
    {
        var line = _lines.Count == 0 ? 0 : _lines[^1] + 1;
        foreach (var (who, voice) in pieces) { _pieces.Add(Say([.. voice.Select(v => v + .3f * Normal())], 1.5f)); _lines.Add(line); _truth.Add(who); }
    }

    Puzzle Lay(IReadOnlyList<Heard>? certain = null, float price = 0, Func<int, int, bool>? beside = null) =>
        new(Like, _pieces, _lines, certain ?? [], certain?.Count ?? 0, price, beside ?? ((_, _) => false), (_, _) => 0);

    /// <summary>The groups by the order in which they appear.</summary>
    static int[] Order(IReadOnlyList<int> at) { int[] all = [.. at.Distinct()]; return [.. at.Select(g => Array.IndexOf(all, g))]; }

    [Fact]
    public void Two_voices_that_were_taken_for_one_are_taken_apart_when_they_go_on()
    {
        var a = Somebody();
        var b = Alike(a, .2f);
        for (var i = 0; i < 5; i++) { Line((0, a), (0, a)); Line((1, b)); }
        var puzzle = Lay();
        Assert.True(puzzle.Solve(new int[_pieces.Count]) > 0);
        Assert.Equal(_truth, Order(puzzle.At));
    }

    [Fact]
    public void Somebody_else_goes_on_in_the_middle_of_a_line()
    {
        var (a, b) = (Somebody(), Somebody());
        Line((0, a), (0, a));
        Line((1, b));
        Line((0, a), (0, a), (1, b), (1, b));
        var puzzle = Lay();
        // As it is found: nobody knows yet that there are two.
        puzzle.Solve([0, 0, 1, 0, 0, 0, 0]);
        Assert.Equal(_truth, Order(puzzle.At));
    }

    [Fact]
    public void One_voice_stays_one()
    {
        var a = Somebody();
        for (var i = 0; i < 12; i++) if (i % 3 == 0) Line((0, a), (0, a), (0, a)); else Line((0, a));
        var puzzle = Lay();
        puzzle.Solve([.. Enumerable.Range(0, _pieces.Count)]);
        Assert.Single(puzzle.At.Distinct());
    }

    [Fact]
    public void Nobody_says_two_things_at_once()
    {
        // They sound almost the same, so only the time tells that there are two.
        var a = Somebody();
        var b = Alike(a, .6f);
        Line((0, a));
        Line((0, a));
        Line((1, b));
        var (after, beside) = (Lay(), Lay(beside: (i, j) => i + j == 3));
        after.Solve([0, 0, 0]);
        beside.Solve([0, 0, 0]);
        Assert.Equal([0, 0, 0], after.At);
        Assert.Equal([0, 0, 1], Order(beside.At));
    }

    [Fact]
    public void Whoever_is_known_for_certain_keeps_their_place()
    {
        var (a, b, c) = (Somebody(), Somebody(), Somebody());
        Line((1, b));
        Line((0, a));
        Line((2, c), (2, c));
        Line((1, b), (2, c));
        Heard[] certain = [Say(a, 8), Say(b, 8)];
        var puzzle = Lay(certain);
        puzzle.Solve([2, 3, 4, 4, 5, 5]);
        Assert.Equal([1, 0], puzzle.At.Take(2));
        Assert.Equal(1, puzzle.At[4]);
        Assert.True(puzzle.At[2] >= 2 && puzzle.At[3] == puzzle.At[2] && puzzle.At[5] == puzzle.At[2], string.Join(' ', puzzle.At));
        // The least unlike of those who have a name.
        Assert.InRange(puzzle.Nearest(puzzle.At[2], g => g < 2), 0, 1);
        Assert.Equal(-1, puzzle.Nearest(puzzle.At[2], _ => false));
    }

    [Fact]
    public void A_voice_nobody_expects_needs_better_reasons()
    {
        var a = Somebody();
        Heard[] certain = [Say(a, 8)];
        Line((1, Alike(a, .1f)));
        var (free, dear) = (Lay(certain), Lay(certain, 40));
        free.Solve([1]);
        dear.Solve([1]);
        Assert.Equal((1, 0), (free.At[0], dear.At[0]));
    }
}
