using System.Numerics.Tensors;
using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>VoxNexus-MT 0.6B (INT4) on the CPU. Fast enough to retranslate a sentence on every new word.</summary>
public sealed class FastTranslator : IDisposable
{
    const int Layers = 6, Capacity = 512, HeadDim = 256, Vocab = 128219, Bos = 2, Eos = 1;
    static readonly string[] EncIn = ["tokens", "attention_mask"], EncOut = ["n_layer_cross_k", "n_layer_cross_v"];
    static readonly string[] DecIn = ["tokens", "in_n_layer_self_k_cache", "in_n_layer_self_v_cache", "n_layer_cross_k", "n_layer_cross_v", "attention_mask", "offset"];
    static readonly string[] DecOut = ["logits", "out_n_layer_self_k_cache", "out_n_layer_self_v_cache"];

    readonly InferenceSession _encoder, _decoder;
    readonly VoxTokenizer _tokenizer;
    readonly RunOptions _run = new();
    readonly long[] _token = new long[1], _offset = new long[1];
    readonly float[] _logits = new float[Vocab];
    readonly OrtValue _vToken, _vOffset, _vLogits;
    readonly OrtValue[] _k, _v;

    public FastTranslator(string directory, int threads)
    {
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _encoder = new InferenceSession(Path.Combine(directory, "encoder.onnx"), o);
        _decoder = new InferenceSession(Path.Combine(directory, "decoder.onnx"), o);
        _tokenizer = new VoxTokenizer(Path.Combine(directory, "tokenizer.json"));
        _vToken = OrtValue.CreateTensorValueFromMemory(_token, [1, 1]);
        _vOffset = OrtValue.CreateTensorValueFromMemory(_offset, [1]);
        _vLogits = OrtValue.CreateTensorValueFromMemory(_logits, [1, 1, Vocab]);
        OrtValue Cache() => OrtValue.CreateTensorValueFromMemory(new float[Layers * Capacity * HeadDim], [Layers, 1, 1, Capacity, HeadDim]);
        _k = [Cache(), Cache()];
        _v = [Cache(), Cache()];
    }

    public static bool Supports(string language) => Languages.Find(language)?.Flores != null;

    /// <summary>Not thread-safe: one worker owns the translator.</summary>
    public string Translate(string text, string source, string target, CancellationToken cancel = default)
    {
        text = text.Trim();
        if (text.Length == 0) return "";
        int src = _tokenizer.Id($"<src={Languages.Find(source)?.Flores}>"), tgt = _tokenizer.Id($"<tgt={Languages.Find(target)?.Flores}>");
        if (src < 0 || tgt < 0) throw new NotSupportedException($"{source} → {target}");
        var body = _tokenizer.Encode(text);
        if (body.Count > 400) body.RemoveRange(400, body.Count - 400);
        long[] ids = [Bos, src, tgt, .. body.Select(i => (long)i), Eos], mask = new long[ids.Length];
        Array.Fill(mask, 1L);

        using var vIds = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
        using var vMask = OrtValue.CreateTensorValueFromMemory(mask, [1, mask.Length]);
        using var cross = _encoder.Run(_run, EncIn, [vIds, vMask], EncOut);

        var output = new List<int>(64);
        var limit = Math.Min(Capacity - 2, body.Count * 2 + 24);
        var current = Bos;
        for (var step = 0; step < limit; step++)
        {
            cancel.ThrowIfCancellationRequested();
            _token[0] = current;
            _offset[0] = step;
            int a = step & 1, b = 1 - a;
            _decoder.Run(_run, DecIn, [_vToken, _k[a], _v[a], cross[0], cross[1], vMask, _vOffset], DecOut, [_vLogits, _k[b], _v[b]]);
            current = TensorPrimitives.IndexOfMax<float>(_logits);
            if (current == Eos) break;
            output.Add(current);
            if (Repeats(output)) break;
        }
        return _tokenizer.Decode(output).Trim();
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
        _encoder.Dispose(); _decoder.Dispose(); _run.Dispose();
        _vToken.Dispose(); _vOffset.Dispose(); _vLogits.Dispose();
        foreach (var x in _k.Concat(_v)) x.Dispose();
    }
}
