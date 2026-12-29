using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>The parts of transcribe.cpp 0.6 that Talkie calls. Lives in native/listen, see tools/listen.ps1.</summary>
static unsafe class Transcribe
{
    const string Lib = "transcribe";
    public const int Cpu = 1, Vulkan = 3;
    const uint AllowCpu = 1, AllowVulkan = 4;

    [StructLayout(LayoutKind.Sequential)] public struct BackendParams { public ulong Size; public byte* Folder; public uint Allowed; }
    [StructLayout(LayoutKind.Sequential)] public struct DeviceInfo { public ulong Size; public byte* Name, Description, Kind, Id; public ulong Total, Free; public int Type; public byte* Uuid; }
    [StructLayout(LayoutKind.Sequential)] public struct ModelParams { public ulong Size; public int Backend; public nint Device; public byte NoMap, MetadataOnly; }
    [StructLayout(LayoutKind.Sequential)] public struct SessionParams { public ulong Size; public int Threads, CacheType, Context; }
    [StructLayout(LayoutKind.Sequential)]
    public struct RunParams
    {
        public ulong Size; public int Task, Timestamps, Punctuation, Numbers, Diarize; public byte* Language, Target; public byte KeepTags; public nint Family;
        public int Drafts; public byte** Vocabulary; public int VocabularyCount; public byte* Prompt, Prefix; public int Style;
    }
    [StructLayout(LayoutKind.Sequential)] public struct LanguageSessionParams { public ulong Size; public int Threads; }
    [StructLayout(LayoutKind.Sequential)] public struct LanguageParams { public ulong Size; public byte** Allowed; public int Count; }
    [StructLayout(LayoutKind.Sequential)] public struct LanguageResult { public ulong Size; public int Count; public float Mass; }
    [StructLayout(LayoutKind.Sequential)] public struct LanguageCandidate { public ulong Size; public int Index; public byte* Code, Name; public float P, Logit; }

    [DllImport(Lib)] static extern int transcribe_init_backends_ex(BackendParams* p);
    [DllImport(Lib)] static extern void transcribe_backend_init_params_init(BackendParams* p);
    [DllImport(Lib)] static extern void transcribe_log_set(delegate* unmanaged[Cdecl]<int, byte*, void*, void> callback, void* user);
    [DllImport(Lib)] static extern int transcribe_device_count();
    [DllImport(Lib)] static extern nint transcribe_device_get(int index);
    [DllImport(Lib)] static extern void transcribe_device_info_init(DeviceInfo* p);
    [DllImport(Lib)] static extern int transcribe_device_get_info(nint device, DeviceInfo* p);
    [DllImport(Lib)] public static extern void transcribe_model_load_params_init(ModelParams* p);
    [DllImport(Lib)] public static extern int transcribe_model_load_file([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ModelParams* p, out nint model);
    [DllImport(Lib)] public static extern void transcribe_model_free(nint model);
    [DllImport(Lib)] public static extern void transcribe_session_params_init(SessionParams* p);
    [DllImport(Lib)] public static extern int transcribe_session_init(nint model, SessionParams* p, out nint session);
    [DllImport(Lib)] public static extern void transcribe_session_free(nint session);
    [DllImport(Lib)] public static extern void transcribe_run_params_init(RunParams* p);
    [DllImport(Lib)] public static extern int transcribe_run(nint session, float* samples, int count, RunParams* p);
    [DllImport(Lib)] public static extern byte* transcribe_full_text(nint session);
    [DllImport(Lib)] public static extern void transcribe_langid_session_params_init(LanguageSessionParams* p);
    [DllImport(Lib)] public static extern int transcribe_langid_session_init(nint model, LanguageSessionParams* p, out nint session);
    [DllImport(Lib)] public static extern void transcribe_langid_session_free(nint session);
    [DllImport(Lib)] public static extern void transcribe_langid_params_init(LanguageParams* p);
    [DllImport(Lib)] public static extern int transcribe_langid_run(nint session, float* samples, int count, LanguageParams* p);
    [DllImport(Lib)] public static extern void transcribe_langid_result_init(LanguageResult* p);
    [DllImport(Lib)] public static extern int transcribe_langid_get_result(nint session, LanguageResult* p);
    [DllImport(Lib)] public static extern void transcribe_langid_candidate_init(LanguageCandidate* p);
    [DllImport(Lib)] public static extern int transcribe_langid_get_candidate(nint session, int index, LanguageCandidate* p);
    [DllImport(Lib)] static extern byte* transcribe_status_string(int status);

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])] static void Quiet(int level, byte* text, void* user) { }

    static readonly Lock Gate = new();
    static bool? _gpu;

    /// <summary>Loads the library once. A graphics card can only be used when the first caller allowed it.</summary>
    public static void Start(bool gpu)
    {
        lock (Gate)
        {
            if (_gpu != null) return;
            transcribe_log_set(&Quiet, null);
            BackendParams p;
            transcribe_backend_init_params_init(&p);
            var folder = System.Text.Encoding.UTF8.GetBytes(NativeRuntime.ListenFolder + "\0");
            fixed (byte* f = folder)
            {
                p.Folder = f;
                p.Allowed = AllowCpu | (gpu && NativeRuntime.Graphics ? AllowVulkan : 0);
                Check(transcribe_init_backends_ex(&p));
            }
            _gpu = (p.Allowed & AllowVulkan) != 0;
        }
    }

    /// <summary>The graphics card with the most memory of its own, or 0.</summary>
    public static nint Card()
    {
        var (best, most) = ((nint)0, 0ul);
        for (var i = 0; i < transcribe_device_count(); i++)
        {
            DeviceInfo d;
            transcribe_device_info_init(&d);
            var device = transcribe_device_get(i);
            if (device == 0 || transcribe_device_get_info(device, &d) != 0 || d.Type != 1 || d.Total <= most) continue;
            (best, most) = (device, d.Total);
        }
        return best;
    }

    public static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException("transcribe: " + Marshal.PtrToStringUTF8((nint)transcribe_status_string(status)));
    }
}
