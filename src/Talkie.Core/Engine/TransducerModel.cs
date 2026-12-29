using System.Globalization;
using System.Numerics.Tensors;
using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>Runs the Korean and the Japanese recogniser, whose kinds sherpa-onnx does not know yet, directly in ONNX Runtime.</summary>
sealed class TransducerModel : IEar
{
    const int Durations = 5;
    readonly InferenceSession _encoder, _decoder, _joiner;
    readonly RunOptions _run = new();
    readonly Spectrum _spectrum;
    readonly string[] _tokens;
    readonly int _blank, _context, _patience;
    /// <summary>Haas remembers the text in a state, TinyASR looks at the last few tokens.</summary>
    readonly bool _haas;

    public TransducerModel(string folder, int threads)
    {
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        using var one = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        _encoder = new(Path.Combine(folder, "encoder.int8.onnx"), o);
        _decoder = new(Path.Combine(folder, "decoder.int8.onnx"), one);
        _joiner = new(Path.Combine(folder, "joiner.int8.onnx"), one);
        _haas = _decoder.InputMetadata.ContainsKey("state0");
        _spectrum = _haas ? Spectrum.Nemo() : Spectrum.Kaldi();
        var lines = File.ReadAllLines(Path.Combine(folder, "tokens.txt"));
        _tokens = new string[lines.Length];
        foreach (var l in lines) { var cut = l.LastIndexOf(' '); _tokens[int.Parse(l.AsSpan(cut + 1), CultureInfo.InvariantCulture)] = l[..cut]; }
        _blank = _haas ? _tokens.Length - 1 : 0;
        _patience = _haas ? 10 : 5;
        _context = _haas ? 1 : _decoder.InputMetadata["y"].Dimensions[1];
    }

    public List<Piece> Hear(ReadOnlySpan<float> audio)
    {
        var samples = audio.ToArray();
        if (!_haas)
        {
            // TinyASR writes less when somebody is quiet.
            var peak = Math.Max(1e-4f, TensorPrimitives.MaxMagnitude<float>(samples) is var m ? Math.Abs(m) : 0);
            TensorPrimitives.Multiply(samples, Math.Min(8, .3f / peak), samples);
        }
        var picture = _spectrum.Compute(samples, out var rows);
        if (_haas) picture = Turned(picture, rows, _spectrum.Bands);
        using var x = OrtValue.CreateTensorValueFromMemory(picture, _haas ? [1, _spectrum.Bands, rows] : [1, rows, _spectrum.Bands]);
        using var n = OrtValue.CreateTensorValueFromMemory(new long[] { rows }, [1]);
        using var encoded = _encoder.Run(_run, _haas ? ["audio_signal", "length"] : ["x", "x_lens"], [x, n], _haas ? ["outputs"] : ["encoder_out"]);
        var shape = encoded[0].GetTensorTypeAndShape().Shape;
        var (steps, width) = _haas ? ((int)shape[2], (int)shape[1]) : ((int)shape[1], (int)shape[2]);
        var all = encoded[0].GetTensorDataAsSpan<float>().ToArray();
        if (_haas) all = Turned(all, width, steps);
        return Search(all, steps, width, audio.Length / 16000f / Math.Max(1, steps));
    }

    static float[] Turned(float[] m, int rows, int columns)
    {
        var r = new float[m.Length];
        for (var i = 0; i < rows; i++) for (var j = 0; j < columns; j++) r[j * rows + i] = m[i * columns + j];
        return r;
    }

    List<Piece> Search(float[] encoded, int steps, int width, float seconds)
    {
        using var memory = new Memory(this);
        var frame = new float[width];
        using var vFrame = OrtValue.CreateTensorValueFromMemory(frame, _haas ? [1, width, 1] : [1, width]);
        var pieces = new List<Piece>();
        var bytes = new List<byte>();
        memory.Add(-1);
        for (int t = 0, still = 0; t < steps;)
        {
            encoded.AsSpan(t * width, width).CopyTo(frame);
            using var joined = _joiner.Run(_run, _haas ? ["encoder_outputs", "decoder_outputs"] : ["encoder_out", "decoder_out"], [vFrame, memory.Output], _haas ? ["outputs"] : ["logits"]);
            var scores = joined[0].GetTensorDataAsSpan<float>();
            var tokens = scores[..^Durations];
            var token = TensorPrimitives.IndexOfMax(tokens);
            // Together with every token the model says how far to move on.
            var move = token == _blank ? 1 + TensorPrimitives.IndexOfMax(scores[^(Durations - 1)..]) : TensorPrimitives.IndexOfMax(scores[^Durations..]);
            if (token != _blank)
            {
                var best = tokens[token];
                var sum = 0f;
                foreach (var s in tokens) sum += MathF.Exp(s - best);
                Write(pieces, bytes, _tokens[token], t * seconds, -MathF.Log(sum));
                memory.Add(token);
            }
            still = move == 0 ? still + 1 : 0;
            if (still == _patience) (move, still) = (1, 0);
            t += move;
        }
        return pieces;
    }

    /// <summary>Rare letters come as single bytes.</summary>
    static void Write(List<Piece> pieces, List<byte> bytes, string token, float at, float sure)
    {
        if (token.Length == 6 && token.StartsWith("<0x", StringComparison.Ordinal) && byte.TryParse(token.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            bytes.Add(b);
            var text = Encoding.UTF8.GetString([.. bytes]);
            if (text.Contains('\uFFFD') && bytes.Count < 4) return;
            token = text;
        }
        bytes.Clear();
        if (token is not ("<unk>" or "<sos/eos>")) pieces.Add(new(token, at, sure));
    }

    /// <summary>What was written so far, as the decoder sees it.</summary>
    sealed class Memory(TransducerModel m) : IDisposable
    {
        const int State = 20480;
        readonly List<int> _ids = [.. new int[m._context]];
        IDisposableReadOnlyCollection<OrtValue>? _last;
        OrtValue[]? _begin;

        public OrtValue Output => _last![0];

        public void Add(int token)
        {
            var before = _last;
            if (m._haas)
            {
                _begin ??= [OrtValue.CreateTensorValueFromMemory(new float[2 * State], [2, 1, State]), OrtValue.CreateTensorValueFromMemory(new float[2 * State], [2, 1, State])];
                using var id = OrtValue.CreateTensorValueFromMemory(new[] { token < 0 ? m._blank : token }, [1, 1]);
                using var one = OrtValue.CreateTensorValueFromMemory(new[] { 1 }, [1]);
                // 0 = word for word, 1 = tidied up
                using var mode = OrtValue.CreateTensorValueFromMemory(new[] { 0 }, [1]);
                _last = m._decoder.Run(m._run, ["targets", "target_length", "state0", "state1", "mode"], [id, one, before?[1] ?? _begin[0], before?[2] ?? _begin[1], mode], ["decoder_out", "next_state0", "next_state1"]);
            }
            else
            {
                if (token >= 0) _ids.Add(token);
                using var y = OrtValue.CreateTensorValueFromMemory(_ids[^m._context..].Select(i => (long)i).ToArray(), [1, m._context]);
                _last = m._decoder.Run(m._run, ["y"], [y], ["decoder_out"]);
            }
            before?.Dispose();
        }

        public void Dispose()
        {
            _last?.Dispose();
            foreach (var v in _begin ?? []) v.Dispose();
        }
    }

    public void Dispose()
    {
        _encoder.Dispose(); _decoder.Dispose(); _joiner.Dispose(); _run.Dispose();
    }
}
