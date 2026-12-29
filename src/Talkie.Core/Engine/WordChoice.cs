using System.IO.MemoryMappedFiles;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>
/// The last step of the translator: which piece of a word comes next? The model knows 128 219 pieces of a hundred
/// languages. Comparing only those that the wanted language uses takes a tenth of the time and keeps foreign words out.
/// </summary>
sealed class WordChoice : IDisposable
{
    /// <summary>How many of the best pieces are compared once more with the exact table.</summary>
    const int End = 1, Close = 8;
    readonly InferenceSession _session;
    readonly RunOptions _run = new();
    readonly WordWeights _weights;
    readonly WordTable? _table;
    readonly int[] _pieces;
    readonly int _end, _space;
    readonly float[] _row = new float[WordWeights.Width];
    readonly (int Piece, float Score)[] _near = new (int, float)[Close];
    float[] _scores = [];
    int _count;

    /// <param name="table">The exact weights, if they are here.</param>
    /// <param name="space">The piece that is nothing but a space. Numbers begin with it.</param>
    public WordChoice(WordWeights weights, WordTable? table, int[] pieces, int space, int threads)
    {
        (_weights, _table, _pieces, _end, _space) = (weights, table, pieces, Array.IndexOf(pieces, End), Array.IndexOf(pieces, space));
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _session = new InferenceSession(weights.Model(pieces), o);
    }

    public bool Has(int piece) => Array.BinarySearch(_pieces, piece) >= 0;

    /// <summary>Scores all pieces for several places in a sentence at once.</summary>
    /// <param name="thoughts">What the model thinks at these places.</param>
    public void Score(Memory<float> thoughts, int places)
    {
        if (_scores.Length < places * _pieces.Length) _scores = new float[places * _pieces.Length];
        using var x = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, thoughts, [1, places, WordWeights.Width]);
        using var y = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, _scores.AsMemory(0, places * _pieces.Length), [1, places, _pieces.Length]);
        _session.Run(_run, ["x"], [x], ["y"], [y]);
    }

    /// <summary>The best pieces for the place that was asked for last.</summary>
    public ReadOnlySpan<(int Piece, float Score)> Near => _near.AsSpan(0, _count);

    /// <param name="names">Pieces of the original beyond the usual ones: names are taken over as they are.</param>
    /// <param name="silent">Whether the sentence may end here.</param>
    /// <param name="numbers">Whether the original has any. Without them a word is preferred to a number, which the model otherwise begins now and then when it does not know a word.</param>
    /// <param name="before">What stood here in the last translation, -1 = nothing. It stays if it is as good as the best but for this much.</param>
    public (int Piece, float Score) Best(int place, ReadOnlySpan<float> thoughts, IReadOnlyList<(int Piece, float[] Weights)> names, bool silent, bool numbers, int before = -1, float loyalty = 0)
    {
        var row = _scores.AsSpan(place * _pieces.Length, _pieces.Length);
        if (!silent) row[_end] = float.NegativeInfinity;
        if (!numbers && _space >= 0) row[_space] -= 1;
        var old = before >= 0 ? Array.BinarySearch(_pieces, before) : -1;
        var stays = old >= 0 ? Exactly(old, row[old], thoughts, numbers) : float.NegativeInfinity;
        var (best, score) = (End, float.NegativeInfinity);
        for (_count = 0; _count < Close; _count++)
        {
            var at = TensorPrimitives.IndexOfMax<float>(row);
            if (float.IsNegativeInfinity(row[at])) break;
            _near[_count] = (_pieces[at], Exactly(at, row[at], thoughts, numbers));
            row[at] = float.NegativeInfinity;
            if (_near[_count].Score > score) (best, score) = _near[_count];
        }
        foreach (var (piece, weights) in names)
            if (TensorPrimitives.Dot(thoughts, weights) is var s && s > score) (best, score) = (piece, s);
        return old >= 0 && stays >= score - loyalty ? (before, stays) : (best, score);
    }

    /// <summary>How well any piece would fit to these thoughts.</summary>
    public float Judge(int piece, ReadOnlySpan<float> thoughts) => TensorPrimitives.Dot(thoughts, _table?.Read(piece) ?? _weights.Row(piece));

    float Exactly(int at, float roughly, ReadOnlySpan<float> thoughts, bool numbers)
    {
        if (_table == null || float.IsNegativeInfinity(roughly)) return roughly;
        _table.Read(_pieces[at], _row);
        return TensorPrimitives.Dot(thoughts, _row) - (!numbers && at == _space ? 1 : 0);
    }

    public void Dispose() { _session.Dispose(); _run.Dispose(); }
}

/// <summary>
/// The model's table of word pieces, four times as exact as in its small files: with it the translator makes a fifth fewer
/// words that do not exist. A cut-out of its publisher's 8-bit version: 1152 numbers for each piece, then a factor for each piece.
/// </summary>
sealed unsafe class WordTable : IDisposable
{
    const int Width = WordWeights.Width, Pieces = 128219;
    readonly MemoryMappedFile _file;
    readonly MemoryMappedViewAccessor _view;
    readonly sbyte* _rows;
    readonly float* _factors;

    public static WordTable? Open(string file) => new FileInfo(file) is { Exists: true, Length: Pieces * (Width + 4L) } ? new(file) : null;

    WordTable(string file)
    {
        _file = MemoryMappedFile.CreateFromFile(file, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* start = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        _rows = (sbyte*)start;
        _factors = (float*)(start + (long)Pieces * Width);
    }

    public void Read(int piece, Span<float> row)
    {
        TensorPrimitives.ConvertTruncating(new ReadOnlySpan<sbyte>(_rows + (long)piece * Width, Width), row);
        TensorPrimitives.Multiply(row, _factors[piece], row);
    }

    public float[] Read(int piece)
    {
        var row = new float[Width];
        Read(piece, row);
        return row;
    }

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }
}

/// <summary>Takes the first and the last step off the translator's model files and hands out parts of the last one.</summary>
sealed unsafe class WordWeights : IDisposable
{
    public const int Width = 1152;
    const int Block = 32, Blocks = Width / Block, RowBytes = Width / 2, ScaleBytes = Blocks * 4;
    readonly MemoryMappedFile _file;
    readonly MemoryMappedViewAccessor _view;
    readonly byte* _weights, _scales;

    /// <summary>The model without its last step, and with as much memory as the caller gives it instead of always 512 places.</summary>
    public byte[] Rest { get; }
    /// <summary>What the rest ends with.</summary>
    public string Thoughts { get; }
    /// <summary>What the models begin with if somebody else looks up the pieces.</summary>
    public const string Pieces = "/embed_tokens/Gather_output_0";

    /// <param name="table">Whether the caller looks up the pieces in a table of its own.</param>
    public WordWeights(string directory, bool table)
    {
        var model = File.ReadAllBytes(Path.Combine(directory, "decoder.onnx"));
        if (table) model = WithoutTable(model);
        for (var at = 0; model.AsSpan(at).IndexOf<byte>([0x0a, 3, 8, 0x80, 4]) is >= 0 and var i; at += i + 5) new byte[] { 0x0a, 3, 0x12, 1, (byte)'c' }.CopyTo(model, at + i);

        string[] last = [];
        var places = new Dictionary<string, long>();
        var rest = new List<byte[]>();
        foreach (var part in Fields(model))
        {
            if (part.Number != 7) { rest.Add(part.Whole.ToArray()); continue; }
            var graph = new List<byte[]>();
            foreach (var f in Fields(part.Content))
                switch (f.Number)
                {
                    case 1 when Fields(f.Content).Any(x => x.Number == 2 && Text(x.Content) == "logits"):
                        last = [.. Fields(f.Content).Where(x => x.Number == 1).Select(x => Text(x.Content))];
                        break;
                    case 5 when last.Contains(Name(f.Content, 8)):
                        places[Name(f.Content, 8)] = long.Parse(Fields(f.Content).Where(x => x.Number == 13).Where(x => Name(x.Content, 1) == "offset").Select(x => Name(x.Content, 2)).First());
                        break;
                    case 12 when Name(f.Content, 1) == "logits":
                        graph.Add(Field(12, Value(last[0])));
                        break;
                    default:
                        graph.Add(f.Whole.ToArray());
                        break;
                }
            rest.Add(Field(7, Join(graph)));
        }
        if (last.Length != 3 || places.Count != 2) throw new InvalidDataException("decoder.onnx");
        (Rest, Thoughts) = (Join(rest), last[0]);

        _file = MemoryMappedFile.CreateFromFile(Path.Combine(directory, "shared_weights.data"), FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* start = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        _weights = start + places[last[1]];
        _scales = start + places[last[2]];
    }

    /// <summary>The model without its own table of pieces: it begins with what the table would have given.</summary>
    public static byte[] WithoutTable(byte[] model)
    {
        string[] table = [];
        byte[] Rest(ReadOnlyMemory<byte> content)
        {
            var graph = new List<byte[]>();
            foreach (var f in Fields(content))
                if (f.Number == 1 && Name(f.Content, 4) == "GatherBlockQuantized") table = [.. Fields(f.Content).Where(x => x.Number == 1).Select(x => Text(x.Content))];
                else if (f.Number == 13 && Name(f.Content, 1) == Pieces) graph.Add(Field(11, f.Content.ToArray()));
                else if (f.Number != 5 || !table.Contains(Name(f.Content, 8))) graph.Add(f.Whole.ToArray());
            return Join(graph);
        }
        var rest = Join([.. Fields(model).Select(f => f.Number == 7 ? Field(7, Rest(f.Content)) : f.Whole.ToArray())]);
        return table.Length == 3 ? rest : throw new InvalidDataException("GatherBlockQuantized");
    }

    /// <summary>A model that only scores these pieces.</summary>
    public byte[] Model(int[] pieces)
    {
        byte[] weights = new byte[pieces.Length * RowBytes], scales = new byte[pieces.Length * ScaleBytes];
        for (var i = 0; i < pieces.Length; i++)
        {
            new ReadOnlySpan<byte>(_weights + (long)pieces[i] * RowBytes, RowBytes).CopyTo(weights.AsSpan(i * RowBytes));
            new ReadOnlySpan<byte>(_scales + (long)pieces[i] * ScaleBytes, ScaleBytes).CopyTo(scales.AsSpan(i * ScaleBytes));
        }
        static byte[] Number(string name, int value) => Field(5, Join([Field(1, name), Field(3, value), Field(20, 2)]));
        static byte[] Tensor(string name, int kind, byte[] raw, params int[] sizes) => Field(5, Join([.. sizes.Select(s => Field(1, s)), Field(2, kind), Field(8, name), Field(9, raw)]));
        var step = Field(1, Join([Field(1, "x"), Field(1, "w"), Field(1, "s"), Field(2, "y"), Field(4, "MatMulNBits"), Field(7, "com.microsoft"),
            Number("K", Width), Number("N", pieces.Length), Number("bits", 4), Number("block_size", Block), Number("accuracy_level", 4)]));
        var graph = Join([step, Field(2, "words"), Tensor("w", 2, weights, pieces.Length, Blocks, Block / 2), Tensor("s", 1, scales, pieces.Length, Blocks), Field(11, Value("x")), Field(12, Value("y"))]);
        return Join([Field(1, 8), Field(7, graph), Field(8, Field(2, 17)), Field(8, Join([Field(1, "com.microsoft"), Field(2, 1)]))]);
    }

    /// <summary>The weights of one piece, written out.</summary>
    public float[] Row(int piece)
    {
        var row = new float[Width];
        byte* w = _weights + (long)piece * RowBytes;
        var s = (float*)(_scales + (long)piece * ScaleBytes);
        for (var i = 0; i < Width; i++) row[i] = ((i % 2 == 0 ? w[i / 2] & 15 : w[i / 2] >> 4) - 8) * s[i / Block];
        return row;
    }

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }

    // ---- just enough of the file format: numbered fields, each a number or a run of bytes --------------------------------

    static List<(int Number, ReadOnlyMemory<byte> Whole, ReadOnlyMemory<byte> Content)> Fields(ReadOnlyMemory<byte> data)
    {
        var list = new List<(int, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)>();
        var bytes = data.Span;
        var at = 0;
        while (at < bytes.Length)
        {
            var start = at;
            var tag = Read(bytes, ref at);
            var length = (tag & 7) switch { 0 => 0, 1 => 8, 2 => (int)Read(bytes, ref at), 5 => 4, _ => throw new InvalidDataException("onnx") };
            if ((tag & 7) == 0) Read(bytes, ref at);
            at += length;
            list.Add(((int)(tag >> 3), data[start..at], data[(at - length)..at]));
        }
        return list;
    }

    static ulong Read(ReadOnlySpan<byte> bytes, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = bytes[at++];
            value |= (ulong)(b & 127) << shift;
            if (b < 128) return value;
        }
    }

    static byte[] Write(ulong value)
    {
        var bytes = new List<byte>();
        for (; value > 127; value >>= 7) bytes.Add((byte)(value & 127 | 128));
        return [.. bytes, (byte)value];
    }

    static byte[] Field(int number, long value) => [.. Write((ulong)number << 3), .. Write((ulong)value)];
    static byte[] Field(int number, string text) => Field(number, Encoding.UTF8.GetBytes(text));
    static byte[] Field(int number, byte[] content) => Join([Write((ulong)number << 3 | 2), Write((ulong)content.Length), content]);
    /// <summary>A named array of numbers without fixed sizes.</summary>
    static byte[] Value(string name) => Join([Field(1, name), Field(2, Field(1, Field(1, 1)))]);
    static byte[] Join(IReadOnlyCollection<byte[]> parts)
    {
        var all = new byte[parts.Sum(p => p.Length)];
        var at = 0;
        foreach (var p in parts) { p.CopyTo(all, at); at += p.Length; }
        return all;
    }
    static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);
    static string Name(ReadOnlyMemory<byte> message, int number) => Text(Fields(message).First(f => f.Number == number).Content);
}

/// <summary>Which pieces each language uses, counted in everyday sentences and articles (tools/words.py).</summary>
static class WordLists
{
    static readonly string[] Languages = ["en", "tr", "de", "fr", "es", "pt", "ru", "uk", "it", "pl", "zh", "ja", "ko"];

    public static int[] Read(string file, string language)
    {
        var marks = MemoryMarshal.Cast<byte, ushort>(File.ReadAllBytes(file));
        var bit = 1 << Array.IndexOf(Languages, language);
        var list = new List<int>(40000);
        for (var i = 0; i < marks.Length; i++) if ((marks[i] & bit) != 0) list.Add(i);
        return [.. list];
    }
}
