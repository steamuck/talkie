using Talkie.Voices;
using Xunit;

namespace Talkie.Tests;

/// <summary>Several people at once.</summary>
public sealed class CrowdTests : Talks
{
    [Fact]
    public void A_busy_computer_gets_longer_pieces_and_less_to_do_until_it_is_free_again()
    {
        var apart = new Apart(_knowing, () => new Counting(this));
        var plan = new Apart.Plan(3, 24, true);
        // Seconds that a look took, and what follows from it. The last bit of quality takes half as long again.
        foreach (var (took, few, fresh) in new[] { (.17, false, 24), (.31, false, 24), (.33, true, 24), (.21, true, 24), (.6, true, 48), (.15, false, 24) })
        {
            apart.Pace(plan, took);
            Assert.Equal((took, few, fresh), (took, apart.Few, apart.Fresh));
        }
    }

    [Fact]
    public void Two_people_at_once_get_their_own_words()
    {
        Meet(A, B);
        Assert.Equal(0, _knowing.Looks);
        Play([Say(0, 7, (.2, 5)), Say(1, 7, (2, 3.8))], A, B);
        Assert.True(Clean(0, A) > .99 && Clean(1, B) > .99, $"A {Clean(0, A)} B {Clean(1, B)}");
        Assert.Equal(0, Clean(1, A) + Clean(0, B));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void Whoever_only_ever_speaks_while_others_do_is_known_later()
    {
        Meet(A);
        _router.Place(B);
        _router.Place(C);
        Play([Say(0, 8, (.2, 7)), Say(1, 8, (1, 3.4), (4, 6))], A, B);
        Assert.True(_prints.Knows(B));
        Assert.True(_prints.Same(B, _prints.Hear(Say(1, 2, (0, 2)))) > 3 && _prints.Same(A, _prints.Hear(Say(1, 2, (0, 2)))) < 0);
        _router.Live = false;
        Play([Say(1, 5, (.2, 3))]);
        Assert.True(Clean(0, LinesOf(B)) > .9, $"{Clean(0, LinesOf(B))}");
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Short_words_are_enough_to_know_a_voice(bool together)
    {
        Meet(A);
        _router.Place(B);
        _router.Place(C);
        // Never more than half a second, alone or while somebody else goes on.
        for (var i = 0; i < 4; i++) Play([Say(0, 5, together ? [(.2, 4)] : []), Say(1, 5, (1.2, 1.7), (2.8, 3.2))], A, B);
        _router.Live = false;
        Assert.True(_prints.Same(B, _prints.Hear(Say(1, 2, (0, 1.9)))) > 3, $"{_prints.Same(B, _prints.Hear(Say(1, 2, (0, 1.9))))}");
        Play([Say(1, 5, (.2, 3))]);
        Assert.True(Clean(0, LinesOf(B)) > .9, $"{Clean(0, LinesOf(B))}");
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Whoever_was_thinking_with_an_open_microphone_is_not_forgotten(bool again)
    {
        Meet(A, B);
        // The key stays pressed: a sign, but not a word for more than three seconds.
        _router.Speaking(A, true);
        Play([Say(0, 4.4, (.2, 1))]);
        if (again) { _router.Speaking(A, false); Play([Say(0, .1)]); _router.Speaking(A, true); }
        // This time the sign comes with the first word.
        _router.Speaking(B, true);
        Play([Say(0, 5, (.3, 4)), Say(1, 5, (0, 4.4))]);
        Assert.True(Clean(0, A) > .95 && Clean(1, B) > .95, $"{Clean(0, A)} {Clean(1, B)}");
        Assert.Equal(0, Clean(0, B) + Clean(1, A));
    }

    [Fact]
    public void Nothing_is_said_twice_or_left_out()
    {
        Meet(A, B);
        Play([Say(0, 9, (.2, 2.2), (3, 5), (5.4, 6)), Say(1, 9, (2, 3.4), (4.8, 7.5))], A, B);
        // Everybody hears as much as was said since they began, no more.
        Assert.InRange(_given[A].Count / Frame, 5 * 50, 9 * 50);
        Assert.InRange(_given[B].Count / Frame, 4 * 50, 8 * 50);
        Assert.True(Clean(0, A) > .9 && Clean(1, B) > .93, $"{Clean(0, A)} {Clean(1, B)}");
        Assert.Equal(_given[A].Count, _given[A].Chunk(Frame).Where(f => f.Any(s => Math.Abs((int)s) > 300)).Select(f => string.Join(',', f[..24])).Distinct().Count() * Frame + _given[A].Chunk(Frame).Count(f => !f.Any(s => Math.Abs((int)s) > 300)) * Frame);
    }

    [Theory, InlineData(true, 150, 175, 1000), InlineData(true, 150, 350, 1000), InlineData(true, 150, 510, 1000), InlineData(true, 0, 0, 250), InlineData(true, 200, 280, 280), InlineData(false, 150, 350, 1000), InlineData(false, 0, 0, 250)]
    public void What_a_busy_computer_cannot_take_apart_is_heard_mixed_and_only_once(bool live, int from, int until, int over)
    {
        Meet(A, B);
        _router.Live = live;
        _trouble = (from, until, over);
        Play([Say(0, 14, (.2, 11)), Say(1, 14, (1, 10), (11.5, 13))], live ? [A, B] : []);
        ulong[] a = LinesOf(A), b = LinesOf(B);
        List<short[]> Got(ulong[] who) => [.. who.Where(_given.ContainsKey).SelectMany(w => _given[w].Chunk(Frame))];
        List<short[]> atA = Got(a), atB = Got(b);
        var (own, mixed) = (0, 0);
        List<string> wrong = [];
        for (var f = 0; f < 700; f++)
        {
            short[] one = _voices[0][(f * Frame)..((f + 1) * Frame)], two = _voices[1][(f * Frame)..((f + 1) * Frame)], all = [.. one.Zip(two, (x, y) => (short)(x + y))];
            bool quietA = Silent(0, f * Frame), quietB = Silent(1, f * Frame);
            if (quietA && quietB) continue;
            int Times(List<short[]> given, short[] what) => given.Count(g => { for (var i = 0; i < Frame; i++) if (Math.Abs(g[i] - what[i]) > 3) return false; return true; });
            // Without any help it may take a moment until it is noticed who goes on.
            var (x, y, z) = (quietA ? 1 : Times(atA, one) + (quietB ? Times(atB, one) : 0), quietB ? 1 : Times(atB, two) + (quietA ? Times(atA, two) : 0), quietA || quietB ? 0 : Times(atA, all) + Times(atB, all));
            if (x == 1 && y == 1 && z == 0) own++; else if (z == 1 && x + y == 0) mixed++; else wrong.Add($"{f}:{x}{y}{z}");
        }
        Assert.True(wrong.Count == 0, $"own {own} mixed {mixed} wrong {wrong.Count}: {string.Join(' ', wrong)}");
    }

    [Fact]
    public void Three_people_are_three_lines()
    {
        Meet(A, B, C);
        Play([Say(0, 8, (.2, 6)), Say(1, 8, (1.5, 5)), Say(2, 8, (2.5, 4.5))], A, B, C);
        Assert.True(Clean(0, A) > .9 && Clean(1, B) > .93 && Clean(2, C) > .93, $"{Clean(0, A)} {Clean(1, B)} {Clean(2, C)}");
        Assert.Empty(_waiting);
    }

    [Fact]
    public void The_strongest_of_three_voices_is_found_first()
    {
        Meet(A, B, C);
        _knowing.Looks = 0;
        Play([Say(0, 8, (.2, 6)), Quieter(Say(1, 8, (1.5, 5))), Say(2, 8, (2.5, 4.5))], A, B, C);
        Assert.True(Clean(0, A) > .9 && Clean(2, C) > .93, $"{Clean(0, A)} {Clean(2, C)}");
        Assert.Equal([0, 2], _knowing.Before.Distinct().Order());

        static short[] Quieter(short[] x) => [.. x.Select(s => (short)(s / 5))];
    }

    /// <summary>Whether it is noticed at once, or only when the words were passed on already.</summary>
    [Theory, InlineData(5), InlineData(240)]
    public void Voices_that_were_confused_get_their_words_back(float clear)
    {
        Hear(false, clear);
        Meet(A, B);
        var taken = 0;
        _router.TakenBack += (_, _) => { if (_knowing.Mistakes > 0) taken++; };
        _knowing.Mistaken = clear > 100 ? (3, 4) : (3, 3.5);
        Play([Say(0, 9, (.2, 7.5)), Say(1, 9, (1.6, 7))], A, B);
        Assert.InRange(_knowing.Mistakes, 1, 2);
        Assert.Equal(clear > 100 ? 2 : 0, taken);
        Assert.True(Clean(0, A) > .99 && Clean(1, B) > .99, $"{Clean(0, A)} {Clean(1, B)}");
        Assert.Equal(0, Clean(1, A) + Clean(0, B));
    }

    [Fact]
    public void After_a_crowd_anybody_may_go_on()
    {
        Meet(A, B);
        _router.Live = false;
        // One word after the last one of the other, before anybody could know that only one goes on.
        Play([Say(0, 9, (.2, 4), (4.5, 8)), Say(1, 9, (2, 4.2))]);
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .85, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))}");
        Assert.True(Clean(0, LinesOf(B)) < .05, $"{Clean(0, LinesOf(B))}");
        Assert.Empty(_waiting);
    }

    [Fact]
    public void Somebody_who_was_never_heard_alone_is_believed_once_there_are_two_voices()
    {
        Meet(A);
        _router.Place(B);
        _router.Place(C);
        // The user under a nickname talks along: a sign, but no voice.
        Play([Say(0, 2, (.2, 2))], A);
        _router.Speaking(C, true);
        Play([Say(0, 5, (0, 4))], A);
        Assert.Equal(0, _knowing.Looks);
        Assert.True(Clean(0, A) > .97, $"{Clean(0, A)} A {_given.GetValueOrDefault(A)?.Count / 320} B {_given.GetValueOrDefault(B)?.Count / 320} C {_given.GetValueOrDefault(C)?.Count / 320}");
        _router.Speaking(C, false);
        Play([Say(0, 7, (.2, 6)), Say(1, 7, (2, 5))], A, B);
        Assert.True(Clean(1, B) > .9, $"{Clean(1, B)}");
    }

    [Fact]
    public void Without_signs_the_second_voice_is_heard_and_named()
    {
        Meet(A, B);
        _router.Live = false;
        Play([Say(0, 8, (.2, 5)), Say(1, 8, (2, 6.5))]);
        var slots = _named.Where(n => n.User == A).Select(n => n.Slot).Append(A).ToArray();
        var others = _named.Where(n => n.User == B).Select(n => n.Slot).Append(B).ToArray();
        Assert.True(Clean(0, slots) > .85 && Clean(1, others) > .9, $"{Clean(0, slots)} {Clean(1, others)}");
        Assert.Equal(0, Clean(0, others));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void A_third_voice_joins_two_others_and_nobody_says_so()
    {
        Meet(A, B, C);
        _router.Live = false;
        Play([Say(0, 10, (.2, 7)), Say(1, 10, (1.5, 8)), Say(2, 10, (3.5, 7.5))]);
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .9 && Clean(2, LinesOf(C)) > .9, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))} {Clean(2, LinesOf(C))}");
        Assert.Equal(0, Clean(2, LinesOf(A)) + Clean(2, LinesOf(B)));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    /// <param name="strange">Noticed at once, or only when all that was said is put in order.</param>
    [Theory, InlineData(4), InlineData(1000)]
    public void Words_in_the_place_of_somebody_silent_are_not_taken_for_theirs(float strange)
    {
        Hear(false, strange: strange);
        Meet(3, A, B, C);
        _router.Live = false;
        _knowing.Careless = true;
        Play([Say(3, 10, (.2, 3.5)), Say(4, 10, (1.5, 8.5)), Say(5, 10, (3.6, 8))]);
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .9 && Clean(2, LinesOf(C)) > .9, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))} {Clean(2, LinesOf(C))}");
        Assert.True(Clean(2, LinesOf(A)) < .1);
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void Whoever_takes_over_without_a_pause_gets_all_their_words()
    {
        Meet(A, B);
        _router.Live = false;
        Play([Say(0, 8, (.2, 3)), Say(1, 8, (3, 3.8), (3.95, 7))]);
        Assert.True(Clean(1, LinesOf(B)) > .85 && Clean(0, LinesOf(A)) > .95, $"{Clean(1, LinesOf(B))} {Clean(0, LinesOf(A))}");
    }

    /// <param name="again">When the first one goes on, beside the second.</param>
    [Theory, InlineData(3), InlineData(3.04), InlineData(3.08), InlineData(3.12), InlineData(3.16), InlineData(3.2), InlineData(3.24)]
    public void Whoever_goes_on_beside_the_next_one_gets_no_word_twice(double again)
    {
        Meet(A, B);
        _router.Live = false;
        Play([Say(0, 9, (.2, 2.9), (again, 6)), Say(1, 9, (3, 8))]);
        Assert.True(Twice(0, LinesOf(A)) + Twice(1, LinesOf(B)) == 0, $"{Twice(0, LinesOf(A))} {Twice(1, LinesOf(B))}");
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .85, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))}");
    }

    [Fact]
    public void A_program_with_one_voice_is_one_line_without_any_delay()
    {
        Hear(program: true);
        Play([Say(0, 14, (.3, 3), (3.4, 5), (6.2, 9), (9.1, 13))]);
        Assert.Equal(_voices[0], _given[VoiceRouter.Whole]);
        Assert.Equal((1, 0), (_given.Count, _strangers.Count));
        Assert.Equal(0, _knowing.Looks);
    }

    [Fact]
    public void A_second_voice_in_a_program_gets_lines_of_its_own()
    {
        Hear(program: true);
        Play([Say(0, 22, (.3, 5), (5.4, 7), (14, 16.5)), Say(1, 22, (7.6, 9), (9.3, 13), (17, 19), (19.4, 21))]);
        Assert.Equal([2UL], _strangers);
        // What it said before it was clear that there are two is taken back.
        Assert.True(Clean(1, LinesOf(2)) > .95, $"{Clean(1, LinesOf(2))}");
        Assert.True(Clean(0, [VoiceRouter.Whole, .. LinesOf(1)]) > .95);
        Assert.Equal(0, Clean(0, LinesOf(2)) + Clean(1, [VoiceRouter.Whole, .. LinesOf(1)]));
        Assert.Equal(0, _knowing.Looks);
    }

    [Fact]
    public void Two_new_voices_in_a_program_are_noticed_at_the_same_moment()
    {
        Hear(program: true);
        Play([Say(3, 16, (.3, 5)), Say(4, 16, (6, 7.4), (10.8, 13.2)), Say(5, 16, (7.7, 10.5))]);
        Assert.Equal([2UL, 3UL], _strangers.Order());
        var (one, other) = Clean(1, LinesOf(2)) > .5 ? (2UL, 3UL) : (3UL, 2UL);
        Assert.True(Clean(1, LinesOf(one)) > .95 && Clean(2, LinesOf(other)) > .95, $"{Clean(1, LinesOf(one))} {Clean(2, LinesOf(other))}");
        Assert.True(Clean(1, LinesOf(other)) + Clean(2, LinesOf(one)) < .02);
    }

    [Fact]
    public void Whoever_was_heard_first_in_a_program_is_the_first_voice()
    {
        Hear(program: true);
        var moved = new List<(ulong Who, long From, long Until)>();
        _router.Moved += (who, from, until) => moved.Add((who, _time - from / 16, _time - until / 16));
        // The second one says far more until it is clear that there are two.
        Play([Say(0, 18, (.3, 1.7), (13, 16)), Say(1, 18, (2.6, 7), (7.3, 12))]);
        Assert.Equal([2UL], _strangers);
        Assert.Equal(0, Clean(0, LinesOf(2)));
        Assert.NotEmpty(moved);
        Assert.All(moved, m => Assert.True(m is { Who: 2, From: > 2000, Until: < 12500 }, $"{m}"));
    }

    [Fact]
    public void Two_voices_at_once_in_a_program_are_taken_apart()
    {
        Hear(program: true);
        Play([Say(0, 16, (.3, 5), (5.4, 11)), Say(1, 16, (8, 10), (10.3, 14.5))]);
        Assert.Equal([2UL], _strangers);
        Assert.True(Clean(0, [VoiceRouter.Whole, .. LinesOf(1)]) > .85 && Clean(1, LinesOf(2)) > .9, $"{Clean(0, [VoiceRouter.Whole, .. LinesOf(1)])} {Clean(1, LinesOf(2))}");
        Assert.Equal(0, Clean(0, LinesOf(2)));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void One_look_at_the_window_shows_a_second_voice_that_was_not_noticed()
    {
        Meet(A, B, C);
        _router.Live = false;
        (_deaf, _looks) = (true, 50);
        Play([Say(0, 9, (.2, 7)), Say(1, 9, (2.6, 6)), Say(2, 9)], A, B, C);
        Assert.True(Clean(1, LinesOf(B)) > .9 && Clean(0, LinesOf(A)) > .9, $"{Clean(1, LinesOf(B))} {Clean(0, LinesOf(A))}");
        Assert.Equal(0, Clean(0, LinesOf(B)) + Clean(1, LinesOf(A)) + Clean(0, LinesOf(C)) + Clean(1, LinesOf(C)));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void Whoever_is_seen_beside_the_others_gets_a_place_among_them()
    {
        Meet(3, A, B, C);
        _router.Live = false;
        _looks = 50;
        // Too short to be noticed in what the others leave over.
        Play([Say(3, 10, (.2, 7)), Say(4, 10, (1.5, 8)), Say(5, 10, (3.6, 4.1))], A, B, C);
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .9 && Clean(2, LinesOf(C)) > .9, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))} {Clean(2, LinesOf(C))}");
        Assert.Equal(0, Clean(2, LinesOf(A)) + Clean(2, LinesOf(B)) + Clean(0, LinesOf(C)) + Clean(1, LinesOf(C)));
        Assert.Empty(_waiting);
        Assert.False(_router.Crowd);
    }

    [Fact]
    public void The_echo_of_the_others_is_not_taken_for_somebody_who_is_seen_to_be_silent()
    {
        Meet(A, B, C);
        _router.Live = false;
        _knowing.Echoes = true;
        _looks = 50;
        Play([Say(0, 13, (.2, 11)), Say(1, 13, (1.5, 11)), Say(2, 13, (3.2, 4.4))], A, B, C);
        Assert.True(Clean(0, LinesOf(A)) > .85 && Clean(1, LinesOf(B)) > .9 && Clean(2, LinesOf(C)) > .9, $"{Clean(0, LinesOf(A))} {Clean(1, LinesOf(B))} {Clean(2, LinesOf(C))}");
        // Six seconds follow in which it was silent.
        var loud = LinesOf(C).Where(_given.ContainsKey).Sum(l => _given[l].Chunk(Frame).Count(f => f.Any(s => Math.Abs((int)s) > 300)));
        Assert.InRange(loud, 55, 90);
        Assert.Empty(_waiting);
    }

    [Fact]
    public void Everything_said_in_one_go_follows_the_user()
    {
        Meet(A, B);
        _router.Live = false;
        Play([Say(1, 4, (.2, 2.4))]);
        var (slot, user) = _named[^1];
        Assert.Equal(B, user);
        _router.Correct(slot, A, 0, 0);
        Assert.Equal((slot, A), _named[^1]);
        // Nothing that is heard later changes this again.
        Play([Say(0, 8, (.2, 2.4), (4, 6))]);
        Assert.Equal(A, _named.Last(n => n.Slot == slot).User);
    }

    [Fact]
    public void A_voice_without_a_name_gets_the_one_the_user_gives_it()
    {
        // Nobody was ever seen speaking.
        foreach (var id in (ulong[])[A, B, C]) _router.Place(id);
        Play([Say(0, 12, (.2, 3), (4, 7), (8, 11))]);
        Assert.Equal([1UL], _strangers);
        var said = LinesOf(1)[..^1];
        Assert.NotEmpty(said);
        var recognised = new List<(ulong, ulong)>();
        _router.Recognised += (one, other) => recognised.Add((one, other));
        _router.Identify(1, B);
        Assert.Equal([(1UL, B)], recognised);
        _named.Clear();
        Play([Say(0, 6, (.2, 3))]);
        Assert.Equal(B, _named[^1].User);
        Assert.Equal([1UL], _strangers);
    }

    [Fact]
    public void The_user_hears_a_voice_in_a_program_that_was_not_noticed()
    {
        Hear(program: true);
        var moved = new List<ulong>();
        _router.Moved += (who, from, until) => { Assert.True(from > until && until >= 0); moved.Add(who); };
        Play([Say(0, 8, (.3, 5))]);
        // Too short to be taken for somebody else.
        Play([Say(1, 3, (.3, 1.1))]);
        Assert.Empty(_strangers);
        Assert.Equal(2UL, _router.Correct(1, 0, _time - 2700, _time - 1900));
        Assert.Equal([2UL], _strangers);
        Assert.Equal([2UL], moved);
        // From now on it is known.
        Play([Say(1, 6, (.3, 3))]);
        Assert.Equal([2UL], _strangers);
        Assert.True(Clean(0, LinesOf(2)) > .9, $"{Clean(0, LinesOf(2))}");
        Play([Say(0, 6, (.3, 3))]);
        Assert.Equal(0, Clean(0, LinesOf(2)));
    }

    [Fact]
    public void Putting_one_name_right_does_not_turn_the_others_around()
    {
        Hear(program: true);
        foreach (var voice in (int[])[0, 3, 0, 3, 0]) Play([Say(voice, 6, (.3, 4))]);
        var names = Names();
        Assert.Equal([1UL, 2UL], names.Values.Distinct().Order());
        // The second one says something in the voice of the first one, and only the user knows.
        Play([Say(3, 3, (.3, 1.2))]);
        Play([Say(0, 3, (.3, 1.2))]);
        var slot = _named.Last(n => VoiceRouter.IsSlot(n.Slot)).Slot;
        _router.Correct(slot, 2, 0, 0);
        Play([Say(0, 6, (.3, 4))]);
        Assert.Equal(1UL, Names().Last().Value);
        Play([Say(3, 6, (.3, 4))]);
        Assert.Equal(2UL, Names().Last().Value);
        Assert.Equal(2UL, Names()[slot]);
        foreach (var (line, who) in names) Assert.Equal(who, Names()[line]);

        SortedDictionary<ulong, ulong> Names() => new(_named.Where(n => VoiceRouter.IsSlot(n.Slot) && n.User != 0).GroupBy(n => n.Slot).ToDictionary(g => g.Key, g => g.Last().User));
    }

    [Fact]
    public void A_forgotten_voice_of_a_program_is_back_when_the_user_names_it()
    {
        Hear(program: true);
        Play([Say(0, 8, (.3, 5))]);
        Play([Say(1, 6, (.3, 4))]);
        var slot = _named.Last(n => VoiceRouter.IsSlot(n.Slot)).Slot;
        // After hundreds of sentences of others nothing is left of the fifth voice, but the user still sees it in the list.
        Assert.Equal(5UL, _router.Correct(slot, 5, 0, 0));
        Play([Say(0, 6, (.3, 3))]);
        Assert.Equal(0, Clean(0, LinesOf(5)));
        Play([Say(1, 6, (.3, 3))]);
        Assert.True(Clean(0, LinesOf(5)) > .9, $"{Clean(0, LinesOf(5))}");
        // Whoever is heard for the first time after that gets a number of their own.
        Play([Say(2, 8, (.3, 5))]);
        Assert.Equal(6UL, _strangers[^1]);
    }

    [Fact]
    public void Broken_networks_do_not_stop_anything()
    {
        var folder = Directory.CreateTempSubdirectory("talkie").FullName;
        foreach (var name in (string[])["apart.bin", "voices.bin"]) File.WriteAllBytes(Path.Combine(folder, name), [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))]);
        using (var apart = new Apart(folder))
        using (var failed = new ManualResetEventSlim())
        {
            apart.Failed += _ => failed.Set();
            apart.Use(new(1, 28));
            Assert.True(failed.Wait(10_000) || !Splitter.Works);
            Assert.False(apart.Ready || apart.TooSlow);
        }
        Directory.Delete(folder, true);
    }

    [Fact]
    public void The_networks_that_come_with_Talkie_take_voices_apart()
    {
        if (!Splitter.Works) return;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "assets", "apart.bin"))) root = root.Parent!;
        var assets = Path.Combine(root.FullName, "assets");
        using Splitter alone = new(Path.Combine(assets, "apart.bin"), 1), together = new(Path.Combine(assets, "apart.bin"), 3);
        const int reach = 255 * Splitter.Hop, past = reach / 2;
        float[] Part(short[] voice) => [.. voice.AsSpan(0, reach).ToArray().Select(s => s / 32768f)];
        float[] low = Part(Say(0, 2.6, (.1, 2.6))), high = Part(Say(3, 2.6, (.1, 2.6))), mix = [.. low.Zip(high, (x, y) => x + y)];
        Guide one = new(Whose.Known, _prints.Print(Say(0, 2, (0, 2)))), two = new(Whose.Known, _prints.Print(Say(3, 2, (0, 2))));
        foreach (var few in (bool[])[false, true])
        {
            alone.Few = together.Few = few;
            float[] a = [.. low[..past], .. new float[reach - past]], b = [.. high[..past], .. new float[reach - past]], c = [.. a], d = [.. b];
            alone.Run(mix, one, two, a, b, past);
            together.Run(mix, one, two, c, d, past);
            // Real voices come apart much better than these made-up ones.
            Assert.True(Clear(low, a) + Clear(high, b) > Clear(low, mix) + Clear(high, mix) + 4, $"{Clear(low, a)} {Clear(high, b)}");
            // It does not matter how many threads share the work.
            for (var i = past; i < reach; i += 7) { Assert.Equal(a[i], c[i], .0005f); Assert.Equal(b[i], d[i], .0005f); }
        }
        // Nothing comes out of silence, and nobody is heard in it.
        float[] nothing = new float[reach], e = new float[reach], f = new float[reach];
        alone.Run(nothing, one, two, e, f, 0);
        Assert.True(e.Concat(f).All(x => Math.Abs(x) < .001f));
        var ears = new WhoSpeaks(Path.Combine(assets, "voices.bin"));
        for (var i = 0; i < 100; i++) { var (none, more) = ears.Hear(new float[WhoSpeaks.Step]); if (i > 20) Assert.True(none > .9f && more < .1f, $"{i} {none} {more}"); }

        // How far the voice stands out from what is wrong, in dB, in the part that was new.
        static double Clear(float[] real, float[] found)
        {
            double good = 0, bad = 0;
            for (var i = past; i < reach; i++) (good, bad) = (good + real[i] * real[i], bad + (found[i] - real[i]) * (found[i] - real[i]));
            return 10 * Math.Log10(good / (bad + 1e-9));
        }
    }

    [Fact]
    public void An_error_on_a_helping_thread_reaches_whoever_asked_for_the_work()
    {
        using var crew = new Crew(4);
        using var all = new Barrier(4);
        // Everybody has to be there, so three of the four fail on threads of the crew.
        Assert.Throws<InvalidOperationException>(() => crew.Run(4, (_, hand) => { all.SignalAndWait(); if (hand > 0) throw new InvalidOperationException(); }));
        var done = 0;
        crew.Run(100, (_, _) => Interlocked.Increment(ref done));
        Assert.Equal(100, done);
    }

    [Fact]
    public void Words_nobody_remembers_change_nothing()
    {
        Hear(program: true);
        Assert.Equal(0UL, _router.Correct(1, 0, 0, 1000));
        Assert.Empty(_strangers);
    }

    [Fact]
    public void The_user_knows_better()
    {
        Meet(A, B);
        var high = _prints.Hear(Say(1, 2, (0, 2)));
        var before = _prints.Same(A, high);
        // Discord showed the wrong sign.
        var since = _time;
        Play([Say(1, 3, (.2, 2.4))], A);
        _router.Speaking(A, false);
        Play([Say(1, 2)]);
        _router.Correct(A, B, since, _time);
        Assert.True(_prints.Same(A, high) < before + 1, $"{before} {_prints.Same(A, high)}");
        Assert.True(_prints.Same(B, high) > 3, $"{_prints.Same(B, high)}");
    }
}
