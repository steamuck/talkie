using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Talkie.Engine;

namespace Talkie.Models;

/// <param name="Offset">Where it begins, if only a part of the published file is needed.</param>
public sealed record ModelFile(string Name, string Source, long Size, string Sha256, long? Offset = null);
/// <summary>A folder packed into one file: smaller, but its publisher may replace it.</summary>
public sealed record ModelArchive(string Url, long Size, string Sha256);

/// <param name="Target">File, or folder, below the models directory. Also the key of its name in the window's texts.</param>
/// <param name="Model">What its makers call it.</param>
/// <param name="Source">Where the single files are, in a revision that never changes.</param>
/// <param name="Archive">Tried first where there is one.</param>
public sealed record ModelPart(string Target, string Model, string Source, ModelFile[] Files, ModelArchive? Archive = null)
{
    public long Size => Archive?.Size ?? Files.Sum(f => f.Size);
    public bool IsFolder => !Target.Contains('.');
    /// <summary>The largest file; a folder without it was never complete.</summary>
    internal string Marker => Files.MaxBy(f => f.Size)!.Name;
}

public enum DownloadStep { Loading, Checking, Unpacking }
public readonly record struct DownloadState(long Done, long Total, DownloadStep Step);

/// <summary>Downloads the models once, resuming after interruptions and checking every byte before use.</summary>
public sealed class ModelStore(string root)
{
    const string Hub = "https://huggingface.co/", Sherpa = "https://github.com/k2-fsa/sherpa-onnx/releases/download/";

    public static readonly IReadOnlyList<ModelPart> Parts =
    [
        new(Recognizer.Turkish, "mihu turkish-stt-66m-v2", Hub + "mihuai/turkish-stt-66m-v2/resolve/e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a/",
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", 70489381, "bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5"),
            new("decoder.int8.onnx", "decoder.int8.onnx", 540688, "9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51"),
            new("joiner.int8.onnx", "joiner.int8.onnx", 259417, "ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757"),
            new("tokens.txt", "tokens.txt", 4236, "fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75"),
            new("NOTICE", "LICENSE", 4130, "551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e"),
        ]),
        new(Recognizer.Check, "balbal-v2-manas", Hub + "erayyapagci/balbal-v2-manas/resolve/7a82e5b2fe2a4c97cbdd85b9c0bcf5b24f3517ca/",
        [
            new("model.onnx", "onnx/model.onnx", 23603114, "d2ba645863d108b66efa815deb4098c807a5be870f1ce5a4000cfe400ff2806f"),
            new("model.onnx.data", "onnx/model.onnx.data", 345311488, "6264d5cef4c75dd284738880be561d63b4b2259cadd3b24fd8c04b4f1f43a812"),
            new("tokenizer.vocab", "tokenizer/tokenizer.vocab", 49039, "c1ac2a67e5f2a10f85102208a5ff6bc5c38ac8975b7114d23f0773b84bc7a938"),
            new("LICENSE", "LICENSE", 5136, "e5cf217077d84f09b676aec06186cf508b24014a1cd11ec7d750badaf3707a76"),
        ]),
        new(Recognizer.Pair, "GigaAM v4", Hub + "csukuangfj/sherpa-onnx-nemo-transducer-punct-giga-am-v4-ru-en-2026-11-28/resolve/963201ca6ea635f0c37efa8b1d1ab62f9b47cdb1/",
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", 240077125, "fb46dc31e87e4984dae9a2505dceb2cb9bf7b45dc12992dd09425dc0a773ce9d"),
            new("decoder.onnx", "decoder.onnx", 4600143, "af4b2b18119edd8886f7f1707e425fdf6d33b04fecee10694946c097b75073d2"),
            new("joiner.onnx", "joiner.onnx", 2712927, "5dd00da87105cefba92ee239a04d6e1fdb8b22c3e8240223aa435da732828aee"),
            new("tokens.txt", "tokens.txt", 9982, "4af4f59269ff664ea6a55838b12fa0cb5e07bd5e019202b4d38b3fbc9275e923"),
            new("LICENSE", "LICENSE", 1061, "d02ed0afc408cb4ed5eb34b233096ad8c3db8b6751cd9385276a6725dbf92925"),
        ], new(Sherpa + "asr-models/sherpa-onnx-nemo-transducer-punct-giga-am-v4-ru-en-2026-11-28.tar.bz2", 166999918, "e4221f872c942dd8b552df3c855eb7a7a01ab11893a0aceae7578bef2b5b2b23")),
        new(Recognizer.Europe, "Parakeet Ultra", Hub + "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8/resolve/4b0343cafa24552cee726dedd0c36d7aaf97d87d/",
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", 653312951, "11c856ea0e80397aeff33bdb14ff80e7adf67d331da1797626a9c57b16aa1250"),
            new("decoder.int8.onnx", "decoder.int8.onnx", 11845274, "1fab98fe6c12aded87d2da66272cc9e148d0a0044ce3850a12fe56302ec4a922"),
            new("joiner.int8.onnx", "joiner.int8.onnx", 6355277, "8a71aaccfdba3d451775507a889afd2257d2e754463fd81095a8c8f290f924c2"),
            new("tokens.txt", "tokens.txt", 93939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ], new(Sherpa + "asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8.tar.bz2", 487805035, "daf0c8a415d98707b4d0815387d9fce02449725710f7447062578a5dd823d50b")),
        new(Recognizer.Chinese, "X-ASR zh-en", Hub + "csukuangfj2/sherpa-onnx-x-asr-zipformer-transducer-zh-en-punct-int8-2026-06-03/resolve/ce812cc05d858539a68dd42e86f4fd7a9ce1acf0/",
        [
            new("encoder-epoch-99-avg-1.int8.onnx", "encoder-epoch-99-avg-1.int8.onnx", 161744450, "fe0198b52626f2a1012ebb6d6a7259c5137c4c964f3a524135e353f4687b5d14"),
            new("decoder-epoch-99-avg-1.onnx", "decoder-epoch-99-avg-1.onnx", 11309084, "a9fe7c320337e6f510809c028a8accf074d45f42aab852e2d29830babc41a3f9"),
            new("joiner-epoch-99-avg-1.int8.onnx", "joiner-epoch-99-avg-1.int8.onnx", 2581422, "aedb7fa697b2ab43f20499826fff7c997eea7d67db77be97769aeeeb726e63b3"),
            new("tokens.txt", "tokens.txt", 58806, "b818a60878b9aae978cbb8ad594acbd403d76d1af2e31ef4197c84e2dbdba27c"),
        ], new(Sherpa + "asr-models/sherpa-onnx-x-asr-zipformer-transducer-zh-en-punct-int8-2026-06-03.tar.bz2", 136396739, "5d02c36d7b44e886b7c8f0d8e051f8713acab96c264bb6ef9e718be39a6a2224")),
        new(Recognizer.Japanese, "Haas-ja v1.5", Hub + "csukuangfj/sherpa-onnx-nemo-haas-ja-v1.5-int8/resolve/e3557be7ae513042233f495beaba2d5acfc50b35/",
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", 42503437, "bafc370aeb5fdd521f85c329fd0798139f430f1eeb6e6c3433fc43aee386c843"),
            new("encoder.int8.weights", "encoder.int8.weights", 609820416, "75d89966eddd675e7d780e1e95bbd456d78e0caba82a425898dba263b31a31ae"),
            new("decoder.int8.onnx", "decoder.int8.onnx", 4000983, "8ec1cfb14a591e15c4733073148c9bbf51bfa5f802b0026ce00b5609a4977ce3"),
            new("joiner.int8.onnx", "joiner.int8.onnx", 3057993, "7c0b79d8e7191984aef2e41e30fd53e3e36c398ce8e9fbbbd621e11063064b2b"),
            new("tokens.txt", "tokens.txt", 28704, "ec78b13c5d9f156cf0d5fdbd6b5aec5785680f319c92630c11d5d11b14b83a84"),
        ]),
        new(Recognizer.Korean, "TinyASR ko", Hub + "csukuangfj/sherpa-onnx-tiny-asr-zapformer-ko-int8/resolve/bbf9c6a3e0e5d883352402ec5b4e208131e79166/",
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", 67346464, "f2023eb9254c9b7239d719ce5ff736a81b6203ae21afa0266db05c1f8f48f780"),
            new("decoder.int8.onnx", "decoder.int8.onnx", 2036512, "cea84bfa6a7af600fd966b5168c4520d0f54832cfdd24ea7c9c4afdc80b406c9"),
            new("joiner.int8.onnx", "joiner.int8.onnx", 2159092, "9a2524f0af3b23a81ef7ddeb985e65c4f51e43957c4f9c1713601e6893821faa"),
            new("tokens.txt", "tokens.txt", 34316, "7f8baf30184dc58f2a28820d7a23abe5cb3539ea7d0be32aa6da4427e7ad83b8"),
            new("LICENSE", "LICENSE", 35149, "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"),
        ]),
        new(Recognizer.Tongue, "VoxLingua107 ECAPA", Hub + "handy-computer/lang-id-voxlingua107-ecapa-gguf/resolve/e59f0f3847e77723b7d58447ef9456fa0c7e9436/",
            [new(Recognizer.Tongue, "lang-id-voxlingua107-ecapa-Q8_0.gguf", 26693632, "063e6cb0af3d53085fc7d68356dfde5ecee2ffa7bc79855f7e4ff930081bfe3a")]),
        new(Fast, "VoxNexus MT 0.6B", Hub + "csukuangfj/sherpa-onnx-voxnexus-mt-0.6b-int4/resolve/88a05164efafb619d328a4fd1e4f291060f08110/",
        [
            new("shared_weights.data", "shared_weights.data", 468433584, "a7b663f7b5e109af89bfe8b2e091872b92579b0b4d158770313e3f5fdcd5e89e"),
            new("encoder.onnx", "encoder.onnx", 843263, "0fdf89eb8f0af4e169ff6ca29861905a9e557e192977e1be018334a218497f61"),
            new("decoder.onnx", "decoder.onnx", 431829, "53356cf7c786f789ecf6c1f36132048d7737136d2f2fc8e5bc12a7617e4148a0"),
            new("tokenizer.json", "tokenizer.json", 15722628, "ed25f90f3be0b2933c2bd0d65ee724d26ab3898abd6bf9caaf393a92c1a855e3"),
            new("LICENSE", "LICENSE", 20676, "e7dfddce21a6631b28db9f4641e9e57adda3ec77d8f7fad17dc2d7b0b4a36370"),
            new("GEMMA_TERMS", "GEMMA_TERMS", 14059, "8f14717ad1cb6e783cae8dc238640e5e15315ca0cbccba58dd96cc8da5b117a8"),
            new("NOTICE", "NOTICE", 1958, "ba2e8525e158f14dfc711031bcec9cb3c6a54548cc528fd81f60b768b5a0eb9e"),
        ], new(Sherpa + "mt-models/sherpa-onnx-voxnexus-mt-0.6b-int4.tar.bz2", 402992503, "61e4beb2d6ab530a2eccbf47c247e3a1f8a199c58eaf7e9b8367cf6ffbec513c")),
        // Of the publisher's 8-bit version only the table of words.
        new(Words, "VoxNexus MT 0.6B", Hub + "csukuangfj/sherpa-onnx-voxnexus-mt-0.6b-int8/resolve/7ca7c2fa49571a5846d28e1be4c757e6f44e8018/",
            [new(Words, "shared_weights.data", 148221164, "f5656fe625c1bcf1a12c11dc68b79182c5990e13e0608f4fd3f50bde8518c3b2", 230400)]),
        new(Recognizer.Card, "Cohere Transcribe 2.0", Hub + "handy-computer/cohere-transcribe-2.0-gguf/resolve/c5ee570b152bafdede71a08da15a10526d889209/",
            [new(Recognizer.Card, "cohere-transcribe-2.0-Q4_K_M.gguf", 1404711296, "27ce7f9d9a69bf00353e8d69a17a4a79f070fad993a3e836ab76514589da8890")]),
        new(Polish, "Gemma 4 E2B", Hub + "unsloth/gemma-4-E2B-it-qat-GGUF/resolve/66a399f68ddd113b06dff02fca9523e55465d11d/",
            [new(Polish, "gemma-4-E2B-it-qat-UD-Q4_K_XL.gguf", 2620370976, "e531007218dfab990486a5de7676a6932d6ea8dea233d1f698d7c21cf8a16889")]),
        new(Voice, "Supertonic 3", Hub + "csukuangfj2/sherpa-onnx-supertonic-3-tts-int8-2026-05-11/resolve/cca5a0e6c96e1d2c720986bf7e75fcc81dee3ae4/",
        [
            new("vector_estimator.int8.onnx", "vector_estimator.int8.onnx", 78400833, "20cd86fa5c6effedfda0e7cffe5b0569ca401c440a0c3a1d72bf39286c0db3fd"),
            new("text_encoder.int8.onnx", "text_encoder.int8.onnx", 36416150, "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff"),
            new("vocoder.int8.onnx", "vocoder.int8.onnx", 25991073, "e923d60f53f95eb1ce235f1dc33ec56d9c057823c96fa6f8acf98f32b0da6152"),
            new("duration_predictor.int8.onnx", "duration_predictor.int8.onnx", 3700147, "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db"),
            new("voice.bin", "voice.bin", 517168, "67d5209b0ee8ce6c74105ffbe12fe6a7628aea3b4ba2fcb308a4a67938a93ce8"),
            new("unicode_indexer.bin", "unicode_indexer.bin", 262144, "8402ca48e5189a8950138580b0fff64db6f072f24ac07cd54ba8b2fbb9883b30"),
            new("tts.json", "tts.json", 8253, "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09"),
            new("LICENSE", "LICENSE", 1070, "0dfe0d0ba84416fe3879d9a34f4909d8d0137c78d1e95834177b0414ac096fa2"),
        ], new(Sherpa + "tts-models/sherpa-onnx-supertonic-3-tts-int8-2026-05-11.tar.bz2", 128774318, "82fa96f91c4ef8abaae3a14a3f4153facf88bed821d1f7331cec2700f432c427")),
    ];

    public const string Fast = "fast", Words = Fast + FastTranslator.Table, Polish = "quality.gguf", Voice = "tts", Check = Recognizer.Check, Card = Recognizer.Card, Tongue = Recognizer.Tongue;

    /// <summary>Which of the expected languages a model hears.</summary>
    public static IEnumerable<string> HeardBy(ModelPart part, IReadOnlyList<string> expected) => expected.Where(l => Recognizer.Home(l, expected, part.Target == Recognizer.Europe) == part.Target);

    public static ModelPart Part(string target) => Parts.First(p => p.Target == target);

    static readonly HttpClient Http = CreateClient();
    readonly string _models = Path.Combine(root, "models");

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Talkie/2.0");
        return c;
    }

    public bool Has(ModelPart p)
    {
        var path = Path.Combine(_models, p.Target);
        // Single files and folders only get their final name after verification.
        return p.IsFolder ? File.Exists(Path.Combine(path, p.Marker)) : File.Exists(path);
    }

    public bool Has(string target) => Has(Part(target));

    /// <summary>What these settings use, the indispensable first. Without the others everything works, just not as well.</summary>
    public IEnumerable<(ModelPart Part, bool Essential)> Wanted(EngineSettings s)
    {
        var level = s.Level == PowerLevel.Auto ? Hardware.Suggest() : s.Level;
        string[] homes = [.. s.Expected.Select(l => Recognizer.Home(l, s.Expected, level >= PowerLevel.High)).Distinct()];
        foreach (var h in homes)
            // The small model for Russian and English does until the strong one has arrived.
            yield return (Part(h), h != Recognizer.Europe || !Has(Recognizer.Pair) || s.Expected.Any(l => Recognizer.Home(l, s.Expected, false) == Recognizer.Europe));
        if (homes.Length > 1) yield return (Part(Recognizer.Tongue), true);
        yield return (Part(Fast), true);
        yield return (Part(Words), false);
        if (homes.Contains(Recognizer.Turkish)) yield return (Part(Recognizer.Check), false);
        if (s.Speech) yield return (Part(Voice), false);
        var card = Hardware.CardMemory();
        if (Hardware.FitsCard(level, s.Graphics, card) && s.Expected.Any(CardEar.Knows)) yield return (Part(Recognizer.Card), false);
        if (Hardware.FitsPolish(level, s.Graphics, s.Polish, card)) yield return (Part(Polish), false);
    }

    public IEnumerable<ModelPart> Missing(EngineSettings s) => Wanted(s).Where(w => w.Essential && !Has(w.Part)).Select(w => w.Part);

    public async Task Download(ModelPart part, IProgress<DownloadState> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(_models);
        var target = Path.Combine(_models, part.Target);
        var room = part.Files.Sum(f => f.Size) + (part.Archive?.Size ?? 0) + (100 << 20);
        if (new DriveInfo(Path.GetFullPath(_models)).AvailableFreeSpace + Begun(target) < room) throw new EngineException(Trouble.NoSpace, (room >> 20).ToString());
        if (part.Archive is { } a)
            try { await Unpack(part, a, target, progress, cancel); return; }
            // Replaced, moved or damaged: its files are published one by one as well.
            catch (Exception e) when (e is EngineException { Trouble: Trouble.ModelBroken } or HttpRequestException { StatusCode: not null }) { }
        var folder = part.IsFolder ? target + ".part" : _models;
        Directory.CreateDirectory(folder);
        var done = 0L;
        foreach (var f in part.Files)
        {
            var file = Path.Combine(folder, f.Name) + (part.IsFolder ? "" : ".download");
            var before = done;
            await Get(part.Source + f.Source, f.Offset, f.Size, f.Sha256, file, new Relay(p => progress.Report(new(before + p.Done, part.Files.Sum(x => x.Size), p.Step))), cancel);
            done += f.Size;
        }
        if (part.IsFolder) Place(folder, target);
        else File.Move(target + ".download", target, true);
    }

    static long Begun(string target) =>
        (File.Exists(target + ".download") ? new FileInfo(target + ".download").Length : 0) + (Directory.Exists(target + ".part") ? new DirectoryInfo(target + ".part").EnumerateFiles().Sum(f => f.Length) : 0);

    static void Place(string folder, string target)
    {
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(folder, target);
    }

    static async Task Unpack(ModelPart part, ModelArchive archive, string target, IProgress<DownloadState> progress, CancellationToken cancel)
    {
        string file = target + ".download", folder = target + ".part";
        await Get(archive.Url, null, archive.Size, archive.Sha256, file, progress, cancel);
        progress.Report(new(archive.Size, archive.Size, DownloadStep.Unpacking));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        // tar.exe has shipped with Windows since 10 1803 and reads bzip2.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var x in (string[])["-xjf", file, "-C", folder, "--strip-components", "1", "--exclude", "*test_wavs*"]) start.ArgumentList.Add(x);
        using (var tar = Process.Start(start)!)
        {
            try { await tar.WaitForExitAsync(cancel); }
            catch (OperationCanceledException) { tar.Kill(); throw; }
            if (tar.ExitCode != 0 || !File.Exists(Path.Combine(folder, part.Marker))) throw new EngineException(Trouble.ModelBroken, part.Target);
        }
        Place(folder, target);
        File.Delete(file);
    }

    sealed class Relay(Action<DownloadState> report) : IProgress<DownloadState>
    {
        public void Report(DownloadState value) => report(value);
    }

    /// <summary>Downloads one file and only accepts it when every byte is right.</summary>
    static async Task Get(string url, long? offset, long size, string sha256, string file, IProgress<DownloadState> progress, CancellationToken cancel)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { await Fetch(url, offset, size, file, progress, cancel); break; }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) { throw; }
            catch (Exception e) when (attempt < 5 && !cancel.IsCancellationRequested && e is HttpRequestException or IOException) { await Task.Delay(TimeSpan.FromSeconds(2 << attempt), cancel); }
        }
        progress.Report(new(size, size, DownloadStep.Checking));
        await using var s = File.OpenRead(file);
        if (Convert.ToHexString(await SHA256.HashDataAsync(s, cancel)).Equals(sha256, StringComparison.OrdinalIgnoreCase)) return;
        s.Close();
        File.Delete(file);
        throw new EngineException(Trouble.ModelBroken, url);
    }

    static async Task Fetch(string url, long? offset, long size, string file, IProgress<DownloadState> progress, CancellationToken cancel)
    {
        await using var output = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1 << 20, true);
        if (output.Length > size) output.SetLength(0);
        if (output.Length == size) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (offset is { } start) request.Headers.Range = new RangeHeaderValue(start + output.Length, start + size - 1);
        else if (output.Length > 0) request.Headers.Range = new RangeHeaderValue(output.Length, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent) { if (offset > 0) throw new EngineException(Trouble.ModelBroken, url); output.SetLength(0); }
        output.Seek(0, SeekOrigin.End);
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[1 << 18];
        var last = 0L;
        while (true)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stall.CancelAfter(TimeSpan.FromSeconds(30));
            int n;
            try { n = await input.ReadAsync(buffer, stall.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new IOException("stalled"); }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), cancel);
            if (Environment.TickCount64 - last > 120) { last = Environment.TickCount64; progress.Report(new(output.Length, size, DownloadStep.Loading)); }
        }
        await output.FlushAsync(cancel);
        if (output.Length < size) throw new IOException("closed early");
    }
}
