using System.Runtime.InteropServices;
using System.Text;

namespace Talkie.Native;

/// <summary>Bindings for the stable C ABI of NeMo-Speech.cpp 0.4 (include/nemo_speech/asr.h).</summary>
static unsafe partial class NemoAsr
{
    const string Lib = "nemo_speech_asr_c-3";

    [StructLayout(LayoutKind.Sequential)] public struct BackendConfig { public nuint Size; public int Gpu; }
    [StructLayout(LayoutKind.Sequential)] public struct ModelConfig { public nuint Size; public byte* Path; public byte* Name; }
    [StructLayout(LayoutKind.Sequential)]
    public struct StreamingConfig { public nuint Size; public float ChunkSize, CtcLeft, CtcRight; public int RnntRightContext; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RecognizerConfig
    {
        public nuint Size;
        public BackendConfig* Backend; public ModelConfig* Model; public StreamingConfig* Streaming;
        public void* Decoder, Vad, Endpointing, Postproc, Diar, Batching, Salm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SpeechContext { public nuint Size; public byte** Phrases; public nuint PhraseCount; public float Boost; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RecognitionOptions
    {
        public nuint Size;
        public byte* RequestId, LanguageCode;
        public byte InterimResults, WordTimeOffsets, AutomaticPunctuation, Verbatim, ProfanityFilter;
        public int StopHistoryEouMs;
        public SpeechContext* SpeechContexts; public nuint SpeechContextCount;
        public int MaxAlternatives;
        public byte EnableDiarization; public int MaxSpeakerCount;
        public byte* TargetLanguage;
    }

    [LibraryImport(Lib)] public static partial RecognitionOptions nemo_speech_asr_recognition_options_default();
    [LibraryImport(Lib)] public static partial int nemo_speech_asr_create(RecognizerConfig* cfg, out nint recognizer);
    [LibraryImport(Lib)] public static partial void nemo_speech_asr_destroy(nint recognizer);
    [LibraryImport(Lib)] public static partial int nemo_speech_asr_streaming_recognize(nint recognizer, RecognitionOptions* options, out nint stream);
    [LibraryImport(Lib)] public static partial int nemo_speech_asr_stream_push_f32(nint stream, float* samples, nuint count, int sampleRate);
    [LibraryImport(Lib)] public static partial int nemo_speech_asr_stream_finish(nint stream);
    [LibraryImport(Lib)] public static partial int nemo_speech_asr_stream_next(nint stream, out nint result);
    [LibraryImport(Lib)] public static partial void nemo_speech_asr_stream_close(nint stream);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool nemo_speech_asr_result_is_final(nint result);
    [LibraryImport(Lib)] public static partial nuint nemo_speech_asr_result_alternative_count(nint result);
    [LibraryImport(Lib)] public static partial byte* nemo_speech_asr_result_transcript(nint result, nuint alt);
    [LibraryImport(Lib)] public static partial nuint nemo_speech_asr_result_language_count(nint result, nuint alt);
    [LibraryImport(Lib)] public static partial byte* nemo_speech_asr_result_language_code(nint result, nuint alt, nuint i);
    [LibraryImport(Lib)] public static partial void nemo_speech_asr_result_destroy(nint result);
    [LibraryImport(Lib)] public static partial byte* nemo_speech_asr_last_error();

    public static string LastError() => Marshal.PtrToStringUTF8((nint)nemo_speech_asr_last_error()) ?? "";
    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + '\0');
}
