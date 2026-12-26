using System.Diagnostics;
using System.Runtime.InteropServices;
using SherpaOnnx;
using static Talkie.Native.Sherpa;

namespace Talkie.Engine;

/// <summary>
/// A strong recogniser for Russian and English that only takes whole recordings. It is so fast that it can hear a growing
/// sentence again and again, which gives live text of the quality of a finished transcript.
/// </summary>
sealed unsafe class PairModel : IDisposable
{
    internal readonly record struct Piece(string Text, float At, float LogProb);

    nint _handle;
    readonly int _listeners;
    int _open;

    /// <param name="folder">Relative to the working folder; see <see cref="Native.Sherpa"/>.</param>
    /// <param name="listeners">How many sentences may be heard at the same time.</param>
    public PairModel(string folder, int threads, int listeners)
    {
        _listeners = listeners;
        var c = new OfflineRecognizerConfig { DecodingMethod = "greedy_search" };
        c.ModelConfig.Transducer.Encoder = $"{folder}/encoder.int8.onnx";
        c.ModelConfig.Transducer.Decoder = $"{folder}/decoder.onnx";
        c.ModelConfig.Transducer.Joiner = $"{folder}/joiner.onnx";
        c.ModelConfig.Tokens = $"{folder}/tokens.txt";
        c.ModelConfig.ModelType = "nemo_transducer";
        c.ModelConfig.NumThreads = threads;
        c.ModelConfig.Provider = "cpu";
        _handle = SherpaOnnxCreateOfflineRecognizer(ref c);
        if (_handle == 0) throw new InvalidOperationException("Rusça ve İngilizce konuşma modeli yüklenemedi.");
    }

    public ISpeechStream Open()
    {
        Interlocked.Increment(ref _open);
        return new Stream(this);
    }

    /// <summary>Unfinished sentences are heard again after a rest that grows with the work: a full call cannot overload the machine.</summary>
    long Rest(long took) => took * 3 / 2 * Math.Max(1, (Volatile.Read(ref _open) + _listeners - 1) / _listeners);

    internal List<Piece> Hear(ReadOnlySpan<float> audio)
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

    /// <summary>Number of leading pieces that can be put aside: whole sentences, or in endless speech everything before the longest breath.</summary>
    internal static int Cut(List<Piece> pieces, float length)
    {
        var words = 0;
        var best = 0;
        for (var i = 1; i < pieces.Count; i++)
        {
            var starts = pieces[i].Text.StartsWith('▁') || pieces[i].Text.StartsWith(' ');
            if (starts) words++;
            if (starts && words >= 3 && pieces[i - 1].Text.TrimEnd() is [.., '.' or '?' or '!'] && length - pieces[i].At > 1.2f && pieces[i].At > 1.5f) best = i;
        }
        if (best > 0 || length < 14) return best;
        var gap = 0f;
        for (var i = 1; i < pieces.Count; i++)
            if (pieces[i].At > length * .4f && pieces[i].At < length * .8f && (pieces[i].Text.StartsWith('▁') || pieces[i].Text.StartsWith(' ')) && pieces[i].At - pieces[i - 1].At > gap) (gap, best) = (pieces[i].At - pieces[i - 1].At, i);
        return best;
    }

    sealed class Stream(PairModel model) : ISpeechStream
    {
        const int Rate = 16000, First = Rate * 9 / 10, Step = Rate * 32 / 100, Shortest = Rate / 4;
        readonly List<float> _audio = [];
        string _done = "";
        float _doneSum;
        int _doneCount, _heard;
        bool _finished, _delivered, _paused, _known, _disposed;
        long _nextGlance;
        string? _language;
        List<Piece> _pieces = [];

        public void Push(ReadOnlySpan<float> samples) => _audio.AddRange(samples);
        public void Pause() => _paused = true;
        public void Finish(bool silent = false) => (_finished, _known) = (true, silent && !_paused && _heard > 0);

        public AsrResult? Next()
        {
            if (_delivered) return null;
            var fresh = _audio.Count - _heard;
            if (_finished) _delivered = true;
            else if (_paused) { if (fresh == 0) return null; }
            else if (_audio.Count < First || fresh < Math.Max(Step, _audio.Count / 8) || Stopwatch.GetTimestamp() < _nextGlance) return null;
            if (!_known && fresh > 0 && _audio.Count >= Shortest)
            {
                var t0 = Stopwatch.GetTimestamp();
                _pieces = model.Hear(CollectionsMarshal.AsSpan(_audio));
                _heard = _audio.Count;
                var now = Stopwatch.GetTimestamp();
                if (!_finished && !_paused) _nextGlance = now + model.Rest(now - t0);
            }
            var over = _finished || _paused;
            _paused = false;
            if (!_finished) Settle();
            return Result(over);
        }

        /// <summary>Long speech: what was clearly finished a while ago is not listened to again.</summary>
        void Settle()
        {
            var length = _audio.Count / (float)Rate;
            var cut = Cut(_pieces, length);
            if (cut == 0) return;
            var at = Math.Max(_pieces[cut].At - .12f, (_pieces[cut].At + LastWord(_pieces, cut).At) / 2);
            _done += Join(_pieces.Take(cut)) + " ";
            foreach (var p in _pieces.Take(cut)) { _doneSum += p.LogProb; _doneCount++; }
            _audio.RemoveRange(0, Math.Clamp((int)(at * Rate), 0, _audio.Count));
            _heard = _audio.Count;
            _pieces = [.. _pieces.Skip(cut).Select(p => p with { At = Math.Max(0, p.At - at) })];
        }

        static Piece LastWord(List<Piece> pieces, int before)
        {
            for (var i = before - 1; i > 0; i--) if (pieces[i].Text.Any(char.IsLetterOrDigit)) return pieces[i];
            return pieces[0];
        }

        static string Join(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(p => p.Text)).Replace('▁', ' ').Replace("<unk>", "").Trim();

        /// <param name="over">The sentence seems complete.</param>
        AsrResult Result(bool over)
        {
            var text = Join(_pieces);
            // Every hearing ends with a full stop, whether the speaker is done or not.
            if (!over) text = text.TrimEnd('.', ',', '!', '?', '…', '-', ' ');
            text = (_done + text).Trim();
            var count = _doneCount + _pieces.Count;
            _language = LanguageGuess.Script(text, _language);
            return new(text, _finished, _language, _finished ? text.Length : Math.Min(_done.TrimEnd().Length, text.Length), count == 0 ? -3 : (_doneSum + _pieces.Sum(p => p.LogProb)) / count);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref model._open);
        }
    }
}
