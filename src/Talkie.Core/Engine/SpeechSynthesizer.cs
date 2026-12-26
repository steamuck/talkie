using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>Supertonic 3 on the CPU: 44.1 kHz speech in 31 languages from one small model. Used by one thread.</summary>
public sealed partial class SpeechSynthesizer : IDisposable
{
    const int LatentDim = 144, SamplesPerLatent = 512 * 6, Steps = 6;
    static readonly HashSet<string> Supported = [.. "en ko ja ar bg cs da de el es et fi fr hi hr hu id it lt lv nl pl pt ro ru sk sl sv tr uk vi".Split(' ')];

    readonly InferenceSession _duration, _encoder, _estimator, _vocoder;
    readonly RunOptions _run = new();
    readonly int[] _index;
    readonly float[] _styles;
    readonly int _ttl, _dp;
    readonly Random _random = new();

    public int SampleRate => 44100;
    public int Voices { get; }
    public static bool Supports(string language) => Supported.Contains(language);

    public SpeechSynthesizer(string directory, int threads)
    {
        using var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        InferenceSession Load(string name) => new(Path.Combine(directory, name + ".int8.onnx"), o);
        _duration = Load("duration_predictor");
        _encoder = Load("text_encoder");
        _estimator = Load("vector_estimator");
        _vocoder = Load("vocoder");
        _index = MemoryMarshal.Cast<byte, int>(File.ReadAllBytes(Path.Combine(directory, "unicode_indexer.bin"))).ToArray();
        // voice.bin: six int64 dimensions, then all text styles, then all duration styles.
        var voice = File.ReadAllBytes(Path.Combine(directory, "voice.bin"));
        var dims = MemoryMarshal.Cast<byte, long>(voice.AsSpan(0, 48));
        Voices = (int)dims[0];
        _ttl = (int)(dims[1] * dims[2]);
        _dp = (int)(dims[4] * dims[5]);
        if (dims[1] != 50 || dims[2] != 256 || dims[4] != 8 || dims[5] != 16) throw new InvalidDataException("voice.bin");
        _styles = MemoryMarshal.Cast<byte, float>(voice.AsSpan(48)).ToArray();
    }

    /// <summary>Yields audio piece by piece so playback can start before a long text is finished.</summary>
    public IEnumerable<float[]> Speak(string text, string language, int voice, float speed = 1.12f)
    {
        if (!Supported.Contains(language)) yield break;
        voice = Math.Clamp(voice, 0, Voices - 1);
        foreach (var part in Split(text, 180))
            if (Synthesize(part, language, voice, speed) is { Length: > 0 } pcm) yield return pcm;
    }

    static IEnumerable<string> Split(string text, int max)
    {
        text = text.Trim();
        while (text.Length > max)
        {
            var cut = text.LastIndexOfAny(['.', '!', '?', ';', ','], max - 1);
            if (cut < max / 3) cut = text.LastIndexOf(' ', max - 1);
            if (cut <= 0) cut = max - 1;
            yield return text[..(cut + 1)];
            text = text[(cut + 1)..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    [GeneratedRegex(@"[_\[\]|/#→←]")] private static partial Regex ToSpace();
    [GeneratedRegex(@"[\u2600-\u27BF\uD800-\uDFFF©\\*]")] private static partial Regex ToNothing();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@" (?=[,.!?;:'])")] private static partial Regex BeforePunctuation();

    internal static string Prepare(string text, string language)
    {
        var s = text.Replace('´', '\'').Replace('‑', '-').Normalize(NormalizationForm.FormKD);
        s = s.Replace('–', '-').Replace('—', '-').Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\'').Replace('`', '\'').Replace("@", " at ");
        s = ToNothing().Replace(ToSpace().Replace(s, " "), "");
        s = BeforePunctuation().Replace(Spaces().Replace(s, " "), "").Trim();
        if (s.Length == 0) return "";
        if (!".!?;:,'\")}>…。」』】〉》›»".Contains(s[^1])) s += ".";
        return $"<{language}>{s}</{language}>";
    }

    float[] Synthesize(string text, string language, int voice, float speed)
    {
        var prepared = Prepare(text, language);
        if (prepared.Length == 0) return [];
        var ids = prepared.Select(c => c < _index.Length ? (long)_index[c] : 0L).ToArray();
        var mask = new float[ids.Length];
        Array.Fill(mask, 1f);
        long n = ids.Length;

        using var vIds = OrtValue.CreateTensorValueFromMemory(ids, [1, n]);
        using var vMask = OrtValue.CreateTensorValueFromMemory(mask, [1, 1, n]);
        using var vTtl = OrtValue.CreateTensorValueFromMemory(_styles.AsSpan(voice * _ttl, _ttl).ToArray(), [1, 50, 256]);
        using var vDp = OrtValue.CreateTensorValueFromMemory(_styles.AsSpan(Voices * _ttl + voice * _dp, _dp).ToArray(), [1, 8, 16]);

        float seconds;
        using (var d = _duration.Run(_run, ["text_ids", "style_dp", "text_mask"], [vIds, vDp, vMask], ["duration"])) seconds = d[0].GetTensorDataAsSpan<float>()[0] / speed;
        if (!float.IsFinite(seconds) || seconds <= 0 || seconds > 60) return [];
        var samples = (int)(Math.Max(.1f, seconds) * SampleRate);
        var length = (samples + SamplesPerLatent - 1) / SamplesPerLatent;

        using var embedding = _encoder.Run(_run, ["text_ids", "style_ttl", "text_mask"], [vIds, vTtl, vMask], ["text_emb"]);
        var latent = new float[LatentDim * length];
        for (var i = 0; i < latent.Length; i += 2)
        {
            var r = MathF.Sqrt(-2 * MathF.Log(1 - _random.NextSingle()));
            var (sin, cos) = MathF.SinCos(MathF.Tau * _random.NextSingle());
            latent[i] = r * cos;
            if (i + 1 < latent.Length) latent[i + 1] = r * sin;
        }
        var latentMask = new float[length];
        Array.Fill(latentMask, 1f);
        float[] step = [0], total = [Steps];
        using var vLatent = OrtValue.CreateTensorValueFromMemory(latent, [1, LatentDim, length]);
        using var vLatentMask = OrtValue.CreateTensorValueFromMemory(latentMask, [1, 1, length]);
        using var vStep = OrtValue.CreateTensorValueFromMemory(step, [1]);
        using var vTotal = OrtValue.CreateTensorValueFromMemory(total, [1]);
        for (var i = 0; i < Steps; i++)
        {
            step[0] = i;
            using var next = _estimator.Run(_run, ["noisy_latent", "text_emb", "style_ttl", "latent_mask", "text_mask", "current_step", "total_step"],
                [vLatent, embedding[0], vTtl, vLatentMask, vMask, vStep, vTotal], ["denoised_latent"]);
            next[0].GetTensorDataAsSpan<float>().CopyTo(latent);
        }
        using var wave = _vocoder.Run(_run, ["latent"], [vLatent], ["wav_tts"]);
        var pcm = wave[0].GetTensorDataAsSpan<float>();
        return pcm[..Math.Min(samples, pcm.Length)].ToArray();
    }

    public void Dispose()
    {
        _duration.Dispose(); _encoder.Dispose(); _estimator.Dispose(); _vocoder.Dispose(); _run.Dispose();
    }
}
