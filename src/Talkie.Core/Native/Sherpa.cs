using System.Runtime.InteropServices;
using SherpaOnnx;

namespace Talkie.Native;

/// <summary>
/// The parts of sherpa-onnx that Talkie calls. Its own .NET classes leave out how sure the model is of each piece, which
/// is what tells languages apart here. File names travel as ANSI text, so they are given relative to the working folder.
/// </summary>
static unsafe class Sherpa
{
    const string Lib = "sherpa-onnx-c-api";

    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineResult { public byte* Text; public float* Timestamps; public int Count; public byte* Tokens; public byte** TokensArr; public byte* Json, Lang, Emotion, Event; public float* Durations, LogProbs; }

    [DllImport(Lib)] public static extern nint SherpaOnnxCreateOnlineRecognizer(ref OnlineRecognizerConfig config);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOnlineRecognizer(nint recognizer);
    [DllImport(Lib)] public static extern nint SherpaOnnxCreateOnlineStream(nint recognizer);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOnlineStream(nint stream);
    [DllImport(Lib)] public static extern void SherpaOnnxOnlineStreamAcceptWaveform(nint stream, int rate, float* samples, int count);
    [DllImport(Lib)] public static extern void SherpaOnnxOnlineStreamInputFinished(nint stream);
    [DllImport(Lib)] public static extern int SherpaOnnxIsOnlineStreamReady(nint recognizer, nint stream);
    [DllImport(Lib)] public static extern void SherpaOnnxDecodeOnlineStream(nint recognizer, nint stream);
    [DllImport(Lib)] public static extern byte* SherpaOnnxGetOnlineStreamResultAsJson(nint recognizer, nint stream);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOnlineStreamResultJson(byte* json);

    [DllImport(Lib)] public static extern nint SherpaOnnxCreateOfflineRecognizer(ref OfflineRecognizerConfig config);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOfflineRecognizer(nint recognizer);
    [DllImport(Lib)] public static extern nint SherpaOnnxCreateOfflineStream(nint recognizer);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOfflineStream(nint stream);
    [DllImport(Lib)] public static extern void SherpaOnnxAcceptWaveformOffline(nint stream, int rate, float* samples, int count);
    [DllImport(Lib)] public static extern void SherpaOnnxDecodeOfflineStream(nint recognizer, nint stream);
    [DllImport(Lib)] public static extern OfflineResult* SherpaOnnxGetOfflineStreamResult(nint stream);
    [DllImport(Lib)] public static extern void SherpaOnnxDestroyOfflineRecognizerResult(OfflineResult* result);
}
