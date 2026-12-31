using Microsoft.ML.OnnxRuntime;

namespace Talkie.Engine;

/// <summary>Silero VAD. The session is shared; every speaker keeps its own recurrent state.</summary>
public sealed class VadModel : IDisposable
{
    public const int FrameSamples = 512;
    readonly InferenceSession _session;
    readonly RunOptions _run = new();
    static readonly string[] In = ["x", "h", "c"], Out = ["prob", "new_h", "new_c"];

    public VadModel(string path)
    {
        using var o = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _session = new InferenceSession(path, o);
    }

    public State CreateState() => new(this);
    public void Dispose() { _session.Dispose(); _run.Dispose(); }

    public sealed class State : IVoiceDetector
    {
        readonly VadModel _owner;
        readonly float[] _x = new float[FrameSamples], _prob = new float[1];
        readonly float[][] _h = [new float[128], new float[128]], _c = [new float[128], new float[128]];
        readonly OrtValue _vx, _vp;
        readonly OrtValue[] _vh, _vc;
        int _i;

        internal State(VadModel owner)
        {
            _owner = owner;
            _vx = OrtValue.CreateTensorValueFromMemory(_x, [1, FrameSamples]);
            _vp = OrtValue.CreateTensorValueFromMemory(_prob, [1, 1]);
            _vh = [.. _h.Select(a => OrtValue.CreateTensorValueFromMemory(a, [2, 1, 64]))];
            _vc = [.. _c.Select(a => OrtValue.CreateTensorValueFromMemory(a, [2, 1, 64]))];
        }

        public float Process(ReadOnlySpan<float> frame)
        {
            frame.CopyTo(_x);
            var j = 1 - _i;
            _owner._session.Run(_owner._run, In, [_vx, _vh[_i], _vc[_i]], Out, [_vp, _vh[j], _vc[j]]);
            _i = j;
            return _prob[0];
        }

        public void Reset() { foreach (var a in _h) Array.Clear(a); foreach (var a in _c) Array.Clear(a); }

        public void Dispose()
        {
            _vx.Dispose(); _vp.Dispose();
            foreach (var v in _vh) v.Dispose();
            foreach (var v in _vc) v.Dispose();
        }
    }
}
