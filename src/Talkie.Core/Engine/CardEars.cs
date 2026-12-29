using System.Runtime.InteropServices;
using System.Text;
using static Talkie.Native.Transcribe;

namespace Talkie.Engine;

/// <summary>Tells from the sound alone which language somebody speaks. Runs on the processor, a tenth of a second per question.</summary>
sealed unsafe class LanguageEar : IDisposable
{
    readonly Lock _gate = new();
    nint _model, _session;

    /// <param name="gpu">Whether other models of the same library may use the graphics card.</param>
    public LanguageEar(string file, int threads, bool gpu)
    {
        Start(gpu);
        ModelParams p;
        transcribe_model_load_params_init(&p);
        p.Backend = Cpu;
        Check(transcribe_model_load_file(file, &p, out _model));
        LanguageSessionParams s;
        transcribe_langid_session_params_init(&s);
        s.Threads = threads;
        Check(transcribe_langid_session_init(_model, &s, out _session));
    }

    /// <summary>Probability of each of the languages, which add up to one.</summary>
    public float[] Judge(ReadOnlySpan<float> audio, IReadOnlyList<string> languages)
    {
        var result = new float[languages.Count];
        // Everybody speaks up; how loud the call is does not matter.
        var peak = 1e-4f;
        foreach (var x in audio) peak = Math.Max(peak, Math.Abs(x));
        var gain = Math.Min(20, .5f / peak);
        var loud = new float[audio.Length];
        for (var i = 0; i < loud.Length; i++) loud[i] = audio[i] * gain;
        var names = stackalloc byte*[languages.Count];
        try
        {
            for (var i = 0; i < languages.Count; i++) names[i] = (byte*)Marshal.StringToCoTaskMemUTF8(languages[i]);
            LanguageParams p;
            transcribe_langid_params_init(&p);
            p.Allowed = names;
            p.Count = languages.Count;
            lock (_gate)
            {
                fixed (float* a = loud) Check(transcribe_langid_run(_session, a, loud.Length, &p));
                LanguageResult r;
                transcribe_langid_result_init(&r);
                Check(transcribe_langid_get_result(_session, &r));
                for (var i = 0; i < r.Count; i++)
                {
                    LanguageCandidate c;
                    transcribe_langid_candidate_init(&c);
                    if (transcribe_langid_get_candidate(_session, i, &c) != 0) break;
                    var code = Marshal.PtrToStringUTF8((nint)c.Code);
                    for (var j = 0; j < languages.Count; j++) if (languages[j] == code) result[j] = c.P;
                }
            }
        }
        finally { for (var i = 0; i < languages.Count; i++) Marshal.FreeCoTaskMem((nint)names[i]); }
        return result;
    }

    public void Dispose()
    {
        if (_session != 0) transcribe_langid_session_free(_session);
        if (_model != 0) transcribe_model_free(_model);
        (_session, _model) = (0, 0);
    }
}

/// <summary>The big recogniser. It lives on the graphics card and hears every finished sentence a second time.</summary>
sealed unsafe class CardEar : IDisposable
{
    nint _model, _session;

    public static bool Knows(string language) => language is "de" or "en" or "fr" or "es" or "it" or "pt" or "zh" or "ko";

    public CardEar(string file)
    {
        Start(true);
        ModelParams p;
        transcribe_model_load_params_init(&p);
        p.Backend = Vulkan;
        p.Device = Card();
        if (p.Device == 0) throw new InvalidOperationException("transcribe: no graphics card");
        Check(transcribe_model_load_file(file, &p, out _model));
        SessionParams s;
        transcribe_session_params_init(&s);
        s.Threads = 2;
        Check(transcribe_session_init(_model, &s, out _session));
    }

    /// <summary>Only one thread may call this.</summary>
    public string Hear(ReadOnlySpan<float> audio, string language)
    {
        RunParams p;
        transcribe_run_params_init(&p);
        fixed (byte* l = Encoding.UTF8.GetBytes(language + "\0"))
        fixed (float* a = audio)
        {
            p.Language = l;
            Check(transcribe_run(_session, a, audio.Length, &p));
        }
        return Marshal.PtrToStringUTF8((nint)transcribe_full_text(_session))?.Trim() ?? "";
    }

    public void Dispose()
    {
        if (_session != 0) transcribe_session_free(_session);
        if (_model != 0) transcribe_model_free(_model);
        (_session, _model) = (0, 0);
    }
}
