using System.Numerics;

namespace Talkie.Voices;

/// <summary>
/// Puts pieces of speech together, each of them from one pause to the next, so that the whole is as likely as possible:
/// people differ, the lines of one person differ a little, and so do the pieces of a line. Nothing is final before the end.
/// When the first words of two people were taken for those of one, their next ones show it, and everything finds its place.
/// </summary>
sealed class Puzzle
{
    /// <summary>
    /// How much the lines of one person wander, and a second of a line from the rest of it. Fitted on 80 conversations
    /// with everything that goes wrong in them, so a piece counts for less than one that was heard alone in a quiet room.
    /// </summary>
    const float Wander = .1f, Short = 1.2f;
    /// <summary>What is certain about a voice was weighed for a quiet room.</summary>
    const float Certain = .5f;
    /// <summary>Nobody says two things at once. But an echo of somebody may be left in the voice of another.</summary>
    public const float Clash = 10;
    /// <summary>After a pause inside a line somebody else goes on in one case out of five.</summary>
    static readonly float Stays = MathF.Log(.8f), Goes = MathF.Log(.2f);

    readonly float[] _apart;
    readonly int _size, _certain, _free;
    readonly float _price;
    /// <summary>For every piece: its line, how much it weighs, its sum, the pieces that were said meanwhile, and what else speaks for the voices with a name.</summary>
    readonly int[] _line;
    readonly float[] _weight;
    readonly float[][] _sum, _fits;
    readonly int[][] _beside;
    readonly List<Group?> _groups = [];
    int[] _at = [];
    /// <summary>The pieces that are on the move.</summary>
    readonly float[] _moving;
    float _movingWeight;

    /// <summary>What one line contributes to a group.</summary>
    sealed class Share(int size)
    {
        public readonly float[] Sum = new float[size];
        public float Weight;
        public int Count;
    }

    sealed class Group(int size)
    {
        public readonly Dictionary<int, Share> Lines = [];
        /// <summary>All of its lines together, and what does not depend on the voice.</summary>
        public readonly float[] Sum = new float[size];
        public float Worth, Rest, Value;
        public int Count;
    }

    readonly record struct State(float Value, float Worth, float Rest);

    /// <param name="pieces">Those of one line follow each other in the order of time.</param>
    /// <param name="line">The line of each.</param>
    /// <param name="certain">Voices of which something is certain. Each keeps a group of its own, the first ones.</param>
    /// <param name="named">So many groups have a name already, the certain ones and those that follow.</param>
    /// <param name="price">So much has to speak for every other voice.</param>
    /// <param name="beside">Which two of the pieces cannot be from one person, because they were said at the same time.</param>
    /// <param name="fits">What else speaks for it that a piece belongs to a group with a name.</param>
    public Puzzle(Likeness like, IReadOnlyList<Heard> pieces, IReadOnlyList<int> line, IReadOnlyList<Heard> certain, int named, float price, Func<int, int, bool> beside, Func<int, int, float> fits)
    {
        (_apart, _certain, _free, _price) = (like.Apart, certain.Count, named, price);
        _size = _apart.Length;
        _moving = new float[_size];
        _line = [.. line];
        _weight = [.. pieces.Select(p => p.Seconds / Short)];
        _sum = [.. pieces.Select((p, i) => Array.ConvertAll(p.Sum, v => v * _weight[i] / p.Worth))];
        _fits = [.. pieces.Select((_, i) => Enumerable.Range(0, named).Select(g => fits(i, g)).ToArray())];
        _beside = [.. pieces.Select((_, i) => Enumerable.Range(0, pieces.Count).Where(j => _line[j] != _line[i] && beside(i, j)).ToArray())];
        foreach (var voice in certain)
        {
            var g = new Group(_size) { Worth = voice.Worth * Certain };
            for (var i = 0; i < _size; i++) g.Sum[i] = voice.Sum[i] * Certain;
            g.Value = Fit(g.Sum, g.Worth);
            _groups.Add(g);
        }
    }

    /// <summary>The group of every piece.</summary>
    public IReadOnlyList<int> At => _at;

    /// <summary>How likely all of it is (logarithm). Only the difference between two ways to lay the same pieces says something.</summary>
    public float Value => Total();

    /// <summary>Finds the best places for all pieces.</summary>
    /// <param name="at">Where they are at the beginning. The first groups are those with a name.</param>
    /// <returns>How much more likely everything is now than it was then (logarithm).</returns>
    public float Solve(IReadOnlyList<int> at)
    {
        _at = [.. Enumerable.Repeat(-1, at.Count)];
        for (var i = 0; i < at.Count; i++)
        {
            while (_groups.Count <= at[i]) _groups.Add(null);
            _groups[at[i]] ??= new(_size);
            Take(i, i + 1);
            Put(at[i], i, i + 1);
        }
        var before = Total();
        for (var round = 0; round < 8; round++)
        {
            var better = false;
            for (var from = 0; from < _at.Length;)
            {
                var to = from + 1;
                while (to < _at.Length && _line[to] == _line[from]) to++;
                for (var i = from; i < to; i++) better |= Move(i, i + 1);
                if (to - from > 1) better |= Move(from, to);
                for (var i = from + 1; i < to; i++) better |= Move(from, i) | Move(i, to);
                for (var i = from; i < to;)
                {
                    var end = i + 1;
                    while (end < to && _at[end] == _at[i]) end++;
                    if (end - i > 1 && end - i < to - from) better |= Move(i, end);
                    i = end;
                }
                from = to;
            }
            while (Merge()) better = true;
            if (!better && !Swap() && !Split()) break;
        }
        return Total() - before;
    }

    /// <summary>
    /// Two people who talk at the same time may have been mistaken for each other. Neither of them can move on their own
    /// then, the other one is in the way. So both change places at once. The same goes for a name: somebody who sounds a
    /// little like it was heard first, and when its owner spoke they had to be somebody else.
    /// </summary>
    bool Swap()
    {
        var found = false;
        for (var i = 0; i < _at.Length; i++)
            foreach (var j in _beside[i])
                if (j > i && _at[i] != _at[j]) found |= Exchange(k => _line[k] == _line[i] && _at[k] == _at[i], k => _line[k] == _line[j] && _at[k] == _at[j], _at[i], _at[j]);
        for (var a = 0; a < _certain; a++)
            for (var b = a + 1; b < _groups.Count; b++)
                if (_groups[b] is { Count: > 0 } || b < _certain && _groups[a]!.Count > 0) found |= Exchange(k => _at[k] == a, k => _at[k] == b, a, b);
        return found;

        bool Exchange(Func<int, bool> some, Func<int, bool> others, int a, int b)
        {
            int[] here = [.. Enumerable.Range(0, _at.Length).Where(some)], there = [.. Enumerable.Range(0, _at.Length).Where(others)];
            var before = Total();
            foreach (var k in here) Go(k, b);
            foreach (var k in there) Go(k, a);
            if (Total() > before + 1e-3f) return true;
            foreach (var k in here) Go(k, a);
            foreach (var k in there) Go(k, b);
            return false;
        }

        void Go(int k, int to)
        {
            Take(k, k + 1);
            Change(_groups[_at[k]]!, _line[k], -1, _moving, _movingWeight, 1);
            Put(to, k, k + 1);
        }
    }

    /// <summary>
    /// One group may hold the words of two people since the time when little was known of both. Taking out a single line
    /// gains nothing then, but all that sounds like it together does.
    /// </summary>
    bool Split()
    {
        var found = false;
        for (var g = 0; g < _groups.Count; g++)
        {
            if (_groups[g] is not { Lines.Count: > 1 } whole) continue;
            // What each line has in this group, from piece to piece.
            List<int[]> parts = [.. Enumerable.Range(0, _at.Length).Where(i => _at[i] == g).GroupBy(i => _line[i]).Select(l => l.ToArray())];
            var empty = _groups.FindIndex(Math.Max(_free, 0), x => x is null or { Count: 0 });
            if (empty < 0) { empty = _groups.Count; _groups.Add(null); }
            var (best, take) = (1e-3f, (bool[]?)null);
            for (var seed = 0; seed < parts.Count; seed++)
            {
                var (other, rest) = (new Group(_size), Copy(whole));
                var there = new bool[parts.Count];
                var gain = Price(empty) * -1;
                Bring(seed);
                for (var calm = false; !calm;)
                {
                    calm = true;
                    for (var k = 0; k < parts.Count; k++) if (!there[k] && rest.Lines.Count > 1 && Worthwhile(k)) { Bring(k); calm = false; }
                }
                gain += rest.Value + other.Value - whole.Value;
                for (var k = 0; k < parts.Count; k++) if (there[k]) foreach (var i in parts[k]) gain += Leaves(i);
                if (gain > best) (best, take) = (gain, there);

                bool Worthwhile(int k)
                {
                    var (line, share) = (_line[parts[k][0]], whole.Lines[_line[parts[k][0]]]);
                    return With(other, line, 1, share.Sum, share.Weight, share.Count).Value - other.Value + With(rest, line, -1, share.Sum, share.Weight, share.Count).Value - rest.Value > 0;
                }

                void Bring(int k)
                {
                    var (line, share) = (_line[parts[k][0]], whole.Lines[_line[parts[k][0]]]);
                    Change(other, line, 1, share.Sum, share.Weight, share.Count);
                    Change(rest, line, -1, share.Sum, share.Weight, share.Count);
                    there[k] = true;
                }

                // What else changes if a piece goes with the others of its line.
                float Leaves(int i) => _beside[i].Count(j => _at[j] == g && !there[parts.FindIndex(p => p[0] <= j && p[^1] >= j)]) * Clash - (g < _free ? _fits[i][g] : 0);
            }
            if (take == null) continue;
            _groups[empty] ??= new(_size);
            for (var k = 0; k < parts.Count; k++) if (take[k]) foreach (var i in parts[k]) { Take(i, i + 1); Change(whole, _line[i], -1, _moving, _movingWeight, 1); Put(empty, i, i + 1); }
            found = true;
        }
        return found;

        Group Copy(Group from)
        {
            var to = new Group(_size) { Worth = from.Worth, Rest = from.Rest, Value = from.Value, Count = from.Count };
            from.Sum.CopyTo(to.Sum, 0);
            foreach (var (line, share) in from.Lines)
            {
                var s = to.Lines[line] = new(_size) { Weight = share.Weight, Count = share.Count };
                share.Sum.CopyTo(s.Sum, 0);
            }
            return to;
        }
    }

    /// <summary>The one of some groups that this one would fit best. -1 if there is none.</summary>
    public int Nearest(int group, Func<int, bool> some) => Enumerable.Range(0, _groups.Count).Where(g => g != group && _groups[g] is { } other && (other.Count > 0 || g < _certain) && some(g)).DefaultIfEmpty(-1).MaxBy(g => g < 0 ? 0 : Gain(g, group));

    /// <summary>All pieces of one group belong to another one.</summary>
    void Join(int group, int to)
    {
        foreach (var (line, share) in _groups[group]!.Lines) Change(_groups[to]!, line, 1, share.Sum, share.Weight, share.Count);
        for (var i = 0; i < _at.Length; i++) if (_at[i] == group) _at[i] = to;
        _groups[group] = null;
    }

    float Price(int group) => group < _free ? 0 : _price;

    float Total()
    {
        var sum = 0f;
        for (var g = 0; g < _groups.Count; g++) if (_groups[g] is { } x && (x.Count > 0 || g < _certain)) sum += x.Value - Price(g);
        for (var i = 0; i < _at.Length; i++)
        {
            if (i + 1 < _at.Length && _line[i + 1] == _line[i]) sum += _at[i] == _at[i + 1] ? Stays : Goes;
            if (_at[i] < _free) sum += _fits[i][_at[i]];
            foreach (var j in _beside[i]) if (j > i && _at[j] == _at[i]) sum -= Clash;
        }
        return sum;
    }

    /// <summary>Takes these pieces of one line into the hand.</summary>
    void Take(int from, int to)
    {
        Array.Clear(_moving);
        _movingWeight = 0;
        for (var i = from; i < to; i++)
        {
            _movingWeight += _weight[i];
            var sum = _sum[i];
            for (var k = 0; k < _size; k++) _moving[k] += sum[k];
        }
    }

    void Put(int group, int from, int to)
    {
        Change(_groups[group]!, _line[from], 1, _moving, _movingWeight, to - from);
        for (var i = from; i < to; i++) _at[i] = group;
    }

    /// <summary>Looks for a better place for these pieces of one line, if they are together now.</summary>
    bool Move(int from, int to)
    {
        var home = _at[from];
        for (var i = from + 1; i < to; i++) if (_at[i] != home) return false;
        var (line, own) = (_line[from], _groups[home]!);
        Take(from, to);
        var last = own.Count == to - from;
        var leaves = With(own, line, -1, _moving, _movingWeight, to - from).Value - own.Value + (last ? Price(home) : 0) - Suits(home, from, to);
        var (best, place, empty) = (1e-3f, -1, -1);
        for (var g = 0; g < _groups.Count; g++)
        {
            if (g == home) continue;
            if (_groups[g] is { } other && (other.Count > 0 || g < _certain)) Try(g, other, 0);
            else if (g >= _free && empty < 0) empty = g;
        }
        // Somebody nobody has heard before.
        if (!last)
        {
            if (empty < 0) { empty = _groups.Count; _groups.Add(null); }
            Try(empty, _groups[empty] ??= new(_size), Price(empty));
        }
        if (place < 0) return false;
        Change(own, line, -1, _moving, _movingWeight, to - from);
        Put(place, from, to);
        return true;

        void Try(int g, Group other, float price)
        {
            var gain = leaves + With(other, line, 1, _moving, _movingWeight, to - from).Value - other.Value - price + Suits(g, from, to) + Next(from - 1, g) + Next(to, g);
            if (gain > best) (best, place) = (gain, g);
        }

        // What the neighbour in the same line has to say about it.
        float Next(int neighbour, int g) => neighbour < 0 || neighbour >= _at.Length || _line[neighbour] != line ? 0 : (_at[neighbour] == g ? Stays : Goes) - (_at[neighbour] == home ? Stays : Goes);
    }

    /// <summary>What speaks for these pieces in that group, or against them, besides the sound.</summary>
    float Suits(int group, int from, int to)
    {
        var sum = 0f;
        for (var i = from; i < to; i++)
        {
            if (group < _free) sum += _fits[i][group];
            foreach (var j in _beside[i]) if (_at[j] == group) sum -= Clash;
        }
        return sum;
    }

    /// <summary>Makes one group of the two that gain most by it.</summary>
    bool Merge()
    {
        var (best, one, two) = (1e-3f, -1, -1);
        for (var a = 0; a < _groups.Count; a++)
        {
            if (_groups[a] is not { } x || x.Count == 0 && a >= _certain) continue;
            for (var b = Math.Max(a + 1, _certain); b < _groups.Count; b++)
            {
                if (_groups[b] is not { Count: > 0 }) continue;
                var gain = Gain(a, b);
                if (gain > best) (best, one, two) = (gain, a, b);
            }
        }
        if (one < 0) return false;
        Join(two, one);
        return true;
    }

    /// <summary>What is gained if the second group becomes a part of the first.</summary>
    public float Gain(int a, int b)
    {
        var (x, y) = (_groups[a]!, _groups[b]!);
        var gain = Together(x, y) - x.Value - y.Value + Price(b);
        for (var i = 0; i < _at.Length; i++)
        {
            if (_at[i] != b) continue;
            gain += Suits(a, i, i + 1) - (b < _free ? _fits[i][b] : 0);
            if (i > 0 && _line[i - 1] == _line[i] && _at[i - 1] == a) gain += Stays - Goes;
            if (i + 1 < _at.Length && _line[i + 1] == _line[i] && _at[i + 1] == a) gain += Stays - Goes;
        }
        return gain;
    }

    float Together(Group x, Group y)
    {
        Span<float> sum = stackalloc float[_size];
        var (worth, rest) = (x.Worth + y.Worth, x.Rest + y.Rest);
        for (var k = 0; k < _size; k++) sum[k] = x.Sum[k] + y.Sum[k];
        foreach (var (line, two) in y.Lines)
        {
            if (!x.Lines.TryGetValue(line, out var one)) continue;
            var (w1, r1) = Weigh(one.Sum, default, 0, one.Weight);
            var (w2, r2) = Weigh(two.Sum, default, 0, two.Weight);
            var (w, r) = Weigh(one.Sum, two.Sum, 1, one.Weight + two.Weight);
            var (a, b, c) = (w1 / one.Weight, w2 / two.Weight, w / (one.Weight + two.Weight));
            for (var k = 0; k < _size; k++) sum[k] += (one.Sum[k] + two.Sum[k]) * c - one.Sum[k] * a - two.Sum[k] * b;
            (worth, rest) = (worth + w - w1 - w2, rest + r - r1 - r2);
        }
        return Fit(sum, worth) + rest;
    }

    /// <summary>What one line is worth, and the part of the likelihood that only its own pieces decide on.</summary>
    (float Worth, float Own) Weigh(ReadOnlySpan<float> sum, ReadOnlySpan<float> more, float sign, float weight)
    {
        var worth = 1 / (Wander + 1 / weight);
        var square = Vector<float>.Zero;
        for (var k = 0; k < _size; k += Vector<float>.Count)
        {
            var v = new Vector<float>(sum[k..]);
            if (sign != 0) v += sign * new Vector<float>(more[k..]);
            square += v * v;
        }
        return (worth, .5f * (weight - worth) * Vector.Sum(square) / (weight * weight) + .5f * _size * MathF.Log(worth / weight));
    }

    /// <summary>How a group would do with these pieces of a line, or without them.</summary>
    State With(Group g, int line, float sign, float[] sum, float weight, int count)
    {
        var had = g.Lines.GetValueOrDefault(line);
        var (w1, r1) = had == null ? (0, 0) : Weigh(had.Sum, default, 0, had.Weight);
        var (n, all) = ((had?.Count ?? 0) + (int)sign * count, (had?.Weight ?? 0) + sign * weight);
        var (w2, r2) = n <= 0 ? (0, 0) : had == null ? Weigh(sum, default, 0, all) : Weigh(had.Sum, sum, sign, all);
        var (a, b) = (had == null ? 0 : w1 / had.Weight, n <= 0 ? 0 : w2 / all);
        var worth = g.Worth - w1 + w2;
        var good = Vector<float>.Zero;
        // The share of the line goes from had * a to (had + sign * sum) * b.
        for (var k = 0; k < _size; k += Vector<float>.Count)
        {
            var v = new Vector<float>(g.Sum, k) + sign * b * new Vector<float>(sum, k);
            if (had != null) v += (b - a) * new Vector<float>(had.Sum, k);
            var apart = new Vector<float>(_apart, k);
            good += v * v * apart / (Vector<float>.One + apart * worth);
        }
        return new(.5f * (Vector.Sum(good) - Room(worth)) + g.Rest - r1 + r2, worth, g.Rest - r1 + r2);
    }

    void Change(Group g, int line, float sign, float[] sum, float weight, int count)
    {
        var state = With(g, line, sign, sum, weight, count);
        if (!g.Lines.TryGetValue(line, out var share)) g.Lines[line] = share = new(_size);
        var a = share.Count == 0 ? 0 : 1 / (Wander + 1 / share.Weight) / share.Weight;
        for (var k = 0; k < _size; k++) g.Sum[k] -= share.Sum[k] * a;
        share.Count += (int)sign * count;
        share.Weight += sign * weight;
        if (share.Count == 0) g.Lines.Remove(line);
        else
        {
            var b = 1 / (Wander + 1 / share.Weight) / share.Weight;
            for (var k = 0; k < _size; k++) g.Sum[k] += (share.Sum[k] += sign * sum[k]) * b;
        }
        (g.Value, g.Worth, g.Rest, g.Count) = (state.Value, state.Worth, state.Rest, g.Count + (int)sign * count);
    }

    float Fit(ReadOnlySpan<float> sum, float worth)
    {
        var good = Vector<float>.Zero;
        for (var k = 0; k < _size; k += Vector<float>.Count)
        {
            var (v, apart) = (new Vector<float>(sum[k..]), new Vector<float>(_apart, k));
            good += v * v * apart / (Vector<float>.One + apart * worth);
        }
        return .5f * (Vector.Sum(good) - Room(worth));
    }

    float Room(float worth)
    {
        var (sum, room) = (0.0, 1.0);
        foreach (var a in _apart)
        {
            room *= 1 + a * worth;
            if (room > 1e250) { sum += Math.Log(room); room = 1; }
        }
        return (float)(sum + Math.Log(room));
    }
}
