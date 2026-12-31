using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>Puts what was said into another language, also while only the beginning of it is known.</summary>
public interface ITranslator : IDisposable
{
    /// <param name="familiar">Address one person the way friends do, unless the source does not.</param>
    string Translate(string text, string source, string target, CancellationToken cancel = default, bool familiar = true);
}

/// <summary>VoxNexus-MT 0.6B (INT4) on the CPU. Fast enough to retranslate a sentence on every new word.</summary>
public sealed class FastTranslator : ITranslator
{
    const int Layers = 6, Capacity = 512, HeadDim = 256, Bos = 2;
    internal const int Eos = 1;
    static readonly string[] EncIn = ["tokens", "attention_mask", WordWeights.Pieces], EncOut = ["n_layer_cross_k", "n_layer_cross_v"];
    static readonly string[] DecIn = ["tokens", "in_n_layer_self_k_cache", "in_n_layer_self_v_cache", "n_layer_cross_k", "n_layer_cross_v", "attention_mask", "offset", WordWeights.Pieces];

    readonly int _threads;
    readonly string _words;
    readonly string[] _encIn, _decIn, _decOut;
    readonly InferenceSession _encoder, _decoder;
    readonly WordWeights _weights;
    readonly WordTable? _table;
    readonly Dictionary<string, WordChoice> _choices = [];
    readonly Dictionary<string, KnownWords?> _known = [];
    readonly VoxTokenizer _tokenizer;
    readonly RunOptions _run = new();
    readonly long[] _offset = new long[1];
    readonly OrtValue _vOffset;
    /// <summary>What the model remembers of the sentence so far, for usual and for very long ones. Every step carries all of it along.</summary>
    readonly Dictionary<int, (OrtValue[] K, OrtValue[] V)> _memory = [];
    /// <summary>What every translation into a language begins with.</summary>
    readonly Dictionary<string, long[]> _openings = [];
    readonly List<(string Way, List<int> Text, List<int> Result)> _recent = [];
    readonly float[] _kept = new float[Doubt.Room];
    float[] _thoughts = [], _looked = [];

    /// <summary>How many guessed pieces of the translation are checked at once.</summary>
    internal int Foresight { get; init; } = Draft.Most;
    /// <summary>
    /// How much better a new word must be than the one already on the screen. Without this a quarter more of what has been
    /// read is taken back; the finished sentences are as good either way (COMET-22 on 178 everyday lines).
    /// </summary>
    internal float Loyalty { get; init; } = 1.5f;
    /// <summary>How much worse than the best a piece may be that makes a real word of one that does not exist.</summary>
    internal float Nearness { get; init; } = 2;
    /// <summary>The same for a real word that is only one letter away.</summary>
    internal float Likeness { get; init; } = 4;

    /// <summary>The exact table of word pieces lies beside the folder of the model.</summary>
    public const string Table = ".words";

    /// <param name="words">Which pieces of words each language uses.</param>
    public FastTranslator(string directory, string words, int threads)
    {
        (_words, _threads, _table) = (words, threads, WordTable.Open(directory + Table));
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        o.AddSessionConfigEntry("session.model_external_initializers_file_folder_path", directory);
        var encoder = File.ReadAllBytes(Path.Combine(directory, "encoder.onnx"));
        _encoder = new InferenceSession(_table == null ? encoder : WordWeights.WithoutTable(encoder), o);
        _weights = new WordWeights(directory, _table != null);
        (_encIn, _decIn) = _table == null ? (EncIn[..^1], DecIn[..^1]) : (EncIn, DecIn);
        _decOut = [_weights.Thoughts, "out_n_layer_self_k_cache", "out_n_layer_self_v_cache"];
        _decoder = new InferenceSession(_weights.Rest, o);
        _tokenizer = new VoxTokenizer(Path.Combine(directory, "tokenizer.json"));
        _vOffset = OrtValue.CreateTensorValueFromMemory(_offset, [1]);
    }

    (OrtValue[] K, OrtValue[] V) Memory(int places)
    {
        var size = places <= 128 ? 128 : Capacity;
        OrtValue Room() => OrtValue.CreateTensorValueFromMemory(new float[Layers * size * HeadDim], [Layers, 1, 1, size, HeadDim]);
        return _memory.TryGetValue(size, out var m) ? m : _memory[size] = ([Room(), Room()], [Room(), Room()]);
    }

    WordChoice Choice(string target) => _choices.TryGetValue(target, out var c) ? c : _choices[target] = new(_weights, _table, WordLists.Read(_words, target), _tokenizer.Id("▁"), _threads);

    KnownWords? Known(string target) => _known.TryGetValue(target, out var w) ? w : _known[target] = Nearness > 0 ? KnownWords.Read(Path.Combine(Path.GetDirectoryName(_words)!, "known.bin"), target) : null;

    public static bool Supports(string language) => Languages.Find(language)?.Flores != null;

    /// <summary>Not thread-safe: one worker owns the translator.</summary>
    /// <param name="familiar">Address one person the way friends do, unless the source does not.</param>
    public string Translate(string text, string source, string target, CancellationToken cancel = default, bool familiar = true)
    {
        text = text.Trim();
        if (text.Length == 0) return "";
        var friends = familiar;
        // English has just one word for you.
        familiar &= target != "en" && Address.Greeting(source) != null && Address.Greeting(target) != null && !Address.IsShared(text, source);
        var original = text;
        if (familiar) text = Address.Greeting(source) + (Languages.Unspaced(source) ? "" : " ") + text;
        int src = _tokenizer.Id($"<src={Languages.Find(source)?.Flores}>"), tgt = _tokenizer.Id($"<tgt={Languages.Find(target)?.Flores}>");
        if (src < 0 || tgt < 0) throw new NotSupportedException($"{source} → {target}");
        var body = _tokenizer.Encode(text);
        if (body.Count > 400) body.RemoveRange(400, body.Count - 400);
        long[] ids = [Bos, src, tgt, .. body.Select(i => (long)i), Eos], mask = new long[ids.Length];
        Array.Fill(mask, 1L);

        using var vIds = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
        using var vMask = OrtValue.CreateTensorValueFromMemory(mask, [1, mask.Length]);
        using var vPieces = Look(ids);
        using var cross = _encoder.Run(_run, _encIn, vPieces == null ? [vIds, vMask] : [vIds, vMask, vPieces], EncOut);

        var way = $"{source}>{target}{(familiar ? "+" : "")}";
        var guess = new Draft(Remembered(way, body));
        long[] opening = familiar ? Opening(target) : [Bos];
        var output = new List<int>(64);
        var limit = Math.Min(Capacity - 32, body.Count * 2 + 24);
        var choice = Choice(target);
        var names = body.Distinct().Where(p => !choice.Has(p) && _tokenizer.IsLatin(p)).Select(p => (p, _table?.Read(p) ?? _weights.Row(p))).ToList();
        var numbers = original.Any(char.IsDigit);
        var doubt = Known(target) is { } known ? new Doubt(known, _tokenizer, choice, target, original, Nearness, Likeness, _kept) : null;
        var (k, v) = Memory(opening.Length + limit);
        int at = 0, side = 0;
        for (var over = false; !over;)
        {
            cancel.ThrowIfCancellationRequested();
            // Several words are checked in one go: those that are certain already, and those that the draft has next.
            var ahead = guess.Next(output, Math.Min(Foresight, limit - output.Count - 1));
            long[] certain = output.Count == 0 ? opening : [.. output.Skip(at - opening.Length).Select(i => (long)i)], feed = [.. certain, .. ahead.Select(i => (long)i)];
            if (_thoughts.Length < feed.Length * WordWeights.Width) _thoughts = new float[feed.Length * WordWeights.Width];
            _offset[0] = at;
            using var vFeed = OrtValue.CreateTensorValueFromMemory(feed, [1, feed.Length]);
            using var vThoughts = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, _thoughts.AsMemory(0, feed.Length * WordWeights.Width), [1, feed.Length, WordWeights.Width]);
            using var vNext = Look(feed);
            OrtValue[] given = [vFeed, k[side], v[side], cross[0], cross[1], vMask, _vOffset];
            _decoder.Run(_run, _decIn, vNext == null ? given : [.. given, vNext], _decOut, [vThoughts, k[side ^ 1], v[side ^ 1]]);
            (side, at) = (side ^ 1, at + certain.Length);
            var fresh = _thoughts.AsMemory((certain.Length - 1) * WordWeights.Width, (ahead.Count + 1) * WordWeights.Width);
            choice.Score(fresh, ahead.Count + 1);
            for (var i = 0; ; i++)
            {
                // There was something behind the greeting, so there is something to say.
                var thoughts = fresh.Span.Slice(i * WordWeights.Width, WordWeights.Width);
                var (next, score) = choice.Best(i, thoughts, names, output.Count > 0 || !familiar, numbers, i < ahead.Count ? ahead[i] : -1, Loyalty);
                doubt?.Note(output.Count, next, score, thoughts);
                if (doubt?.Change(output, next) is { } place) { at = opening.Length + place; break; }
                if (over = next == Eos) break;
                output.Add(next);
                if (over = Repeats(output) || output.Count >= limit) break;
                if (i == ahead.Count || ahead[i] != next) break;
                at++;
            }
        }
        Remember(way, body, output);
        var result = _tokenizer.Decode(output).Trim();
        if (target != "tr") return result;
        result = Address.Repaired(result);
        return friends ? Address.Familiar(result, original, source) : result;
    }

    /// <summary>What the exact table says about these pieces, or nothing without one.</summary>
    OrtValue? Look(long[] pieces)
    {
        if (_table == null) return null;
        var size = pieces.Length * WordWeights.Width;
        if (_looked.Length < size) _looked = new float[size];
        for (var i = 0; i < pieces.Length; i++) _table.Read((int)pieces[i], _looked.AsSpan(i * WordWeights.Width, WordWeights.Width));
        return OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, _looked.AsMemory(0, size), [1, pieces.Length, WordWeights.Width]);
    }

    long[] Opening(string target) => _openings.TryGetValue(target, out var o) ? o : _openings[target] = [Bos, .. _tokenizer.Encode(Address.Greeting(target)!).Select(i => (long)i)];

    /// <summary>The translation of the most similar text of late. A sentence that has grown by a word is mostly translated as before.</summary>
    List<int> Remembered(string way, List<int> text)
    {
        var best = -1;
        var most = 0;
        for (var i = 0; i < _recent.Count; i++)
        {
            var (w, old, _) = _recent[i];
            if (w != way) continue;
            int shorter = Math.Min(old.Count, text.Count), alike = 0, end = 0;
            while (alike < shorter && old[alike] == text[alike]) alike++;
            while (end < shorter - alike && old[^(end + 1)] == text[^(end + 1)]) end++;
            if (alike + end > most && (alike + end) * 2 >= old.Count) (best, most) = (i, alike + end);
        }
        return best < 0 ? [] : _recent[best].Result;
    }

    void Remember(string way, List<int> text, List<int> result)
    {
        // What it grew out of is of no more use.
        _recent.RemoveAll(r => r.Way == way && text.Count >= r.Text.Count && r.Text.Take(r.Text.Count - 1).SequenceEqual(text.Take(r.Text.Count - 1)));
        if (_recent.Count >= 16) _recent.RemoveAt(0);
        _recent.Add((way, text, [.. result]));
    }

    // Greedy decoding can fall into a loop on noise; stop once a short pattern occurred four times in a row.
    internal static bool Repeats(List<int> t)
    {
        for (var n = 1; n <= 6; n++)
        {
            if (t.Count < n * 4) return false;
            var same = true;
            for (var i = 1; i <= n * 3 && same; i++) same = t[^i] == t[^(i + n)];
            if (same) { t.RemoveRange(t.Count - n * 3, n * 3); return true; }
        }
        return false;
    }

    public void Dispose()
    {
        _encoder.Dispose(); _decoder.Dispose(); _run.Dispose(); _vOffset.Dispose();
        foreach (var c in _choices.Values) c.Dispose();
        foreach (var x in _memory.Values.SelectMany(m => m.K.Concat(m.V))) x.Dispose();
        _weights.Dispose();
        _table?.Dispose();
    }
}
