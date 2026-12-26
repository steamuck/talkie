using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Talkie.Models;

/// <param name="Target">File, or folder for archives, below the models directory.</param>
/// <param name="Marker">File that proves an unpacked folder is complete.</param>
/// <param name="Files">The single files of a folder that is not published as an archive.</param>
public sealed record ModelPart(string Name, string Purpose, string Url, long Size, string Sha256, string Target, string? Marker, bool Required, ModelFile[]? Files = null);
public sealed record ModelFile(string Name, string Source, long Size, string Sha256);

/// <summary>Downloads the models once, resuming after interruptions and checking every byte before use.</summary>
public sealed class ModelStore(string root)
{
    public static readonly IReadOnlyList<ModelPart> Parts =
    [
        new("Türkçe konuşma", "mihu turkish-stt-66m-v2", "https://huggingface.co/mihuai/turkish-stt-66m-v2/resolve/e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a/",
            71297852, "", "asr-tr", "encoder.int8.onnx", true,
            [
                new("encoder.int8.onnx", "encoder.int8.onnx", 70489381, "bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5"),
                new("decoder.int8.onnx", "decoder.int8.onnx", 540688, "9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51"),
                new("joiner.int8.onnx", "joiner.int8.onnx", 259417, "ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757"),
                new("tokens.txt", "tokens.txt", 4236, "fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75"),
                new("NOTICE", "LICENSE", 4130, "551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e"),
            ]),
        new("Rusça ve İngilizce konuşma", "GigaAM v4", "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-transducer-punct-giga-am-v4-ru-en-2026-11-28.tar.bz2",
            166999918, "e4221f872c942dd8b552df3c855eb7a7a01ab11893a0aceae7578bef2b5b2b23", "asr-ru-en", "encoder.int8.onnx", true),
        new("Diğer dillerde konuşma", "NVIDIA Nemotron 3.5 ASR", "https://huggingface.co/nvidia/nemotron-3.5-asr-streaming-0.6b/resolve/main/nemotron-3.5-asr-streaming-0.6b.q8_0.gguf",
            742090464, "3fc991d3badad7277c11030a7519832cddaf2057aafed6d4b25147e953a070b1", Broad, null, false),
        new("Canlı çeviri", "VoxNexus MT 0.6B", "https://github.com/k2-fsa/sherpa-onnx/releases/download/mt-models/sherpa-onnx-voxnexus-mt-0.6b-int4.tar.bz2",
            402992503, "61e4beb2d6ab530a2eccbf47c247e3a1f8a199c58eaf7e9b8367cf6ffbec513c", "fast", "shared_weights.data", true),
        new("Seslendirme", "Supertonic 3", "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/sherpa-onnx-supertonic-3-tts-int8-2026-05-11.tar.bz2",
            128774318, "82fa96f91c4ef8abaae3a14a3f4153facf88bed821d1f7331cec2700f432c427", "tts", "voice.bin", false),
        new("Cümle cilalama", "Gemma 4 E2B", "https://huggingface.co/unsloth/gemma-4-E2B-it-qat-GGUF/resolve/main/gemma-4-E2B-it-qat-UD-Q4_K_XL.gguf",
            2620370976, "e531007218dfab990486a5de7676a6932d6ea8dea233d1f698d7c21cf8a16889", "quality.gguf", null, false),
    ];

    /// <summary>Hears the languages that have no model of their own.</summary>
    public const string Broad = "asr.gguf";

    static readonly HttpClient Http = CreateClient();
    readonly string _models = Path.Combine(root, "models");

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Talkie/1.0");
        return c;
    }

    public bool Has(ModelPart p)
    {
        var path = Path.Combine(_models, p.Target);
        // Single files only get their final name after verification.
        return p.Marker == null ? File.Exists(path) : File.Exists(Path.Combine(path, p.Marker)) && !Directory.Exists(path + ".part");
    }

    /// <param name="languages">What is going to be spoken.</param>
    public IEnumerable<ModelPart> Missing(IEnumerable<string> languages)
    {
        var others = languages.Any(l => !Engine.Recognizer.Special(l));
        return Parts.Where(p => (p.Required || others && p.Target == Broad) && !Has(p));
    }

    public async Task Download(ModelPart part, IProgress<(long Done, long Total, string Step)> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(_models);
        var target = Path.Combine(_models, part.Target);
        var folder = target + ".part";
        if (part.Files is { } files)
        {
            Directory.CreateDirectory(folder);
            var done = 0L;
            foreach (var f in files)
            {
                var before = done;
                await Get(part.Name, part.Url + f.Source, f.Size, f.Sha256, Path.Combine(folder, f.Name), new Relay(p => progress.Report((before + p.Item1, part.Size, p.Item3))), cancel);
                done += f.Size;
            }
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(folder, target);
            return;
        }
        var file = target + ".download";
        await Get(part.Name, part.Url, part.Size, part.Sha256, file, progress, cancel);
        if (part.Marker == null) { File.Move(file, target, true); return; }

        progress.Report((part.Size, part.Size, "Açılıyor"));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        // tar.exe has shipped with Windows since 10 1803 and reads bzip2.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in (string[])["-xjf", file, "-C", folder, "--strip-components", "1"]) start.ArgumentList.Add(a);
        using (var tar = Process.Start(start)!)
        {
            await tar.WaitForExitAsync(cancel);
            if (tar.ExitCode != 0 || !File.Exists(Path.Combine(folder, part.Marker))) throw new InvalidDataException($"{part.Name}: arşiv açılamadı.");
        }
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(folder, target);
        File.Delete(file);
    }

    sealed class Relay(Action<(long, long, string)> report) : IProgress<(long, long, string)>
    {
        public void Report((long, long, string) value) => report(value);
    }

    /// <summary>Downloads one file and only accepts it when every byte is right.</summary>
    static async Task Get(string name, string url, long size, string sha256, string file, IProgress<(long, long, string)> progress, CancellationToken cancel)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { await Fetch(url, size, file, progress, cancel); break; }
            catch (Exception e) when (attempt < 5 && !cancel.IsCancellationRequested && e is HttpRequestException or IOException) { await Task.Delay(TimeSpan.FromSeconds(2 << attempt), cancel); }
        }
        progress.Report((size, size, "Doğrulanıyor"));
        await using var s = File.OpenRead(file);
        if (Convert.ToHexString(await SHA256.HashDataAsync(s, cancel)).Equals(sha256, StringComparison.OrdinalIgnoreCase)) return;
        s.Close();
        File.Delete(file);
        throw new InvalidDataException($"{name}: indirilen dosya bozuk çıktı, yeniden deneyin.");
    }

    static async Task Fetch(string url, long size, string file, IProgress<(long, long, string)> progress, CancellationToken cancel)
    {
        await using var output = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1 << 20, true);
        if (output.Length > size) output.SetLength(0);
        if (output.Length == size) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (output.Length > 0) request.Headers.Range = new RangeHeaderValue(output.Length, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent) output.SetLength(0);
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
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new IOException("Bağlantı durdu."); }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), cancel);
            if (Environment.TickCount64 - last > 120) { last = Environment.TickCount64; progress.Report((output.Length, size, "İndiriliyor")); }
        }
        await output.FlushAsync(cancel);
        if (output.Length < size) throw new IOException("Bağlantı erken kapandı.");
    }
}
