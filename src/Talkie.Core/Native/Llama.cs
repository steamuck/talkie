using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>Minimal bindings for the llama.dll in native/vulkan: llama.cpp at commit 1715275, as built for NeMo-Speech.cpp 0.4.</summary>
static unsafe partial class Llama
{
    const string Lib = "llama", Ggml = "ggml", GgmlBase = "ggml-base";

    [StructLayout(LayoutKind.Sequential)]
    public struct ModelParams
    {
        public nint Devices, TensorBuftOverrides;
        public int GpuLayers, SplitMode, LoadMode, LazyMode, MainGpu;
        public nint TensorSplit, ProgressCallback, ProgressUserData, KvOverrides;
        public byte VocabOnly, CheckTensors, UseExtraBufts, NoHost, NoAlloc, LoadMtp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ContextParams
    {
        public uint Ctx, Batch, UBatch, SeqMax, RsSeq, OutputsMax, OutputsMaxPerSeq;
        public int Threads, ThreadsBatch;
        public int CtxType, RopeScaling, Pooling, Attention, FlashAttn;
        public float RopeBase, RopeScale, YarnExt, YarnAttn, YarnFast, YarnSlow;
        public uint YarnOrigCtx;
        public nint CbEval, CbEvalUser;
        public int TypeK, TypeV;
        public nuint MoeCacheSize; public float MoeCacheCpuShare;
        public nint AbortCallback, AbortData;
        public byte Embeddings, OffloadKqv, NoPerf, OpOffload, SwaFull, KvUnified;
        public nint Samplers; public nuint SamplerCount;
        public nint CtxOther;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Batch { public int Count; public int* Token; public float* Embd; public int* Pos; public int* SeqCount; public int** SeqId; public sbyte* Logits; }

    [LibraryImport(Lib)] public static partial void llama_backend_init();
    [LibraryImport(Lib)] public static partial ModelParams llama_model_default_params();
    [LibraryImport(Lib)] public static partial ContextParams llama_context_default_params();
    [LibraryImport(Lib)] public static partial nint llama_model_load_from_file(byte* path, ModelParams p);
    [LibraryImport(Lib)] public static partial void llama_model_free(nint model);
    [LibraryImport(Lib)] public static partial nint llama_init_from_model(nint model, ContextParams p);
    [LibraryImport(Lib)] public static partial void llama_free(nint ctx);
    [LibraryImport(Lib)] public static partial nint llama_model_get_vocab(nint model);
    [LibraryImport(Lib)] public static partial int llama_vocab_n_tokens(nint vocab);
    [LibraryImport(Lib)] public static partial int llama_tokenize(nint vocab, byte* text, int len, int* tokens, int max, [MarshalAs(UnmanagedType.U1)] bool addSpecial, [MarshalAs(UnmanagedType.U1)] bool parseSpecial);
    [LibraryImport(Lib)] public static partial int llama_token_to_piece(nint vocab, int token, byte* buf, int len, int lstrip, [MarshalAs(UnmanagedType.U1)] bool special);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool llama_vocab_is_eog(nint vocab, int token);
    [LibraryImport(Lib)] public static partial int llama_decode(nint ctx, Batch batch);
    [LibraryImport(Lib)] public static partial float* llama_get_logits_ith(nint ctx, int i);
    [LibraryImport(Lib)] public static partial nint llama_get_memory(nint ctx);
    [LibraryImport(Lib)] public static partial void llama_memory_clear(nint memory, [MarshalAs(UnmanagedType.U1)] bool data);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool llama_memory_seq_rm(nint memory, int seq, int p0, int p1);
    [LibraryImport(Lib)] public static partial void llama_log_set(delegate* unmanaged[Cdecl]<int, byte*, void*, void> callback, void* user);

    [LibraryImport(Ggml)] public static partial nuint ggml_backend_dev_count();
    [LibraryImport(Ggml)] public static partial nint ggml_backend_dev_get(nuint index);
    [LibraryImport(GgmlBase)] public static partial int ggml_backend_dev_type(nint device);
    [LibraryImport(GgmlBase)] public static partial byte* ggml_backend_dev_description(nint device);
    [LibraryImport(GgmlBase)] public static partial void ggml_backend_dev_memory(nint device, nuint* free, nuint* total);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Silent(int level, byte* text, void* user) { }

    static int _initialized;
    public static void EnsureInitialized()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
        llama_log_set(&Silent, null);
        llama_backend_init();
    }
}

/// <param name="FreeBytes">What this program may still take, even if Windows had to push other programs out.</param>
public sealed record GpuDevice(int Index, string Name, bool Discrete, long FreeBytes, long TotalBytes);

public static unsafe class GpuInfo
{
    /// <summary>GPUs in the order the engines index them.</summary>
    public static List<GpuDevice> List()
    {
        var list = new List<GpuDevice>();
        for (nuint i = 0; i < Llama.ggml_backend_dev_count(); i++)
        {
            var d = Llama.ggml_backend_dev_get(i);
            var type = Llama.ggml_backend_dev_type(d);
            if (type is not (1 or 2)) continue;
            nuint free, total;
            Llama.ggml_backend_dev_memory(d, &free, &total);
            list.Add(new(list.Count, Marshal.PtrToStringUTF8((nint)Llama.ggml_backend_dev_description(d)) ?? "GPU", type == 1, (long)free, (long)total));
        }
        return list;
    }
}
