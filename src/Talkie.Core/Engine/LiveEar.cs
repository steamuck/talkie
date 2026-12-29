using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Talkie.Engine;

/// <param name="First">Seconds of sound before a sentence is heard for the first time.</param>
/// <param name="Step">Seconds of new sound before it is heard again.</param>
/// <param name="Rest">Rest after each hearing, as a multiple of the time it took.</param>
/// <param name="Listeners">How many sentences may be heard at the same time.</param>
public readonly record struct Pace(float First, float Step, float Rest, int Listeners);

/// <summary>
/// Makes a model that only takes whole recordings write along. It is so fast that it can hear a growing sentence again and
/// again, which gives live text of the quality of a finished transcript.
/// </summary>
sealed class LiveEar(IEar ear, Pace pace) : IDisposable
{
    /// <summary>How sure a model is that hears no words at all.</summary>
    public const float Nothing = -9;
    int _open;

    public ISpeechStream Open()
    {
        Interlocked.Increment(ref _open);
        return new Stream(this);
    }

    public List<Piece> Hear(ReadOnlySpan<float> audio) => ear.Hear(audio);

    /// <summary>Unfinished sentences are heard again after a rest that grows with the work: a full call cannot overload the machine.</summary>
    long Rest(long took) => (long)(took * pace.Rest * Math.Max(1, (Volatile.Read(ref _open) + pace.Listeners - 1) / pace.Listeners));

    public void Dispose() => ear.Dispose();

    static bool Ends(string piece) => piece.TrimEnd() is [.., '.' or '?' or '!' or '…' or '。' or '？' or '！'];
    static bool Starts(string piece) => piece.Length > 0 && (piece[0] is '▁' or ' ' || Segmenter.Dense(piece[0]));

    /// <summary>Number of leading pieces that can be put aside: whole sentences, or in endless speech everything before the longest breath.</summary>
    internal static int Cut(List<Piece> pieces, float length)
    {
        float words = 0;
        var best = 0;
        for (var i = 1; i < pieces.Count; i++)
        {
            if (!Starts(pieces[i].Text)) continue;
            words += Segmenter.Dense(pieces[i].Text[0]) ? .5f : 1;
            if (words >= 3 && Ends(pieces[i - 1].Text) && length - pieces[i].At > 1.2f && pieces[i].At > 1.5f) best = i;
        }
        if (best > 0 || length < 14) return best;
        var gap = 0f;
        for (var i = 1; i < pieces.Count; i++)
            if (pieces[i].At > length * .4f && pieces[i].At < length * .8f && Starts(pieces[i].Text) && pieces[i].At - pieces[i - 1].At > gap) (gap, best) = (pieces[i].At - pieces[i - 1].At, i);
        return best;
    }

    /// <summary>Puts the pieces together. Some models set spaces between Chinese signs or in front of punctuation.</summary>
    /// <param name="starts">Receives where every piece begins.</param>
    internal static string Join(IEnumerable<Piece> pieces, List<int>? starts = null)
    {
        var result = new System.Text.StringBuilder();
        var space = false;
        foreach (var p in pieces)
        {
            var first = true;
            if (p.Text != "<unk>")
                foreach (var c in p.Text)
                {
                    if (c is '▁' or ' ') { space = true; continue; }
                    if (space && result.Length > 0 && !(c is ',' or '.' or '?' or '!' or '，' or '。' or '？' or '！' or '、') && !(Dense(c) && Dense(result[^1]))) result.Append(' ');
                    space = false;
                    if (first) starts?.Add(result.Length);
                    first = false;
                    result.Append(c);
                }
            if (first) starts?.Add(result.Length);
        }
        return result.ToString();

        static bool Dense(char c) => Segmenter.Dense(c) || c is '，' or '。' or '？' or '！' or '、';
    }

    sealed class Stream(LiveEar model) : ISpeechStream
    {
        const int Rate = 16000, Shortest = Rate / 4;
        readonly List<float> _audio = [];
        readonly List<(int Char, int Sample)> _doneTimes = [];
        string _done = "";
        float _doneSum;
        int _doneCount, _heard, _dropped;
        bool _finished, _delivered, _paused, _known, _disposed;
        long _nextGlance;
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
            else if (_audio.Count < model.First || fresh < Math.Max(model.Step, _audio.Count / 8) || Stopwatch.GetTimestamp() < _nextGlance) return null;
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
            var starts = new List<int>();
            var done = Join(_pieces.Take(cut), starts);
            for (var i = 0; i < cut; i++) _doneTimes.Add((_done.Length + starts[i], _dropped + (int)(_pieces[i].At * Rate)));
            _done += Segmenter.Dense(_pieces[cut].Text[0]) ? done : done + " ";
            foreach (var p in _pieces.Take(cut)) { _doneSum += p.LogProb; _doneCount++; }
            var drop = Math.Clamp((int)(at * Rate), 0, _audio.Count);
            _audio.RemoveRange(0, drop);
            _dropped += drop;
            _heard = _audio.Count;
            _pieces = [.. _pieces.Skip(cut).Select(p => p with { At = Math.Max(0, p.At - at) })];
        }

        static Piece LastWord(List<Piece> pieces, int before)
        {
            for (var i = before - 1; i > 0; i--) if (pieces[i].Text.Any(char.IsLetterOrDigit)) return pieces[i];
            return pieces[0];
        }

        /// <param name="over">The sentence seems complete.</param>
        AsrResult Result(bool over)
        {
            var starts = new List<int>();
            var text = Join(_pieces, starts);
            // Every hearing ends with a full stop, whether the speaker is done or not.
            if (!over) text = text.TrimEnd('.', ',', '!', '?', '…', '-', ' ', '。', '、', '，', '？', '！');
            text = (_done + text).Trim();
            var count = _doneCount + _pieces.Count;
            var times = new List<(int, int)>(_doneTimes);
            for (var i = 0; i < _pieces.Count; i++) times.Add((_done.Length + starts[i], _dropped + (int)(_pieces[i].At * Rate)));
            return new(text, _finished, null, _finished ? text.Length : Math.Min(_done.TrimEnd().Length, text.Length), count == 0 ? Nothing : (_doneSum + _pieces.Sum(p => p.LogProb)) / count, times);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref model._open);
        }
    }

    int First => (int)(pace.First * 16000);
    int Step => (int)(pace.Step * 16000);
}
