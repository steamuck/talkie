using System.Runtime.InteropServices;
using System.Text.Json;
using SherpaOnnx;
using static Talkie.Native.Sherpa;

namespace Talkie.Engine;

/// <summary>A small recogniser that knows nothing but Turkish and writes along while somebody speaks. Runs on one processor thread.</summary>
sealed unsafe class TurkishModel : IDisposable
{
    internal static readonly System.Globalization.CultureInfo Turkish = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
    nint _handle;

    /// <param name="folder">Relative to the working folder; see <see cref="Native.Sherpa"/>.</param>
    public TurkishModel(string folder)
    {
        var c = new OnlineRecognizerConfig { DecodingMethod = "modified_beam_search", MaxActivePaths = 4 };
        c.FeatConfig.SampleRate = 16000;
        c.FeatConfig.FeatureDim = 80;
        c.ModelConfig.Transducer.Encoder = $"{folder}/encoder.int8.onnx";
        c.ModelConfig.Transducer.Decoder = $"{folder}/decoder.int8.onnx";
        c.ModelConfig.Transducer.Joiner = $"{folder}/joiner.int8.onnx";
        c.ModelConfig.Tokens = $"{folder}/tokens.txt";
        c.ModelConfig.NumThreads = 1;
        c.ModelConfig.Provider = "cpu";
        _handle = SherpaOnnxCreateOnlineRecognizer(ref c);
        if (_handle == 0) throw new EngineException(Trouble.ModelBroken, folder);
    }

    public ISpeechStream Open() => new Stream(_handle);

    public void Dispose()
    {
        if (_handle != 0) SherpaOnnxDestroyOnlineRecognizer(_handle);
        _handle = 0;
    }

    sealed class Stream(nint model) : ISpeechStream
    {
        // Pushes out the words the model is still holding back.
        static readonly float[] Tail = new float[16000 * 4 / 10];
        // Without a moment of silence first, the model mistakes opening consonants.
        static readonly float[] Lead = new float[16000 * 3 / 10];
        nint _handle = SherpaOnnxCreateOnlineStream(model);
        bool _finished, _delivered, _begun;

        public void Push(ReadOnlySpan<float> samples)
        {
            if (!_begun) { _begun = true; Push(Lead); }
            fixed (float* p = samples) SherpaOnnxOnlineStreamAcceptWaveform(_handle, 16000, p, samples.Length);
        }

        public void Finish(bool silent = false)
        {
            if (_finished) return;
            _finished = true;
            Push(Tail);
            SherpaOnnxOnlineStreamInputFinished(_handle);
        }

        public AsrResult? Next()
        {
            var worked = false;
            while (SherpaOnnxIsOnlineStreamReady(model, _handle) != 0) { SherpaOnnxDecodeOnlineStream(model, _handle); worked = true; }
            if (_delivered || !worked && !_finished) return null;
            _delivered = _finished;
            var json = SherpaOnnxGetOnlineStreamResultAsJson(model, _handle);
            try
            {
                using var d = JsonDocument.Parse(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(json).ToArray());
                var text = d.RootElement.GetProperty("text").GetString()!.Trim();
                // The model likes to split the greeting that opens half of all calls.
                if (text.StartsWith("Al o ", StringComparison.OrdinalIgnoreCase)) text = text[..2] + text[3..];
                if (text.Length > 0 && char.IsLower(text[0])) text = char.ToUpper(text[0], Turkish) + text[1..];
                float sum = 0;
                var n = 0;
                foreach (var p in d.RootElement.GetProperty("ys_probs").EnumerateArray()) { sum += p.GetSingle(); n++; }
                var times = new List<(int, int)>();
                var at = 0;
                foreach (var (token, time) in d.RootElement.GetProperty("tokens").EnumerateArray().Zip(d.RootElement.GetProperty("timestamps").EnumerateArray()))
                {
                    times.Add((Math.Min(at, text.Length), Math.Max(0, (int)(time.GetSingle() * 16000) - Lead.Length)));
                    at += token.GetString()!.Length - (at == 0 ? 1 : 0);
                }
                return new(text, _finished, "tr", _finished ? text.Length : Settled(text), n < 2 ? LiveEar.Nothing : sum / n, times);
            }
            finally { SherpaOnnxDestroyOnlineStreamResultJson(json); }
        }

        /// <summary>The search keeps a few readings open, but they only differ in the newest words.</summary>
        static int Settled(string text)
        {
            var end = text.Length;
            for (var i = 0; i < 3 && end > 0; i++) end = text.LastIndexOf(' ', end - 1);
            return Math.Max(0, end);
        }

        public void Dispose()
        {
            if (_handle != 0) SherpaOnnxDestroyOnlineStream(_handle);
            _handle = 0;
        }
    }
}
