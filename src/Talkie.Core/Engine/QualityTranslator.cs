using System.Numerics.Tensors;
using System.Text;
using Talkie.Native;

namespace Talkie.Engine;

/// <summary>
/// Gemma 4 E2B through llama.cpp. Corrects the plain translation of a finished sentence and makes it sound spoken, using
/// matching glossary terms. It is not shown earlier lines: it mixes them into its answer more often than they help.
/// </summary>
public sealed unsafe class QualityTranslator : IDisposable
{
    const int ContextTokens = 1536;
    nint _model, _ctx;
    readonly nint _vocab, _memory;
    readonly int _vocabSize;
    readonly List<int> _cached = [];

    public QualityTranslator(string path, int gpu, int threads)
    {
        Llama.EnsureInitialized();
        var mp = Llama.llama_model_default_params();
        mp.GpuLayers = gpu >= 0 ? 999 : 0;
        if (gpu >= 0) { mp.MainGpu = gpu; mp.SplitMode = 0; }
        fixed (byte* p = Encoding.UTF8.GetBytes(path + '\0')) _model = Llama.llama_model_load_from_file(p, mp);
        if (_model == 0) throw new InvalidOperationException("Cannot load " + path);
        var cp = Llama.llama_context_default_params();
        cp.Ctx = ContextTokens; cp.Batch = 512; cp.UBatch = 512; cp.SeqMax = 1;
        cp.Threads = cp.ThreadsBatch = threads;
        cp.SwaFull = 1; cp.NoPerf = 1; cp.OffloadKqv = (byte)(gpu >= 0 ? 1 : 0);
        _ctx = Llama.llama_init_from_model(_model, cp);
        if (_ctx == 0) { Llama.llama_model_free(_model); _model = 0; throw new InvalidOperationException("Not enough memory on the graphics card."); }
        _vocab = Llama.llama_model_get_vocab(_model);
        _vocabSize = Llama.llama_vocab_n_tokens(_vocab);
        _memory = Llama.llama_get_memory(_ctx);
    }

    internal static string BuildPrompt(string text, Language source, Language target, IReadOnlyList<(string From, string To)> terms, string draft, bool familiar = true)
    {
        var s = new StringBuilder(1100);
        // The fixed part comes first so its KV cache is reused between calls. Asked for a free translation instead, the
        // small model drifts from the meaning; as a corrector it beats the draft in all directions but English to Turkish.
        s.Append("<|turn>user\nYou finish the subtitles of live voice chat between friends, often while gaming. The original comes from speech recognition: ")
         .Append("it may miss punctuation or contain small mishearings. A machine already made a draft translation. Usually it is right and you simply repeat it. ")
         .Append(familiar ? "Correct wrong meaning, unnatural wording, and formal address (say \"you\" informally to one person). " : "Correct wrong meaning and unnatural wording. ")
         .Append("Keep every fact, name, negation, question and swear word; add nothing and leave nothing out.\n");
        s.Append("Translate from ").Append(source.English).Append(" to ").Append(target.English).Append(". Answer only with the final ").Append(target.English).Append(" sentence.\n");
        if (terms.Count > 0) s.Append("Terms: ").AppendJoin("; ", terms.Select(t => $"\"{t.From}\" = \"{t.To}\"")).Append('\n');
        s.Append(source.English).Append(" original: ").Append(text).Append('\n').Append(target.English).Append(" draft: ").Append(draft).Append("<turn|>\n<|turn>model\n");
        return s.ToString();
    }

    public string Translate(string text, string source, string target, IReadOnlyList<(string, string)> terms, string draft, CancellationToken cancel = default, bool familiar = true)
    {
        if (Languages.Find(source) is not { } src || Languages.Find(target) is not { } tgt) throw new NotSupportedException();
        var prompt = Tokenize(BuildPrompt(text, src, tgt, terms, draft, familiar));
        if (prompt.Count > ContextTokens - 220) return "";

        var keep = 0;
        while (keep < _cached.Count && keep < prompt.Count - 1 && _cached[keep] == prompt[keep]) keep++;
        if (!Llama.llama_memory_seq_rm(_memory, 0, keep, -1)) { Llama.llama_memory_clear(_memory, true); keep = 0; }
        _cached.RemoveRange(keep, _cached.Count - keep);
        Feed(prompt.GetRange(keep, prompt.Count - keep));

        var bytes = new List<byte>(256);
        var output = new List<int>(64);
        var limit = Math.Min(200, text.Length + 40);
        var piece = stackalloc byte[256];
        while (output.Count < limit)
        {
            cancel.ThrowIfCancellationRequested();
            var next = TensorPrimitives.IndexOfMax(new ReadOnlySpan<float>(Llama.llama_get_logits_ith(_ctx, -1), _vocabSize));
            if (Llama.llama_vocab_is_eog(_vocab, next)) break;
            output.Add(next);
            var n = Llama.llama_token_to_piece(_vocab, next, piece, 256, 0, false);
            for (var i = 0; i < n; i++) bytes.Add(piece[i]);
            if (n > 0 && bytes[^1] == '\n' && bytes.Count > 1 || FastTranslator.Repeats(output)) break;
            Feed([next]);
        }
        return Clean(Encoding.UTF8.GetString([.. bytes]), text);
    }

    internal static string Clean(string s, string source)
    {
        s = s.Trim();
        if (s.Length > 1 && s[0] is '"' or '“' && s[^1] is '"' or '”' && source.TrimStart() is not ['"', ..]) s = s[1..^1].Trim();
        return s;
    }

    List<int> Tokenize(string s)
    {
        var utf8 = Encoding.UTF8.GetBytes(s);
        var tokens = new int[utf8.Length + 8];
        fixed (byte* p = utf8) fixed (int* t = tokens)
        {
            var n = Llama.llama_tokenize(_vocab, p, utf8.Length, t, tokens.Length, true, true);
            return [.. tokens.AsSpan(0, Math.Max(0, n))];
        }
    }

    void Feed(List<int> tokens)
    {
        var size = Math.Min(512, tokens.Count);
        int* id = stackalloc int[size], pos = stackalloc int[size], count = stackalloc int[size];
        var seq = stackalloc int*[size];
        var logits = stackalloc sbyte[size];
        var zero = 0;
        for (var start = 0; start < tokens.Count; start += 512)
        {
            var n = Math.Min(512, tokens.Count - start);
            for (var i = 0; i < n; i++)
            {
                id[i] = tokens[start + i]; pos[i] = _cached.Count + i; count[i] = 1; seq[i] = &zero;
                logits[i] = (sbyte)(start + i == tokens.Count - 1 ? 1 : 0);
            }
            if (Llama.llama_decode(_ctx, new Llama.Batch { Count = n, Token = id, Pos = pos, SeqCount = count, SeqId = seq, Logits = logits }) != 0)
            {
                _cached.Clear();
                Llama.llama_memory_clear(_memory, true);
                throw new InvalidOperationException("The graphics card did not finish.");
            }
            _cached.AddRange(tokens.GetRange(start, n));
        }
    }

    public void Dispose()
    {
        if (_ctx != 0) Llama.llama_free(_ctx);
        if (_model != 0) Llama.llama_model_free(_model);
        _ctx = _model = 0;
    }
}
