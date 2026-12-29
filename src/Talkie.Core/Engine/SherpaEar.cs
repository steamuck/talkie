using System.Runtime.InteropServices;
using SherpaOnnx;
using static Talkie.Native.Sherpa;

namespace Talkie.Engine;

/// <summary>A recogniser that sherpa-onnx knows how to run.</summary>
sealed unsafe class SherpaEar : IEar
{
    nint _handle;

    /// <param name="folder">Relative to the working folder; see <see cref="Native.Sherpa"/>.</param>
    /// <param name="kind">nemo_transducer or transducer</param>
    public SherpaEar(string folder, string kind, int threads)
    {
        var c = new OfflineRecognizerConfig { DecodingMethod = "greedy_search" };
        c.ModelConfig.Transducer.Encoder = Part(folder, "encoder");
        c.ModelConfig.Transducer.Decoder = Part(folder, "decoder");
        c.ModelConfig.Transducer.Joiner = Part(folder, "joiner");
        c.ModelConfig.Tokens = $"{folder}/tokens.txt";
        c.ModelConfig.ModelType = kind;
        c.ModelConfig.NumThreads = threads;
        c.ModelConfig.Provider = "cpu";
        _handle = SherpaOnnxCreateOfflineRecognizer(ref c);
        if (_handle == 0) throw new EngineException(Trouble.ModelBroken, folder);
    }

    /// <summary>The small version of the file, where there are two.</summary>
    static string Part(string folder, string name) =>
        folder + "/" + (Directory.GetFiles(folder, name + "*.onnx").Select(Path.GetFileName).OrderBy(f => f!.Contains("int8") ? 0 : 1).FirstOrDefault() ?? throw new EngineException(Trouble.ModelBroken, folder));

    public List<Piece> Hear(ReadOnlySpan<float> audio)
    {
        var stream = SherpaOnnxCreateOfflineStream(_handle);
        try
        {
            fixed (float* p = audio) SherpaOnnxAcceptWaveformOffline(stream, 16000, p, audio.Length);
            SherpaOnnxDecodeOfflineStream(_handle, stream);
            var r = SherpaOnnxGetOfflineStreamResult(stream);
            var pieces = new List<Piece>(r->Count);
            for (var i = 0; i < r->Count; i++)
                pieces.Add(new(Marshal.PtrToStringUTF8((nint)r->TokensArr[i]) ?? "", r->Timestamps == null ? 0 : r->Timestamps[i], r->LogProbs == null ? 0 : r->LogProbs[i]));
            SherpaOnnxDestroyOfflineRecognizerResult(r);
            return pieces;
        }
        finally { SherpaOnnxDestroyOfflineStream(stream); }
    }

    public void Dispose()
    {
        if (_handle != 0) SherpaOnnxDestroyOfflineRecognizer(_handle);
        _handle = 0;
    }
}
