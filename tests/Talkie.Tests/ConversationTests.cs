using Talkie.Voices;
using Xunit;

namespace Talkie.Tests;

/// <summary>Conversations nobody has thought up.</summary>
public sealed class ConversationTests : Talks
{
    public static IEnumerable<object[]> Random_talks() => from mode in new[] { "live", "glance", "blind", "program" } from seed in Enumerable.Range(1, 4) select new object[] { mode, seed };

    /// <summary>
    /// Three people of whom one often begins before the last one has finished, or even the one before. The network that
    /// takes them apart makes no mistakes here, so whatever goes to somebody else, or nowhere, is the fault of the router.
    /// </summary>
    [Theory, MemberData(nameof(Random_talks))]
    public void Every_moment_goes_to_whoever_said_it(string mode, int seed)
    {
        Converse(mode, seed);
        var (all, right, twice, wrong) = Moments(mode);
        Assert.True(right > all * (mode == "live" ? .99 : .96) && twice <= 2 && wrong < all * (mode == "live" ? .01 : .04), $"{right} of {all} right, {twice} twice, {wrong} at others");
    }

    /// <summary>The user puts things right while everybody goes on talking, and is wrong now and then.</summary>
    [Theory, MemberData(nameof(Random_talks))]
    public void Corrections_in_the_middle_of_it_lose_nothing(string mode, int seed)
    {
        var (random, corrections) = (new Random(seed), 0);
        _meanwhile = () =>
        {
            if (random.Next(60) > 0 || _named.Count == 0) return;
            var slot = _named[random.Next(_named.Count)].Slot;
            if (!VoiceRouter.IsSlot(slot) || _before.Contains(slot) || !_given.TryGetValue(slot, out var got) || got.Count < 20 * Frame) return;
            var real = Enumerable.Range(0, 3).MaxBy(v => { var said = _voices[v].Chunk(Frame).Where(c => c.Any(s => s != 0)).Select(Key).ToHashSet(); return got.Chunk(Frame).Count(c => said.Contains(Key(c))); });
            if (random.Next(5) == 0) real = (real + 1) % 3;
            _router.Correct(slot, mode == "program" ? (ulong)real + 1 : A + (ulong)real, 0, 0);
            corrections++;
        };
        Converse(mode, seed);
        var (all, _, twice, _) = Moments(mode);
        var arrived = _given.Values.SelectMany(g => g.Chunk(Frame)).Select(Key).ToHashSet();
        var lost = Enumerable.Range(0, 3).Sum(v => _voices[v].Chunk(Frame).Count(c => c.Any(s => s != 0) && !arrived.Contains(Key(c))));
        Assert.True((corrections > 1 || mode == "live") && lost < all * .03 && twice <= 2, $"{corrections} corrections, {lost} of {all} lost, {twice} twice");

        static string Key(short[] sound) => string.Join(',', sound.Select(s => (s + 32768) / 4));
    }

    void Converse(string mode, int seed)
    {
        const double length = 14;
        ulong[] ids = [A, B, C];
        if (mode != "program") Meet(ids);
        else
        {
            Hear(program: true);
            for (var one = 0; one < 3; one++) Play([.. ids.Select((_, v) => Say(v, 4, v == one ? [(.2, 3.4)] : []))]);
        }
        if (mode is "blind" or "glance") _router.Live = false;
        if (mode == "glance") _looks = 50;
        _knowing.Careless = true;

        List<(double From, double To)>[] says = [[], [], []];
        var random = new Random(seed);
        var (at, who) = (.3, random.Next(3));
        while (at < length - 3)
        {
            var end = Math.Min(length - 1, at + .5 + random.NextDouble() * 3);
            says[who].Add((Math.Round(at, 2), Math.Round(end, 2)));
            who = (who + 1 + random.Next(2)) % 3;
            at = Math.Max(says[who].Count > 0 ? says[who][^1].To + .3 : .3, end + (random.Next(2) == 0 ? -random.NextDouble() * 1.5 : random.NextDouble() * .8));
        }
        Play([.. says.Select((s, v) => Say(v, length, [.. s]))], mode is "live" or "glance" ? [A, B, C] : []);
    }

    /// <summary>Frames in which somebody spoke, and how often what they said went where.</summary>
    (int All, int Right, int Twice, int Wrong) Moments(string mode)
    {
        // What a program plays has no names, only numbers in the order in which the voices were heard.
        short[][][] got = [.. Enumerable.Range(0, 3).Select(v => LinesOf(mode == "program" ? (ulong)v + 1 : A + (ulong)v).Distinct().Where(_given.ContainsKey).SelectMany(l => _given[l].Chunk(Frame)).ToArray())];
        int all = 0, right = 0, twice = 0, wrong = 0;
        for (var v = 0; v < 3; v++) for (var f = 0; f < _voices[v].Length / Frame; f++)
        {
            if (Silent(v, f * Frame)) continue;
            var said = _voices[v].AsSpan(f * Frame, Frame).ToArray();
            var times = got.Select(g => g.Count(x => x.Zip(said, (a, b) => Math.Abs(a - b)).Max() <= 3)).ToArray();
            all++;
            if (times[v] == 1) right++; else if (times[v] > 1) twice++;
            if (times.Sum() > times[v]) wrong++;
        }
        return (all, right, twice, wrong);
    }
}
