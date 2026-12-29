using System.Diagnostics;
using System.Globalization;
using Talkie.Engine;
using Talkie.Native;

namespace Talkie.Bench;

/// <summary>One model on recordings of single sentences: ears FOLDER --model ultra|gigaam|xasr|haas|tiny|big|manas|language [--threads 2] [--cuts 1,2,99] [--lang de] [--part 0/3]</summary>
static class Ears
{
    public static void Run(string root, string[] args, Func<string, string, string> arg)
    {
        NativeRuntime.Initialize(Path.Combine(root, "native"), true);
        Environment.CurrentDirectory = Path.Combine(root, "models");
        var threads = int.Parse(arg("threads", "2"));
        var (name, language) = (arg("model", "ultra"), arg("lang", "en"));
        var t0 = Stopwatch.GetTimestamp();
        IEar? ear = name switch
        {
            "ultra" => new SherpaEar("asr-eu", "nemo_transducer", threads),
            "gigaam" => new SherpaEar("asr-ru-en", "nemo_transducer", threads),
            "xasr" => new SherpaEar("asr-zh", "transducer", threads),
            "haas" => new TransducerModel("asr-ja", threads),
            "tiny" => new TransducerModel("asr-ko", threads),
            _ => null,
        };
        using var check = name is "manas" or "joint" ? new TurkishCheck("asr-tr-check", Path.Combine(NativeRuntime.ListenFolder, "balbal_ops.dll"), threads) { Trust = double.Parse(arg("trust", "16"), CultureInfo.InvariantCulture) } : null;
        using var mihu = name is "mihu" or "joint" ? new TurkishModel("asr-tr") : null;
        using var big = name == "big" ? new CardEar("asr-big.gguf") : null;
        using var tongue = name == "language" ? new LanguageEar("language.gguf", threads, false) : null;
        var all = arg("among", "en,tr,de,fr,es,pt,ru,uk,it,pl,zh,ja,ko").Split(',');
        Console.WriteLine($"# loaded in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
        var part = arg("part", "0/1").Split('/').Select(int.Parse).ToArray();
        var (audio, ms, n) = (0.0, 0.0, 0);
        foreach (var folder in args[1].Split(','))
        foreach (var file in Directory.GetFiles(folder, "*.wav").Order().Take(int.Parse(arg("limit", "9999"))).Where((_, i) => i % part[1] == part[0]))
        {
            var x = Wav.Read(file);
            if (args.Contains("--trim")) x = Trim(x);
            foreach (var cut in arg("cuts", "99").Split(',').Select(c => double.Parse(c, CultureInfo.InvariantCulture)))
            {
                // The cut counts from the first word; half a second before it belongs to every sentence.
                var length = (int)Math.Min(x.Length, (cut + .5) * 16000);
                if (cut < 90 && length == x.Length) continue;
                var heard = x.AsSpan(0, length);
                t0 = Stopwatch.GetTimestamp();
                string text; float sure = 0;
                if (ear != null) { var p = ear.Hear(heard); text = string.Concat(p.Select(q => q.Text)).Replace('▁', ' ').Trim(); sure = p.Count == 0 ? -9 : p.Average(q => q.LogProb); }
                else if (mihu != null)
                {
                    using var s = mihu.Open();
                    s.Push(heard);
                    if (cut > 90) s.Finish();
                    AsrResult r = default;
                    while (s.Next() is { } q) { r = q; if (r.IsFinal) break; }
                    (text, sure) = (r.Text ?? "", r.Sure);
                    if (check != null)
                    {
                        t0 = Stopwatch.GetTimestamp();
                        text = check.Join(text, check.Listen(heard, out var f), f);
                    }
                }
                else if (check != null) text = check.Write(check.Listen(heard, out var frames), frames);
                else if (big != null) text = big.Hear(heard, language);
                else text = string.Join(" ", tongue!.Judge(heard, all).Select(q => q.ToString("0.0000", CultureInfo.InvariantCulture)));
                ms += Stopwatch.GetElapsedTime(t0).TotalMilliseconds; audio += length / 16000.0; n++;
                Console.WriteLine($"{Path.GetFileName(folder)}\t{Path.GetFileNameWithoutExtension(file)}\t{cut.ToString(CultureInfo.InvariantCulture)}\t{sure.ToString("0.000", CultureInfo.InvariantCulture)}\t{text}");
            }
        }
        Console.WriteLine($"# {ms / n:0} ms per {audio / n:0.0} s clip; {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB");
        ear?.Dispose();
    }

    internal static float[] Trim(float[] x)
    {
        var peak = x.Max(Math.Abs);
        for (var i = 0; i + 320 <= x.Length; i += 320)
            if (x.AsSpan(i, 320).ToArray().Max(Math.Abs) > .25f * peak) return x[Math.Max(0, i - 8000)..];
        return x;
    }
}
