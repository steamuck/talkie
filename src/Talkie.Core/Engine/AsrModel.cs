using System.Runtime.InteropServices;
using Talkie.Native;

namespace Talkie.Engine;

/// <summary>Knows forty languages, none of them as well as the special models know theirs. Streams share its weights; each stream must be driven by one thread.</summary>
public sealed unsafe class AsrModel : IDisposable
{
    nint _handle;

    /// <param name="gpu">GPU index, or -1 for CPU.</param>
    /// <param name="rightContext">Look-ahead in 80 ms frames: 1 = 160 ms, 3 = 320 ms, 6 = 560 ms chunks.</param>
    public AsrModel(string path, int gpu, int rightContext)
    {
        ChunkSamples = (rightContext + 1) * 1280;
        fixed (byte* p = NemoAsr.Utf8(path))
        {
            var backend = new NemoAsr.BackendConfig { Size = (nuint)sizeof(NemoAsr.BackendConfig), Gpu = gpu };
            var model = new NemoAsr.ModelConfig { Size = (nuint)sizeof(NemoAsr.ModelConfig), Path = p };
            var streaming = new NemoAsr.StreamingConfig { Size = (nuint)sizeof(NemoAsr.StreamingConfig), ChunkSize = .16f, CtcLeft = 1.92f, CtcRight = 1.92f, RnntRightContext = rightContext };
            var cfg = new NemoAsr.RecognizerConfig { Size = (nuint)sizeof(NemoAsr.RecognizerConfig), Backend = &backend, Model = &model, Streaming = &streaming };
            if (NemoAsr.nemo_speech_asr_create(&cfg, out _handle) != 0)
                throw new InvalidOperationException("Konuşma modeli yüklenemedi: " + NemoAsr.LastError());
        }
    }

    public int ChunkSamples { get; }

    public AsrStream Open(string language, IReadOnlyList<string>? boost = null, float boostWeight = 2.5f)
    {
        var options = NemoAsr.nemo_speech_asr_recognition_options_default();
        options.InterimResults = 1;
        options.AutomaticPunctuation = 1;
        var pins = new List<GCHandle>();
        try
        {
            byte* Pin(string s) { var h = GCHandle.Alloc(NemoAsr.Utf8(s), GCHandleType.Pinned); pins.Add(h); return (byte*)h.AddrOfPinnedObject(); }
            options.LanguageCode = Pin(language);
            var n = boost?.Count ?? 0;
            var phrases = stackalloc byte*[Math.Max(1, Math.Min(n, 256))];
            var context = new NemoAsr.SpeechContext { Size = (nuint)sizeof(NemoAsr.SpeechContext), Phrases = phrases, Boost = boostWeight };
            if (n > 0)
            {
                n = Math.Min(n, 256);
                for (var i = 0; i < n; i++) phrases[i] = Pin(boost![i]);
                context.PhraseCount = (nuint)n;
                options.SpeechContexts = &context;
                options.SpeechContextCount = 1;
            }
            if (NemoAsr.nemo_speech_asr_streaming_recognize(_handle, &options, out var stream) != 0)
                throw new InvalidOperationException("Ses akışı açılamadı: " + NemoAsr.LastError());
            return new AsrStream(stream);
        }
        finally { foreach (var h in pins) h.Free(); }
    }

    public void Dispose()
    {
        if (_handle != 0) NemoAsr.nemo_speech_asr_destroy(_handle);
        _handle = 0;
    }
}

public sealed unsafe class AsrStream(nint handle) : ISpeechStream
{
    nint _handle = handle;

    public void Push(ReadOnlySpan<float> samples)
    {
        fixed (float* p = samples)
            if (NemoAsr.nemo_speech_asr_stream_push_f32(_handle, p, (nuint)samples.Length, 16000) != 0)
                throw new InvalidOperationException(NemoAsr.LastError());
    }

    public void Finish(bool silent = false)
    {
        if (NemoAsr.nemo_speech_asr_stream_finish(_handle) != 0) throw new InvalidOperationException(NemoAsr.LastError());
    }

    /// <summary>Decodes whatever is buffered and returns the newest hypothesis, or null when more audio is needed.</summary>
    public AsrResult? Next()
    {
        if (NemoAsr.nemo_speech_asr_stream_next(_handle, out var result) != 0) throw new InvalidOperationException(NemoAsr.LastError());
        if (result == 0) return null;
        try
        {
            var text = NemoAsr.nemo_speech_asr_result_alternative_count(result) == 0 ? "" : Marshal.PtrToStringUTF8((nint)NemoAsr.nemo_speech_asr_result_transcript(result, 0)) ?? "";
            var language = NemoAsr.nemo_speech_asr_result_language_count(result, 0) == 0 ? null : Marshal.PtrToStringUTF8((nint)NemoAsr.nemo_speech_asr_result_language_code(result, 0, 0));
            text = Clean(text);
            return new AsrResult(text, NemoAsr.nemo_speech_asr_result_is_final(result), language, text.Length);
        }
        finally { NemoAsr.nemo_speech_asr_result_destroy(result); }
    }

    /// <summary>Drops the marker for unknown letters and the runs of blanks that the wrong language prompt leaves behind.</summary>
    static string Clean(string text)
    {
        if (!text.Contains("<unk>") && !text.Contains("  ")) return text;
        text = text.Replace("<unk>", "");
        while (text.Contains("  ")) text = text.Replace("  ", " ");
        return text;
    }

    public void Dispose()
    {
        if (_handle != 0) NemoAsr.nemo_speech_asr_stream_close(_handle);
        _handle = 0;
    }
}
