using System.Globalization;
using System.Numerics.Tensors;
using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>
/// Hears a finished Turkish sentence a second time with another model (balbal-v2-manas by Eray Yapağcı). The two make
/// different mistakes: wherever their words differ, the sound decides which of them was said.
/// </summary>
sealed class TurkishCheck : IDisposable
{
    const int Tokens = 2049, Blank = 2048, Choices = 6;
    /// <summary>The words of the first listener stay unless the others fit the sound clearly better.</summary>
    internal double Trust = 14;

    readonly InferenceSession _model;
    readonly RunOptions _run = new();
    readonly string[] _pieces;
    readonly Dictionary<string, (int Id, float Score)> _ids = new(StringComparer.Ordinal);
    readonly int _longest;

    /// <param name="library">The operators of this model that ONNX Runtime lacks; see tools/balbal_ops.</param>
    public TurkishCheck(string folder, string library, int threads)
    {
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        o.RegisterCustomOpLibrary(library);
        _model = new(Path.Combine(folder, "model.onnx"), o);
        var lines = File.ReadAllLines(Path.Combine(folder, "tokenizer.vocab"));
        _pieces = new string[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var tab = lines[i].LastIndexOf('\t');
            _pieces[i] = lines[i][..tab];
            _ids.TryAdd(_pieces[i], (i, float.Parse(lines[i].AsSpan(tab + 1), CultureInfo.InvariantCulture)));
            if (!Byte(_pieces[i], out _)) _longest = Math.Max(_longest, _pieces[i].Length);
        }
    }

    /// <summary>How likely every piece is at every moment, as logarithms.</summary>
    public float[] Listen(ReadOnlySpan<float> audio, out int frames)
    {
        var samples = audio.ToArray();
        var peak = 1e-4f;
        foreach (var x in samples) peak = Math.Max(peak, Math.Abs(x));
        TensorPrimitives.Multiply(samples, Math.Min(8, .3f / peak), samples);
        using var input = OrtValue.CreateTensorValueFromMemory(samples, [1, samples.Length]);
        using var output = _model.Run(_run, ["audio"], [input], ["log_probs"]);
        var chances = output[0].GetTensorDataAsSpan<float>().ToArray();
        frames = chances.Length / Tokens;
        return chances;
    }

    /// <summary>What this model alone writes.</summary>
    internal string Write(float[] chances, int frames)
    {
        var bytes = new List<byte>();
        for (int t = 0, last = Blank; t < frames; t++)
        {
            var token = TensorPrimitives.IndexOfMax(chances.AsSpan(t * Tokens, Tokens));
            if (token != last && token != Blank && token < _pieces.Length)
                if (Byte(_pieces[token], out var b)) bytes.Add(b); else bytes.AddRange(Encoding.UTF8.GetBytes(_pieces[token].Replace('▁', ' ')));
            last = token;
        }
        return Encoding.UTF8.GetString([.. bytes]).Replace("<unk>", "").Trim();
    }

    static bool Byte(string piece, out byte value)
    {
        value = 0;
        return piece.Length == 6 && piece.StartsWith("<0x", StringComparison.Ordinal) && byte.TryParse(piece.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The better text for a recording that the first listener wrote down as <paramref name="first"/>.</summary>
    public string Join(string first, float[] chances, int frames)
    {
        var second = Write(chances, frames);
        string[] a = Words.Split(first), b = Words.Split(second);
        if (a.Length == 0 || b.Length == 0) return first;
        var parts = Words.Compare(a, b, TurkishModel.Turkish);
        var open = parts.Select((p, i) => (p, i)).Where(x => !x.p.Same).Select(x => x.i).Take(Choices).ToArray();
        if (open.Length == 0) return first;
        chances = [.. chances];
        TensorPrimitives.Exp(chances, chances);
        var (best, text) = (double.NegativeInfinity, first);
        for (var choice = 0; choice < 1 << open.Length; choice++)
        {
            var words = new List<string>();
            for (var i = 0; i < parts.Count; i++)
                words.AddRange(Array.IndexOf(open, i) is var k and >= 0 && (choice >> k & 1) == 1 ? b[parts[i].B0..parts[i].B1] : a[parts[i].A0..parts[i].A1]);
            var candidate = string.Join(' ', words);
            var score = Fit(chances, frames, Encode(candidate)) + Trust * (open.Length - System.Numerics.BitOperations.PopCount((uint)choice));
            if (score > best) (best, text) = (score, candidate);
        }
        return text.Length > 0 && char.IsLower(text[0]) ? char.ToUpper(text[0], TurkishModel.Turkish) + text[1..] : text;
    }

    /// <summary>Cuts a text into the pieces of this model so that their total score is highest.</summary>
    internal int[] Encode(string text)
    {
        var s = "▁" + text.Replace(' ', '▁');
        var (score, from) = (new float[s.Length + 1], new int[s.Length + 1]);
        Array.Fill(score, float.NegativeInfinity);
        score[0] = 0;
        var look = _ids.GetAlternateLookup<ReadOnlySpan<char>>();
        for (var i = 0; i < s.Length; i++)
        {
            if (float.IsNegativeInfinity(score[i])) continue;
            for (var n = 1; n <= _longest && i + n <= s.Length; n++)
            {
                var value = look.TryGetValue(s.AsSpan(i, n), out var p) ? p.Score : n == 1 ? -30f : float.NegativeInfinity;
                if (score[i] + value > score[i + n]) (score[i + n], from[i + n]) = (score[i] + value, i);
            }
        }
        var ids = new List<int>();
        for (var i = s.Length; i > 0; i = from[i])
        {
            if (look.TryGetValue(s.AsSpan(from[i], i - from[i]), out var p)) { ids.Add(p.Id); continue; }
            foreach (var b in Encoding.UTF8.GetBytes(s[from[i]..i]).Reverse()) ids.Add(_ids[$"<0x{b:X2}>"].Id);
        }
        ids.Reverse();
        return [.. ids];
    }

    /// <summary>Logarithm of the probability that the recording says exactly this.</summary>
    static double Fit(float[] chances, int frames, int[] ids)
    {
        if (ids.Length == 0 || frames == 0) return double.NegativeInfinity;
        var states = ids.Length * 2 + 1;
        var now = new double[states + 2];
        var next = new double[states + 2];
        // Two empty states in front spare all checks at the beginning.
        (now[2], now[3]) = (chances[Blank], chances[ids[0]]);
        var total = 0.0;
        for (var t = 1; t < frames; t++)
        {
            var row = chances.AsSpan(t * Tokens, Tokens);
            double blank = row[Blank], sum = 0;
            for (var s = 0; s < states; s += 2)
            {
                sum += next[s + 2] = (now[s + 2] + now[s + 1]) * blank;
                if (s + 1 == states) break;
                var token = ids[s / 2];
                sum += next[s + 3] = (now[s + 3] + now[s + 2] + (s > 0 && ids[s / 2 - 1] != token ? now[s + 1] : 0)) * row[token];
            }
            if (sum <= 0) return double.NegativeInfinity;
            total += Math.Log(sum);
            for (var s = 2; s < next.Length; s++) next[s] /= sum;
            (now, next) = (next, now);
        }
        return total + Math.Log(now[^1] + now[^2]);
    }

    public void Dispose()
    {
        _model.Dispose();
        _run.Dispose();
    }
}
