using System.Diagnostics;
using Talkie.Bench;
using Talkie.Engine;
using Talkie.Native;

Console.OutputEncoding = System.Text.Encoding.UTF8;
string Arg(string name, string fallback) { var i = Array.IndexOf(args, "--" + name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
var root = Arg("root", FindRoot());
var gpu = int.Parse(Arg("gpu", "0"));
if (int.TryParse(Arg("cores", ""), out var cores)) Process.GetCurrentProcess().ProcessorAffinity = (1 << cores) - 1;
FullSpeed.Ask(!args.Contains("--crowded"));
switch (args.FirstOrDefault())
{
    case "listen": Listen(); break;
    case "fetch": Fetch(); break;
    case "mt": Mt(); break;
    case "grow": Grow(); break;
    case "idle": Idle(); break;
    case "tts": Tts(); break;
    case "detect": Detect(); break;
    case "cast": Cast(); break;
    case "split": Split(); break;
    case "echo": Talkie.Bench.Echo.Run(args[1], args[2], Arg); break;
    case "who": Who(); break;
    case "window": Window(); break;
    case "call": Call(); break;
    case "turns": Turns(); break;
    case "lag": Lag(); break;
    case "discord": new FakeDiscord(int.Parse(args[1]), int.Parse(args[2]), args.Contains("--no-pan"), Arg("device", "\0")).Run(args[3..].TakeWhile(a => !a.StartsWith("--")).ToArray()); break;
    case "play": Play(); break;
    case "devices": foreach (var d in Talkie.Audio.AudioDevices.Outputs()) Console.WriteLine($"out\t{d.Name}\t{d.Id}"); foreach (var d in Talkie.Audio.AudioDevices.Inputs()) Console.WriteLine($"in\t{d.Name}\t{d.Id}"); foreach (var a in Talkie.Audio.AudioDevices.Apps()) Console.WriteLine($"app  {a.Exe} | {a.Name} | {a.Pid} | {a.Active}"); break;
    case "loud": Loud(); break;
    case "familiar": Familiar(); break;
    case "sim": Sim(); break;
    case "card": CardLoad(); break;
    case "room": Room(); break;
    case "frames": Frames(); break;
    case "ears": Talkie.Bench.Ears.Run(root, args, Arg); break;
    default: Console.WriteLine("listen DIR | sim DIR... | detect DIR | mt FILE | ears DIR --model NAME ..., each with --level Auto|Light|Balanced|High|Max --graphics Auto|On|Off --polish Auto|On|Off"); break;
}

// The settings the application would use, unless told otherwise.
EngineSettings Settings(bool speech = false)
{
    var s = Hardware.Choose(new EngineSettings { Root = root, Level = Enum.Parse<PowerLevel>(Arg("level", "Auto")), Graphics = Enum.Parse<Extra>(Arg("graphics", gpu < 0 ? "Off" : "Auto")), Polish = Enum.Parse<Extra>(Arg("polish", "Auto")), Expected = Arg("expect", "tr,ru,en").Split(','), Speech = speech });
    if (args.Contains("--no-check")) s = s with { CheckThreads = 0, Card = false };
    if (args.Contains("--listen")) s = s with { ListenThreads = int.Parse(Arg("listen", "2")) };
    if (args.Contains("--listeners")) s = s with { Pace = s.Pace with { Listeners = int.Parse(Arg("listeners", "2")) } };
    if (args.Contains("--threads")) s = s with { TranslatorThreads = int.Parse(Arg("threads", "2")) };
    if (args.Contains("--strong")) s = s with { Strong = Arg("strong", "1") == "1" };
    return s;
}

// Downloads one model the way the first start does: fetch FOLDER TARGET
void Fetch()
{
    var store = new Talkie.Models.ModelStore(args[1]);
    var part = Talkie.Models.ModelStore.Parts.First(p => p.Target == args[2]);
    var t0 = Stopwatch.GetTimestamp();
    store.Download(part, new Progress<Talkie.Models.DownloadState>(), default).Wait();
    Console.WriteLine($"{part.Target}: complete {store.Has(part)}, {Stopwatch.GetElapsedTime(t0).TotalSeconds:0} s");
}

// The recognisers as the engine uses them, on recordings of single sentences: listen DIR [--lang tr] [--usual tr] [--expect tr,ru,en] [--part 0/3]
void Listen()
{
    using var ears = new Recognizer(Settings());
    var process = Process.GetCurrentProcess();
    var (cpu, audio, ms, n) = (process.TotalProcessorTime, 0.0, 0.0, 0);
    var tags = new Dictionary<string, int>();
    var last = new List<double>();
    var firsts = new List<double>();
    var changes = 0;
    var part = Arg("part", "0/1").Split('/').Select(int.Parse).ToArray();
    foreach (var file in Directory.GetFiles(args[1], "*.wav").Order().Where((_, i) => i % part[1] == part[0]))
    {
        var x = Ears.Trim(Wav.Read(file));
        using var stream = ears.Open(args.Contains("--lang") ? Arg("lang", "tr") : null, args.Contains("--usual") ? Arg("usual", "tr") : null);
        AsrResult result = default;
        double at = 0, first = -1; var flips = 0;
        void Take() { while (stream.Next() is { } r) { if (r.Text.Length > 0) { if (first < 0) first = at; else if (r.Language != result.Language) flips++; } result = r; if (args.Contains("--show")) Console.WriteLine($"    {r.Language} {r.Sure:0.00} {r.Fixed,3} {r.Text}"); if (r.IsFinal) break; } }
        var t0 = Stopwatch.GetTimestamp();
        for (var i = 0; i + 512 <= x.Length; i += 512) { stream.Push(x.AsSpan(i, 512)); at = (i + 512) / 16000.0; Take(); }
        var t1 = Stopwatch.GetTimestamp();
        stream.Finish();
        Take();
        last.Add(Stopwatch.GetElapsedTime(t1).TotalMilliseconds);
        ms += Stopwatch.GetElapsedTime(t0).TotalMilliseconds; audio += x.Length / 16000.0; n++;
        tags[result.Language ?? "-"] = tags.GetValueOrDefault(result.Language ?? "-") + 1;
        if (first >= 0) firsts.Add(first);
        changes += flips;
        Console.WriteLine($"{result.Language}\t{Path.GetFileNameWithoutExtension(file)}\t{result.Sure:0.00}\t{result.Text}");
    }
    process.Refresh();
    firsts.Sort();
    last.Sort();
    Console.WriteLine($"# {string.Join(" ", tags.OrderByDescending(t => t.Value).Select(t => $"{t.Key} {t.Value}"))}; load {ears.Load:0.000}; first words {firsts[firsts.Count / 2]:0.0} s into the clip (90 % {firsts[firsts.Count * 9 / 10]:0.0}), language changed {changes} times; end of sentence {last[last.Count / 2]:0} ms (90 % {last[last.Count * 9 / 10]:0}); real time x{audio * 1000 / ms:0}; {(process.TotalProcessorTime - cpu).TotalSeconds / audio * 100:0} % of one core per second of speech; {process.PeakWorkingSet64 >> 20} MB");
}

void Mt()
{
    NativeRuntime.Initialize(Path.Combine(root, "native"), gpu >= 0);
    var glossary = Glossary.Load(Path.Combine(root, "assets", "glossary.json"));
    var t0 = Stopwatch.GetTimestamp();
    using var fast = new FastTranslator(Path.Combine(root, "models", "fast"), Path.Combine(root, "assets", "words.bin"), int.Parse(Arg("threads", "2"))) { Foresight = int.Parse(Arg("foresight", "4")), Loyalty = float.Parse(Arg("loyalty", "1.5"), System.Globalization.CultureInfo.InvariantCulture), Nearness = float.Parse(Arg("near", "2"), System.Globalization.CultureInfo.InvariantCulture), Likeness = float.Parse(Arg("like", "4"), System.Globalization.CultureInfo.InvariantCulture) };
    Console.WriteLine($"# fast load {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms"); t0 = Stopwatch.GetTimestamp();
    using var quality = args.Contains("--nq") ? null : new QualityTranslator(Path.Combine(root, "models", "quality.gguf"), gpu, 6);
    Console.WriteLine($"# quality load {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms; {string.Join(", ", GpuInfo.List())}");
    double tf = 0, tq = 0; var n = 0;
    foreach (var line in File.ReadAllLines(args[1]).Where(l => l.Contains('|')))
    {
        var p = line.Split('|', 3);
        t0 = Stopwatch.GetTimestamp(); var a = fast.Translate(p[2], p[0], p[1]); var ta = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        t0 = Stopwatch.GetTimestamp(); var b = fast.Translate(glossary.ToPlain(p[2], p[0]), p[0], p[1]); var tb = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        var (plain, terms) = args.Contains("--said") ? (p[2], glossary.Match(p[2], p[0], p[1])) : glossary.Explain(p[2], p[0], p[1]);
        t0 = Stopwatch.GetTimestamp(); var c = quality?.Translate(plain, p[0], p[1], terms, b) ?? ""; var tc = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (n++ > 0) { tf += tb; tq += tc; }
        Console.WriteLine($"{p[0]}>{p[1]} {p[2]}\n   fast  {a} [{ta:0}]" + (b != a ? $"\n   plain {b} [{tb:0}]" : "") + $"\n   gemma {c} [{tc:0}]" + (terms.Count > 0 ? "  {" + string.Join("; ", terms) + "}" : ""));
    }
    Console.WriteLine($"# mean fast {tf / (n - 1):0} ms, quality {tq / (n - 1):0} ms");
    if (args.Contains("--hold")) { Console.WriteLine("HOLD"); Thread.Sleep(6000); }
}

/// familiar FILE: what the step from "siz" to "sen" makes of Turkish sentences, what the slang list makes of them, and what is taken for a broken word.
void Familiar()
{
    var glossary = Glossary.Load(Path.Combine(root, "assets", "glossary.json"));
    var language = Arg("language", "tr");
    foreach (var l in File.ReadLines(args[1]))
    {
        if (language == "tr" && Address.Familiar(l, "", "en") is var f && f != l) Console.WriteLine($"sen\t{l}\t{f}");
        else if (glossary.ToPlain(l, language) is var p && p != l) Console.WriteLine($"plain\t{l}\t{p}");
        if (language == "tr" && Address.Repaired(l) is var r && r != l) Console.WriteLine($"repaired\t{l}\t{r}");
    }
}

/// loud PID SECONDS: which outputs a program plays on, how loud it gets there and for how long.
void Loud()
{
    using var all = new NAudio.CoreAudioApi.MMDeviceEnumerator();
    var (peak, heard) = (new Dictionary<string, float>(), new Dictionary<string, int>());
    for (var end = Environment.TickCount64 + int.Parse(args[2]) * 1000; Environment.TickCount64 < end; Thread.Sleep(50))
        foreach (var d in all.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
        {
            d.AudioSessionManager.RefreshSessions();
            var sessions = d.AudioSessionManager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
                if (sessions[i].GetProcessID == uint.Parse(args[1]) && sessions[i].AudioMeterInformation.MasterPeakValue is > .001f and var v)
                    (peak[d.FriendlyName], heard[d.FriendlyName]) = (Math.Max(v, peak.GetValueOrDefault(d.FriendlyName)), heard.GetValueOrDefault(d.FriendlyName) + 1);
        }
    foreach (var (d, v) in peak) Console.WriteLine($"{d}: peak {v:0.000}, {heard[d] * .05:0.0} s with sound");
    if (peak.Count == 0) Console.WriteLine("silent everywhere");
}

// Behaves like a game that needs the processor: threads that share the work of every picture. frames [--workers n --ms per picture and thread --seconds n]
void Frames()
{
    int workers = int.Parse(Arg("workers", "6")), seconds = int.Parse(Arg("seconds", "20"));
    double ms = double.Parse(Arg("ms", "6"), System.Globalization.CultureInfo.InvariantCulture), x = 1;
    static double Work(long n) { double v = 1; for (var i = 0L; i < n; i++) v = v * 1.0000001 + 1e-9; return v; }
    Work(1 << 24);
    var t0 = Stopwatch.GetTimestamp(); Work(1 << 26);
    var steps = (long)((1 << 26) / Stopwatch.GetElapsedTime(t0).TotalMilliseconds * ms);
    var times = new List<double>();
    using var barrier = new Barrier(workers, _ => { times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds); t0 = Stopwatch.GetTimestamp(); });
    var end = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
    var over = false;
    var threads = Enumerable.Range(0, workers).Select(_ => new Thread(() => { while (!over) { x += Work(steps); if (Stopwatch.GetTimestamp() > end) over = true; barrier.SignalAndWait(); } })).ToArray();
    t0 = Stopwatch.GetTimestamp();
    foreach (var t in threads) t.Start();
    foreach (var t in threads) if (!t.Join((seconds + 5) * 1000)) break;
    times.RemoveAt(0); times.Sort();
    Console.WriteLine($"{workers} threads: {1000 / times.Average():0} pictures/s, p50 {times[times.Count / 2]:0.0} p95 {times[times.Count * 95 / 100]:0.0} p99 {times[times.Count * 99 / 100]:0.0} ms");
    Environment.Exit(0);
}

// Sentences that grow word by word, as they do while somebody speaks: grow FILE.json [--threads n --foresight 0,4 --loyalty 0,1.5 --step 2 --part 1/4 --out PREFIX]
void Grow()
{
    NativeRuntime.Initialize(Path.Combine(root, "native"), false);
    var glossary = Glossary.Load(Path.Combine(root, "assets", "glossary.json"));
    var sets = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[1])).RootElement;
    int[] part = [.. Arg("part", "1/1").Split('/').Select(int.Parse)], foresights = [.. Arg("foresight", "4").Split(',').Select(int.Parse)];
    var step = int.Parse(Arg("step", "2"));
    // One after the other on the same sentence, so that whatever else the computer does meets all of them.
    float[] loyalties = [.. Arg("loyalty", "1.5").Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture))];
    var ways = foresights.SelectMany(f => loyalties.Select(l => (f, l))).Select(x => (Fast: new FastTranslator(Path.Combine(root, "models", "fast"), Path.Combine(root, "assets", "words.bin"), int.Parse(Arg("threads", "2"))) { Foresight = x.f, Loyalty = x.l, Nearness = float.Parse(Arg("near", "2"), System.Globalization.CultureInfo.InvariantCulture), Likeness = float.Parse(Arg("like", "4"), System.Globalization.CultureInfo.InvariantCulture) }, Live: new List<double>(), Final: new List<double>())).ToArray();
    var results = ways.Select(_ => new Dictionary<string, List<string>>()).ToArray();
    var (erased, written, shown) = (new long[ways.Length], new long[ways.Length], new string[ways.Length]);
    foreach (var w in ways) w.Fast.Translate("Hello", "en", "tr");
    int number = 0, other = 0, all = 0;
    foreach (var set in sets.EnumerateObject())
    {
        var (from, to) = (set.Name.Split('>')[0], set.Name.Split('>')[1]);
        if (!Languages.All.Any(l => l.Code == from) || !Languages.All.Any(l => l.Code == to)) continue;
        foreach (var line in set.Value.EnumerateArray())
        {
            if (number++ % part[1] != part[0] - 1) continue;
            var text = line.ValueKind == System.Text.Json.JsonValueKind.Array ? line[0].GetString()! : line.GetString()!;
            var cuts = Languages.Unspaced(from) ? [.. Enumerable.Range(1, text.Length / 4).Select(i => i * 4)] : text.Select((c, i) => (c, i)).Where(x => x.c == ' ').Select(x => x.i).ToArray();
            cuts = [.. cuts.Where((_, i) => i % step == step - 1).Append(text.Length).Distinct()];
            foreach (var cut in cuts)
            {
                var t = cut == text.Length ? text : text[..cut].TrimEnd('.', ',', '!', '?', '。', '、', '，', '？', '！');
                var first = "";
                for (var way = 0; way < ways.Length; way++)
                {
                    var (fast, live, final) = ways[way];
                    var t0 = Stopwatch.GetTimestamp();
                    var result = fast.Translate(glossary.ToPlain(t, from), from, to);
                    (cut == text.Length ? final : live).Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                    if (first == "") first = result;
                    // How much of what the reader has already seen is taken back?
                    var visible = cut == text.Length ? result : Segmenter.OpenEnd(t, result);
                    if (cut == cuts[0]) shown[way] = "";
                    erased[way] += shown[way].Length - shown[way].AsSpan().CommonPrefixLength(visible);
                    shown[way] = visible;
                    if (cut == text.Length) { written[way] += visible.Length; if (!results[way].TryGetValue(set.Name, out var l)) results[way][set.Name] = l = []; l.Add(result); }
                    if (args.Contains("--dump")) File.AppendAllText(Arg("dump", ""), System.Text.Json.JsonSerializer.Serialize(new[] { set.Name, text, t, result }) + "\n");
                    all++;
                    if (first == result) continue;
                    other++;
                    if (args.Contains("--show")) Console.WriteLine($"{set.Name} {t}\n   {first}\n   {result}");
                }
            }
        }
    }
    for (var i = 0; i < ways.Length; i++)
    {
        var (_, live, final) = ways[i];
        live.Sort(); final.Sort();
        if (args.Contains("--out")) File.WriteAllText(Arg("out", "") + i + ".json", System.Text.Json.JsonSerializer.Serialize(results[i]));
        Console.WriteLine($"# foresight {ways[i].Fast.Foresight} loyalty {ways[i].Fast.Loyalty}: taken back {100.0 * erased[i] / written[i]:0} %; live n {live.Count} mean {live.Average():0} p50 {live[live.Count / 2]:0} p95 {live[live.Count * 95 / 100]:0} ms; final n {final.Count} mean {final.Average():0} p50 {final[final.Count / 2]:0} p95 {final[final.Count * 95 / 100]:0} ms");
    }
    Console.WriteLine($"# {other} of {all} are not like the first; {Process.GetCurrentProcess().PrivateMemorySize64 >> 20} MB for {ways.Length} translators");
}

static void Threads()
{
    var before = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().ToDictionary(t => t.Id, t => t.TotalProcessorTime);
    Thread.Sleep(1000);
    foreach (var t in Process.GetCurrentProcess().Threads.Cast<ProcessThread>())
        if (before.TryGetValue(t.Id, out var b) && (t.TotalProcessorTime - b).TotalMilliseconds > 50)
        {
            var start = ThreadStart.Of(t.Id);
            var m = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().FirstOrDefault(m => start >= m.BaseAddress && start < m.BaseAddress + m.ModuleMemorySize);
            Console.WriteLine($"   busy thread {t.Id}: {(t.TotalProcessorTime - b).TotalMilliseconds:0} ms/s, start {m?.ModuleName}+{start - (m?.BaseAddress ?? 0):x}");
        }
}

// Whether the listener on the graphics card leaves the processor alone after its work: card FOLDER
void CardLoad()
{
    NativeRuntime.Initialize(Path.Combine(root, "native"), true);
    var files = Directory.GetFiles(args[1], "*.wav").Order().Take(int.Parse(Arg("take", "6"))).ToArray();
    var t0 = Stopwatch.GetTimestamp();
    using var ear = new CardEar(Path.Combine(root, "models", "asr-big.gguf"));
    Console.WriteLine($"loaded {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms"); Threads();
    foreach (var f in files) { t0 = Stopwatch.GetTimestamp(); var text = ear.Hear(Wav.Read(f), Arg("lang", "en")); Console.WriteLine($"{Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms {text}"); }
    // Like in a call: something to hear every now and then, and a look at the processor in between.
    for (var i = 0; i < int.Parse(Arg("seconds", "20")); i++)
    {
        if (i % 3 == 0) ear.Hear(Wav.Read(files[i / 3 % files.Length]), Arg("lang", "en"));
        Console.Write($"{i,3} s "); Threads(); Console.WriteLine();
    }
}

// What the graphics card says about its memory while other programs come and go: room [--quality]
void Room()
{
    NativeRuntime.Initialize(Path.Combine(root, "native"), true);
    using var usage = new CardUsage();
    void Say(string what) { var t1 = Stopwatch.GetTimestamp(); var used = usage.Read(); var ms = Stopwatch.GetElapsedTime(t1).TotalMilliseconds; Console.WriteLine($"{what}: {string.Join(", ", GpuInfo.List().Select(g => $"for us free {g.FreeBytes >> 20} of {g.TotalBytes >> 20} MB"))}, all programs use {used >> 20} MB ({ms:0.0} ms)"); }
    Say("start");
    using var q = args.Contains("--quality") ? new QualityTranslator(Path.Combine(root, "models", "quality.gguf"), 0, 4) : null;
    using var ear = args.Contains("--ear") ? new CardEar(Path.Combine(root, "models", "asr-big.gguf")) : null;
    for (var i = 0; i < int.Parse(Arg("seconds", "20")) * 2; i++) { Say($"{i / 2.0,5:0.0} s"); Thread.Sleep(500); if (i % 4 == 0) { var t0 = Stopwatch.GetTimestamp(); q?.Translate("Merhaba, nasılsın?", "tr", "en", [], "Hello, how are you?"); Console.Write($"[{Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms] "); } }
}

// CPU use after a model has run once and memory taken by each part.
void Idle()
{
    var process = Process.GetCurrentProcess();
    void Report(string what) { process.Refresh(); var c = process.TotalProcessorTime; Thread.Sleep(1500); process.Refresh(); Console.WriteLine($"{what}: idle cpu {(process.TotalProcessorTime - c).TotalMilliseconds / 15:0} % of a core, private {process.PrivateMemorySize64 >> 20} MB, working {process.WorkingSet64 >> 20} MB"); }
    NativeRuntime.Initialize(Path.Combine(root, "native"), gpu >= 0);
    Report("start");
    Console.WriteLine(string.Join(", ", GpuInfo.List())); Report("backends");
    if (args.Contains("--ears"))
    {
        using var ears = new Recognizer(Settings()); Report("ears loaded");
    }
    if (args.Contains("--quality"))
    {
        var q = new QualityTranslator(Path.Combine(root, "models", "quality.gguf"), gpu, int.Parse(Arg("threads", "4"))); Report("quality loaded");
        q.Translate("Merhaba", "tr", "en", [], "Hello"); Report("quality used on main thread");
        var t = new Thread(() => { q.Translate("Nasılsın", "tr", "en", [], "How are you"); Report("quality used on worker"); }); t.Start(); t.Join();
        Threads();
    }
    if (args.Contains("--fast"))
    {
        var f = new FastTranslator(Path.Combine(root, "models", "fast"), Path.Combine(root, "assets", "words.bin"), 2); f.Translate("Nasılsın, iyi misin?", "tr", "en"); Report("fast used"); Threads();
    }
}

void Tts()
{
    using var tts = new SpeechSynthesizer(Path.Combine(root, "models", "tts"), int.Parse(Arg("threads", "2")));
    Directory.CreateDirectory(args[1]);
    if (args.Contains("--texts"))
    {
        // One line per sentence: language, tab, text. Every sentence is spoken by a few voices.
        var lines = File.ReadAllLines(Arg("texts", "")).Where(l => l.Contains('\t')).Select(l => l.Split('\t')).ToArray();
        for (var i = 0; i < lines.Length; i++)
            foreach (var voice in Arg("voices", "0,3,6").Split(',').Select(int.Parse))
                Wav.Write(Path.Combine(args[1], $"{i:00}_{voice}.wav"), tts.Speak(lines[i][1], lines[i][0], voice).SelectMany(x => x).ToArray(), tts.SampleRate);
        return;
    }
    foreach (var (lang, text) in new[] { ("tr", "Merhaba"), ("tr", "Arkanda biri var, hemen dön!"), ("ru", "Прикрой меня, я перезаряжаюсь."), ("en", "My internet went out and came back, what did I miss?"), ("tr", "Bugün hiç havamda değilim, iki maç atıp çıkacağım.") })
    {
        var t0 = Stopwatch.GetTimestamp();
        var pcm = tts.Speak(text, lang, int.Parse(Arg("voice", "0"))).SelectMany(x => x).ToArray();
        var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        Wav.Write(Path.Combine(args[1], $"{lang}_{text.Length}.wav"), pcm, tts.SampleRate);
        Console.WriteLine($"{lang} {text} : {ms:0} ms, {pcm.Length / 44100.0:0.00} s, peak {pcm.Max(Math.Abs):0.00}");
    }
}

// Every clip is a brand-new speaker with unknown language. Fed faster than real time; reports the language of the first caption.
void Detect()
{
    using var engine = new EngineCore(Settings());
    var files = Directory.GetFiles(args[1], "*.wav").Order().ToArray(); var seen = new System.Collections.Concurrent.ConcurrentDictionary<int, string>();
    var lines = new SortedDictionary<long, string>();
    engine.CaptionReady += c =>
    {
        if (c.Stage == CaptionStage.Live) return;
        // A line that went on after a breath arrives again with its full text.
        lock (lines) { lines[c.Id] = c.Track + "\t" + c.Source; seen[c.Track] = (seen.TryGetValue(c.Track, out var v) ? v.Split('\t')[0] : c.Language) + "\t" + string.Join(" | ", lines.Values.Where(l => l.StartsWith(c.Track + "\t")).Select(l => l.Split('\t', 2)[1])); }
    };
    for (var i = 0; i < files.Length; i++) { engine.OpenTrack(i, new TrackSettings("x", null, Arg("target", "en"))); engine.Push(i, Wav.Read(files[i])); engine.Push(i, new float[16000]); }
    var until = Environment.TickCount64 + 85000; var stable = 0; var count = 0;
    while (Environment.TickCount64 < until && stable < 12) { Thread.Sleep(250); stable = seen.Count == count && count > 0 ? stable + 1 : 0; count = seen.Count; }
    var ok = 0;
    for (var i = 0; i < files.Length; i++)
    {
        var name = Path.GetFileNameWithoutExtension(files[i]); var got = seen.GetValueOrDefault(i, "-\t"); var good = name.StartsWith(got[..got.IndexOf('\t')]) && got[0] != '\t';
        if (good) ok++;
        if (!good || args.Contains("--show")) Console.WriteLine($"{(good ? "  " : "X ")}{name}\t{got}");
    }
    Console.WriteLine($"# correct language {ok}/{files.Length}, no caption {files.Length - seen.Count}");
}

// Turns a script into one 16 kHz recording per speaker, all sharing one timeline. Used for rehearsals without a call.
void Cast()
{
    using var tts = new SpeechSynthesizer(Path.Combine(root, "models", "tts"), 4);
    var tracks = new Dictionary<string, List<float>>(); double begin = .5, end = .5;
    foreach (var line in File.ReadAllLines(args[1]).Where(l => l.Contains('|') && l[0] != '#'))
    {
        var p = line.Split('|', 5);
        var pcm = Wav.Downsample(tts.Speak(p[4], p[1], int.Parse(p[2]), 1.05f).SelectMany(x => x).ToArray(), tts.SampleRate, 16000);
        begin = p[3].Length > 0 ? begin + double.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture) : end + .35;
        if (!tracks.TryGetValue(p[0], out var t)) tracks[p[0]] = t = [];
        while (t.Count < begin * 16000) t.Add(0);
        t.AddRange(pcm);
        end = Math.Max(end, begin + pcm.Length / 16000.0);
        Console.WriteLine($"{begin,6:0.0} {p[0]}: {p[4]}");
    }
    foreach (var (name, t) in tracks)
    {
        Directory.CreateDirectory(Path.Combine(args[2], name));
        Wav.Write(Path.Combine(args[2], name, "01.wav"), [.. t], 16000);
    }
}

// Real Discord: how loud is it between words, and how much later than the sound does the sign come? Only levels are looked at.
void Lag()
{
    var seconds = int.Parse(Arg("seconds", "40")); using var window = new Talkie.Discord.DiscordWindow(Path.Combine(root, "assets", "discord.json")); Talkie.Discord.CallView v; var begin = Stopwatch.StartNew(); do { v = window.Look(); Thread.Sleep(50); } while (v.Room == null && begin.Elapsed.TotalSeconds < 5);
    if (v.Room == null) { Console.WriteLine("not in a call"); return; }
    var sync = new object(); double level = 0; long loudSince = -1, lastLoud = -1000; var blocks = new List<(bool Sign, double Level)>(); var sign = false; var lags = new List<long>(); var ends = new List<long>();
    using var capture = new Talkie.Audio.AudioCapture(Talkie.Audio.AudioCapture.Kind.App, null, pcm => { double p = 0; foreach (var x in pcm) p += x * x; var r = Math.Sqrt(p / pcm.Length); lock (sync) { level = r; var now = begin.ElapsedMilliseconds; if (r > 80) { if (now - lastLoud > 400) loudSince = now; lastLoud = now; } blocks.Add((sign, r)); } }, process: v.ProcessId);
    var live = 0; var looks = 0; while (begin.Elapsed.TotalSeconds < seconds) { v = window.Look(); looks++; if (v.Live) live++; var now = begin.ElapsedMilliseconds; var any = v.Live && v.People!.Any(p => p.Speaking); lock (sync) { if (any && !sign && now - loudSince < 1500 && loudSince > 0) lags.Add(now - loudSince); if (!any && sign) ends.Add(now - lastLoud); sign = any; } Thread.Sleep(15); }
    string Spread(IEnumerable<double> x) { var o = x.Order().ToArray(); return o.Length == 0 ? "none" : $"{o.Length} blocks, median {o[o.Length / 2]:0.0}, 90 % under {o[(int)(o.Length * .9)]:0.0}, largest {o[^1]:0}"; }
    Console.WriteLine($"people {v.People?.Count}, page alive {100.0 * live / looks:0} % of the time"); Console.WriteLine($"level without a sign: {Spread(blocks.Where(b => !b.Sign).Select(b => b.Level))}"); Console.WriteLine($"level with a sign:    {Spread(blocks.Where(b => b.Sign).Select(b => b.Level))}");
    Console.WriteLine($"sign after the sound (ms): {string.Join(" ", lags)}"); Console.WriteLine($"sign gone after the sound (ms): {string.Join(" ", ends)}");
}

// Plays a list of clips "name/file" with the given pause; signs are available for the first few only. Prints every decision.
void Turns()
{
    var folder = args[1]; var told = int.Parse(Arg("told", "4")); var pause = int.Parse(Arg("pause", "400")); var list = args[2].Split(','); var names = Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)).Order().ToArray(); var now = 0L; var target = 0UL; string Of(ulong u) => u == 0 ? "?" : Talkie.Discord.VoiceRouter.IsSlot(u) ? "line " + (u & 3) : u < 1000 ? "stranger " + u : names[u - 1000];
    using var prints = new Talkie.Discord.VoicePrints(Path.Combine(root, "assets", "voiceprint.onnx")); var router = new Talkie.Discord.VoiceRouter(prints); for (var i = 0; i < names.Length; i++) router.Place((ulong)(1000 + i));
    router.Named += (l, u) => Console.WriteLine($"{now * .02,7:0.00}   {Of(l)} belongs to {Of(u)}"); router.StrangerHeard += u => Console.WriteLine($"{now * .02,7:0.00}   new {Of(u)}"); router.Recognised += (a, b) => Console.WriteLine($"{now * .02,7:0.00}   {Of(a)} is {Of(b)}"); router.VoiceReceived += (u, b) => { if (u != target) Console.WriteLine($"{now * .02,7:0.00}   words to {Of(target = u)}"); };
    router.Live = true; for (var c = 0; c < list.Length; c++)
    {
        var who = (ulong)(1000 + Array.IndexOf(names, list[c].Split('/')[0])); var pcm = Wav.Read(Path.Combine(folder, list[c] + ".wav")).Select(x => (short)(x * 32767)).Concat(new short[pause * 16]).ToArray(); if (c == told) { router.Live = false; Console.WriteLine($"{now * .02,7:0.00} --- signs end"); } Console.WriteLine($"{now * .02,7:0.00} {list[c]} {pcm.Length / 16000.0 - pause / 1000.0:0.0} s");
        for (var i = 0; i + 320 <= pcm.Length; i += 320, now++) { if (router.Live) router.Speaking(who, i >= 8 * 320 && i < pcm.Length - pause * 16 + 8 * 320); router.Push(pcm.AsSpan(i, 320)); }
    }
}

// The whole Discord path against an imitation window that writes down who really spoke and when.
void Call()
{
    var only = int.Parse(args[1]); var truthFile = args[2]; var seconds = int.Parse(Arg("seconds", "60")); var names = new Dictionary<ulong, string>(); var got = new List<(long T, ulong User)>(); var delay = new List<string>(); var sync = new object();
    var self = Process.GetCurrentProcess(); var call = new Talkie.Discord.DiscordCall(Path.Combine(root, "assets"), only); var began = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); string At() => $"{(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - began) / 1000.0,6:0.0}";
    call.PhaseChanged += (p, t) => Console.WriteLine($"{At()} {p}: {t}"); call.RoomChanged += r => Console.WriteLine($"{At()} room {r}"); call.MemberJoined += m => { names[m.Id] = m.Name; Console.WriteLine($"{At()} + {m.Name}"); }; call.MemberLeft += id => Console.WriteLine($"{At()} - {names[id]}");
    call.Recognised += (a, b) => Console.WriteLine($"{At()} {names[a]} is {names[b]}"); call.SelfMuted += m => Console.WriteLine($"{At()} muted {m}");
    var slots = new Dictionary<ulong, ulong>(); var named = new List<long>(); var opened = new Dictionary<ulong, long>(); var next = 1000UL; call.Named += (slot, user) => { lock (sync) { var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); if (user == 0) { slots[slot] = ++next; names[next] = "..."; opened[slot] = ms; } else { names[slots[slot]] = names[user]; named.Add(ms - opened[slot]); } } };
    call.VoiceReceived += (u, pcm) => { if (Talkie.Discord.VoiceRouter.IsSlot(u)) lock (sync) u = slots[u]; var loud = false; foreach (var x in pcm) loud |= Math.Abs((int)x) > 300; if (loud) lock (sync) got.Add((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), u)); };
    var cpu = self.TotalProcessorTime; call.Start(); var advice = ""; var modes = new List<(long T, bool Live)>();
    for (var i = 0; i < seconds * 10; i++) { Thread.Sleep(100); if (call.Advice?.ToString() != advice) { advice = call.Advice?.ToString(); modes.Add((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), advice == null)); Console.WriteLine($"{At()} {(advice == null ? "signs" : "by voice")}"); } }
    self.Refresh(); var used = (self.TotalProcessorTime - cpu).TotalSeconds / seconds * 100; call.DisposeAsync().AsTask().Wait();
    // A turn owns everything delivered from its start until half a second after its end (words wait while a voice is checked).
    var turns = File.ReadAllLines(truthFile).Select(l => System.Text.Json.Nodes.JsonNode.Parse(l)!).Where(n => n["t"] != null).Select(n => (T: (long)n["t"]!, Who: (string)n["who"]!, Ms: (double)n["sec"]! * 1000)).ToList();
    foreach (var (live, label) in new[] { (true, "signs   "), (false, "by voice") })
    {
        int right = 0, wrong = 0, clean = 0, count = 0; var firsts = new List<long>();
        for (var i = 0; i < turns.Count; i++)
        {
            var t = turns[i]; if (modes.LastOrDefault(m => m.T < t.T).Live != live || t.T < began + 1500 || t.T + t.Ms > began + seconds * 1000) continue; count++;
            var end = i + 1 < turns.Count ? turns[i + 1].T + 40 : long.MaxValue; var part = got.Where(g => g.T >= t.T + 40 && g.T < end).ToList(); var ok = part.Count(g => names[g.User] == t.Who); right += ok; wrong += part.Count - ok; if (part.Count > 0) firsts.Add(part[0].T - t.T); if (ok > .85 * part.Count && part.Count > 0) clean++; else Console.WriteLine($"  {(t.T - began) / 1000.0:0.0} {t.Who} {t.Ms:0} ms -> {string.Join(", ", part.GroupBy(g => names[g.User]).Select(g => g.Key + " x" + g.Count()))}");
        }
        if (count > 0) Console.WriteLine($"# {label}: {count} turns, {clean} entirely under the right name; blocks right {right}, wrong {wrong}; first sound passed on after {firsts.Order().ElementAt(firsts.Count / 2)} ms (median), {firsts.Max()} ms (longest)");
    }
    if (named.Count > 0) Console.WriteLine($"# name after {named.Order().ElementAt(named.Count / 2)} ms (median), {named.Max()} ms (longest)");
    Console.WriteLine($"# {used:0.0} % of one core");
}

// Watches the open Discord window. Names are never printed, only their first letter.
void Window()
{
    var seconds = int.Parse(Arg("seconds", "15")); var only = int.Parse(Arg("process", "0")); string? last = null; var looks = 0; double worst = 0, sum = 0; var self = Process.GetCurrentProcess(); var cpu = self.TotalProcessorTime;
    var clock = Stopwatch.StartNew(); using var window = new Talkie.Discord.DiscordWindow(Path.Combine(root, "assets", "discord.json"), only);
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        var t = Stopwatch.GetTimestamp(); var v = window.Look(); var ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds; looks++; sum += ms; worst = Math.Max(worst, ms);
        var line = $"process {v.ProcessId != 0}, readable {v.Readable}, in a call {v.Room != null}, muted {v.Muted}, live {v.Live}, people {(v.People == null ? "not shown" : v.People.Count + ": " + string.Join(" ", v.People.Select(p => p.Name[..1] + "." + (p.Speaking ? "*" : ""))))}";
        if (line != last) Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.00}  {last = line}"); Thread.Sleep(50);
    }
    if (args.Contains("--tree") && only != 0) { using var ui = new Talkie.Discord.UiReader(); void Print(Talkie.Discord.UiNode n, int d) { Console.WriteLine($"{new string(' ', d)}{n.Type} [{n.Class}] {n.Name} {n.Role}"); foreach (var c in n.Children) Print(c, d + 1); } using var h = ui.Window(Process.GetProcessById(only).MainWindowHandle); if (h != null && ui.Read(h) is { } all) Print(all, 0); }
    self.Refresh(); Console.WriteLine($"# {looks} looks, {sum / looks:0.0} ms each, longest {worst:0} ms; {100 * (self.TotalProcessorTime - cpu).TotalSeconds / seconds:0.0} % of one core");
}

// A call between real people: first with Discord's signs, then without. Who gets which words?
void Who()
{
    var all = Directory.GetDirectories(args[1]).Order().Select(d => Directory.GetFiles(d, "*.wav").Order().SelectMany(Wav.Read).ToArray()).ToArray();
    var size = int.Parse(Arg("people", "5")); var random = new Random(3); var late = int.Parse(Arg("late", "15")); var told = double.Parse(Arg("told", "45")); var total = new long[2, 4]; long ticks = 0, frames = 0; var turns = new int[2]; var clean = new int[2]; var strangers = 0; List<int> waits = [], allWaits = [], naming = [], allNaming = []; int renamed = 0, allRenamed = 0, unnamed = 0; allWaits.Add(0); allNaming.Add(0);
    for (var g = 0; g + size <= all.Length; g += size)
    {
        var voices = all[g..(g + size)]; var at = new int[size]; var plan = new List<(int Who, int From, int To)>(); var pcm = new List<short>(); var owner = new List<sbyte>();
        while (pcm.Count < 16000 * 110)
        {
            var w = random.Next(size); var length = (int)(16000 * (.7 + random.NextDouble() * random.NextDouble() * 6)); if (at[w] + length > voices[w].Length) at[w] = 0;
            var gain = .1f / MathF.Sqrt(voices[w].Average(x => x * x) + 1e-9f); var from = pcm.Count;
            for (var i = 0; i < length; i++) { pcm.Add((short)Math.Clamp(voices[w][at[w] + i] * gain * 14000, -32767, 32767)); owner.Add((sbyte)w); }
            at[w] += length; plan.Add((w, from, pcm.Count)); var pause = (int)(16000 * (random.Next(4) == 0 ? .08 : .3 + random.NextDouble())); for (var i = 0; i < pause; i++) { pcm.Add(0); owner.Add(-1); }
        }
        using var prints = new Talkie.Discord.VoicePrints(Path.Combine(root, "assets", "voiceprint.onnx")); var router = new Talkie.Discord.VoiceRouter(prints);
        // Every delivered block is found again in the original by its content.
        var heard = new Dictionary<long, List<ulong>>(); var owners = new List<ulong>(); var open = new Dictionary<ulong, int>(); var given = new Dictionary<long, List<int>>(); var begun = new Dictionary<int, long>(); long clockNow = 0; var where = new Dictionary<long, long>(); for (var i = 0; i < pcm.Count; i++) if (pcm[i] != 0) pcm[i] += (short)random.Next(-2, 3); var data = pcm.ToArray(); long Hash(ReadOnlySpan<short> b) { long h = 17; foreach (var x in b) h = h * 1000003 + x; return h; }
        for (var i = 0; i + 320 <= data.Length; i += 320) if (data.AsSpan(i, 320).ToArray().Any(x => x != 0)) where[Hash(data.AsSpan(i, 320))] = i / 320;
        ulong shownTo = 0; router.VoiceReceived += (user, b) => { if (args.Contains("--events") && user != shownTo) Console.WriteLine($"  g{g / size} {clockNow * .02:0.00} words to {(user > 9999 ? "slot " + (user & 3) : user)}"); shownTo = user; if (where.TryGetValue(Hash(b), out var f)) { if (!given.TryGetValue(f, out var l)) given[f] = l = []; if (!open.TryGetValue(user, out var k)) { k = open[user] = owners.Count; owners.Add(user); } l.Add(k); waits.Add((int)(clockNow - f) * 20); } }; router.Named += (slot, user) => { if (args.Contains("--events")) Console.WriteLine($"  g{g / size} {clockNow * .02:0.00} slot {slot & 3} -> {user}"); if (user == 0) { open[slot] = owners.Count; begun[owners.Count] = clockNow; owners.Add(slot); } else { if (Talkie.Discord.VoiceRouter.IsSlot(owners[open[slot]])) naming.Add((int)(clockNow - begun[open[slot]]) * 20); else renamed++; owners[open[slot]] = user; } }; router.StrangerHeard += _ => strangers++;
        for (var i = 0; i < size; i++) router.Place((ulong)(1000 + i)); router.Live = true; var split = (int)(told * 16000 / 320) * 320;
        for (var i = 0; i + 320 <= data.Length; i += 320)
        {
            if (i == split) router.Live = false;
            if (i < split) for (var w = 0; w < size; w++) { var t = i - late * 320; router.Speaking((ulong)(1000 + w), t >= 0 && (owner[t] == w || Enumerable.Range(1, 10).Any(b => t - b * 320 >= 0 && owner[t - b * 320] == w))); }
            clockNow = i / 320; if (i == split) { if (args.Contains("--show")) for (var x = 0; x < size; x++) { var own = data.AsSpan(0, split).ToArray().Where((_, q) => owner[q] == x).ToArray(); var clip = own.Length > 32000 ? prints.Print(own.AsSpan(own.Length - 32000)) : null; Console.WriteLine($"  group {g / size} person {x}: known {prints.Knows((ulong)(1000 + x))}, own clip against " + string.Join(" ", Enumerable.Range(0, size).Select(y => clip == null ? "-" : prints.Score((ulong)(1000 + y), clip).ToString("0.00")))); } waits.Clear(); naming.Clear(); renamed = 0; } var t0 = Stopwatch.GetTimestamp(); router.Push(data.AsSpan(i, 320)); ticks += Stopwatch.GetTimestamp() - t0; frames++;
        }
        foreach (var (f, l) in given) heard[f] = [.. l.Select(k => owners[k])]; allWaits.AddRange(waits); allNaming.AddRange(naming); allRenamed += renamed; unnamed += owners.Count(Talkie.Discord.VoiceRouter.IsSlot); waits.Clear(); naming.Clear();
        foreach (var (h, f) in where) { var mode = f * 320 < split ? 0 : 1; var truth = owner[(int)f * 320 + 160]; if (truth < 0) continue; total[mode, 0]++; if (!heard.TryGetValue(f, out var got)) total[mode, 1]++; else if (got.Contains((ulong)(1000 + truth))) total[mode, 2]++; else total[mode, 3]++; }
        foreach (var (w, a, b) in plan) { var mode = a < split ? 0 : 1; if (mode == 0 && b > split) continue; var fs = Enumerable.Range(a / 320 + 1, Math.Max(1, (b - a) / 320 - 2)).Where(f => heard.ContainsKey(f)).ToList(); turns[mode]++; if (fs.Count > 0 && fs.Count(f => heard[f].Contains((ulong)(1000 + w))) > .8 * fs.Count) clean[mode]++; else if (args.Contains("--show") && mode == 1) { var gap = plan.FindIndex(x => x.From == a) is > 0 and var ix ? (a - plan[ix - 1].To) / 16 : -1; var spoken = plan.Where(x => x.Who == w && x.To < split).Sum(x => x.To - x.From) / 16000.0; Console.WriteLine($"g{g / size} {a / 16000.0:0.0}s person {w} {(b - a) / 16000.0:0.0}s long, {gap} ms after the last, heard {spoken:0.0}s before; delivered {fs.Count}/{(b - a) / 320}, to {string.Join(" ", fs.SelectMany(f => heard[f]).GroupBy(u => u).Select(q => (q.Key >= 1000 ? (q.Key - 1000).ToString() : "?") + "x" + q.Count()))}"); } }
    }
    for (var m = 0; m < 2; m++) Console.WriteLine($"# {(m == 0 ? "signs from Discord" : "by voice alone    ")}: right person {100.0 * total[m, 2] / total[m, 0]:0.0} %, wrong {100.0 * total[m, 3] / total[m, 0]:0.0} %, not delivered {100.0 * total[m, 1] / total[m, 0]:0.0} %; whole turns right {clean[m]}/{turns[m]}");
    allWaits.Sort(); allNaming.Sort(); Console.WriteLine($"# by voice: words wait {allWaits.Average():0} ms on average, 95 % under {allWaits[(int)(allWaits.Count * .95)]} ms; name after {allNaming[allNaming.Count / 2]} ms (median), 90 % under {allNaming[(int)(allNaming.Count * .9)]} ms; corrected {allRenamed} of {allNaming.Count}, never named {unnamed}");
    Console.WriteLine($"# strangers {strangers}; cost {100.0 * ticks / Stopwatch.Frequency / (frames * .02):0.00} % of one core");
}

// Several real voices at the same time, placed left and right like in a call, taken apart again by the real splitter.
void Split()
{
    var people = int.Parse(Arg("people", "2")); var late = int.Parse(Arg("late", "60")) * 16;
    var files = Directory.GetFiles(args[1], "*.wav", SearchOption.AllDirectories).Order().ToArray();
    double[] places = [0, 1, -1, .5, -.5, .75, -.75]; double total = 0, raw = 0; var n = 0; long ticks = 0; double seconds = 0;
    for (var g = 0; g + people <= files.Length; g += people)
    {
        var voices = files[g..(g + people)].Select(Wav.Read).ToArray();
        foreach (var x in voices) { var loud = .01f * x.Max(); var gain = .12f / MathF.Sqrt(x.Where(v => Math.Abs(v) > loud).Average(v => v * v)); for (var i = 0; i < x.Length; i++) x[i] *= gain; } // Discord evens out loudness too
        // one after the other for a moment, then all together
        var offset = Enumerable.Range(0, people).Select(i => i * 16000).ToArray();
        var length = Enumerable.Range(0, people).Max(i => offset[i] + voices[i].Length) + 8000;
        var gains = Enumerable.Range(0, people).Select(i => Talkie.Discord.DiscordLink.Pan(i)).ToArray();
        var stereo = new short[length * 2];
        for (var t = 0; t < length; t++)
        {
            double l = 0, r = 0;
            for (var i = 0; i < people; i++) if (t - offset[i] is >= 0 and var k && k < voices[i].Length) { l += voices[i][k] * gains[i].Left; r += voices[i][k] * gains[i].Right; }
            stereo[2 * t] = (short)Math.Clamp(l * 16000, -32768, 32767); stereo[2 * t + 1] = (short)Math.Clamp(r * 16000, -32768, 32767);
        }
        var got = Enumerable.Range(0, people).Select(_ => new float[length + 16000]).ToArray(); var at = 0; var fed = new int[people]; var starts = new int[people];
        var outs = Enumerable.Range(0, people).Select(_ => new List<float>()).ToArray();
        var splitter = new Talkie.Discord.VoiceSplitter((user, pcm) => { foreach (var v in pcm) outs[(int)user].Add(v / 32768f); });
        for (var i = 0; i < people; i++) splitter.Place((ulong)i, gains[i].Left, gains[i].Right);
        for (; at < length; at += 160)
        {
            for (var i = 0; i < people; i++) { splitter.Speaking((ulong)i, at >= offset[i] + late && at < offset[i] + voices[i].Length + late); }
            var t0 = Stopwatch.GetTimestamp(); splitter.Push(stereo.AsSpan(at * 2, Math.Min(320, stereo.Length - at * 2))); ticks += Stopwatch.GetTimestamp() - t0;
        }
        seconds += length / 16000.0;
        for (var i = 0; i < people; i++)
        {
            var (sdr, shift) = Wav.Distortion(voices[i], [.. outs[i]]);
            var mix = new float[voices[i].Length]; for (var k = 0; k < mix.Length; k++) mix[k] = (stereo[2 * (k + offset[i])] + stereo[2 * (k + offset[i]) + 1]) / 65536f;
            var before = Wav.Distortion(voices[i], mix).Sdr; total += sdr; raw += before; n++;
            if (args.Contains("--show")) Console.WriteLine($"{Path.GetFileNameWithoutExtension(files[g + i])}: {before:0.0} dB -> {sdr:0.0} dB (shift {shift})");
            if (Arg("out", "") is { Length: > 0 } o) { Directory.CreateDirectory(Path.Combine(o, "split")); Directory.CreateDirectory(Path.Combine(o, "mixed")); Wav.Write(Path.Combine(o, "split", Path.GetFileName(files[g + i])), [.. outs[i]], 16000); Wav.Write(Path.Combine(o, "mixed", Path.GetFileName(files[g + i])), mix, 16000); }
        }
    }
    Console.WriteLine($"# {people} at once: voice against the rest {raw / n:0.0} dB before, {total / n:0.0} dB after; cost {ticks * 100.0 / Stopwatch.Frequency / seconds:0.00} % of one core");
}

// Plays recordings like any other program would, so that the application can be tested on real captured audio.
void Play()
{
    var parts = Directory.GetFiles(args[1], "*.wav", SearchOption.AllDirectories).Select(Wav.Read).ToArray();
    var mix = new float[parts.Max(p => p.Length)];
    foreach (var p in parts) for (var i = 0; i < p.Length; i++) mix[i] += p[i];
    var gain = float.Parse(Arg("volume", "0.1"), System.Globalization.CultureInfo.InvariantCulture);
    var take = Math.Min(mix.Length, (int)(double.Parse(Arg("seconds", "60")) * 16000));
    using var player = new Talkie.Audio.SpeechPlayer(Talkie.Audio.AudioDevices.Outputs().FirstOrDefault(d => d.Name.Contains(Arg("device", "\0")))?.Id) { Volume = gain };
    player.Failed += Console.WriteLine;
    player.Play([.. mix.Take(take).Select(x => (short)(Math.Clamp(x, -1, 1) * 32767))], 16000);
    Thread.Sleep(take / 16 + 500);
}

// Every folder becomes one speaker; its clips are played in real time with pauses, all speakers at once.
void Sim()
{
    var process = Process.GetCurrentProcess();
    var t0 = Stopwatch.GetTimestamp();
    var settings = Settings(args.Contains("--speak"));
    Console.WriteLine($"# {settings.Level}: {settings.Pace}, listen {settings.ListenThreads}, check {settings.CheckThreads}, translate {settings.TranslatorThreads}, strong {settings.Strong}, card {settings.Card}, polish {settings.QualityGpu}");
    using var engine = new EngineCore(settings, (done, total) => { process.Refresh(); Console.WriteLine($"# {Stopwatch.GetElapsedTime(t0).TotalMilliseconds,6:0} ms {done}/{total} (private {process.PrivateMemorySize64 >> 20} MB, working {process.WorkingSet64 >> 20} MB)"); });
    if (args.Contains("--crowded") || args.Contains("--hurry")) FullSpeed.Ask(args.Contains("--hurry"));
    Console.WriteLine($"# ready {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms: {engine.Report}");
    engine.Joined += () => Console.WriteLine($"# joined {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms: {engine.Report}");
    engine.Complete();
    // With --late the speakers do not wait for the helpers either.
    if (!args.Contains("--late")) for (var i = 0; i < 400 && (settings.Card && !engine.Report.Card || settings.QualityGpu >= 0 && !engine.Report.Polish || settings.CheckThreads > 0 && settings.Expected.Contains("tr") && !engine.Report.TurkishCheck); i++) Thread.Sleep(100);
    var cpuMark = process.TotalProcessorTime; var sync = new object(); var latency = new Dictionary<CaptionStage, List<int>>(); long start = Stopwatch.GetTimestamp(); var updates = 0;
    double load = 0, loads = 0, backlog = 0;
    engine.Fault += (trouble, detail) => Console.WriteLine($"FAULT {trouble} {detail}");
    if (args.Contains("--stats")) engine.StatsReady += s => { process.Refresh(); Console.WriteLine($"{Stopwatch.GetElapsedTime(start).TotalSeconds,6:0.0} stats asr {s.AsrLoad * 100:0} % backlog {s.BacklogMs:0} ms mt {s.TranslateMs:0} polish {s.PolishMs:0} cpu {(process.TotalProcessorTime - cpuMark).TotalMilliseconds / 10:0} % of core"); cpuMark = process.TotalProcessorTime; };
    engine.StatsReady += s => { load += s.AsrLoad; loads++; backlog = Math.Max(backlog, s.BacklogMs); };
    engine.SpeechReady += (t, id, pcm, rate) => Console.WriteLine($"  speech track {t} #{id} {pcm.Length / (double)rate:0.0} s");
    engine.CaptionReady += c =>
    {
        lock (sync)
        {
            updates++;
            if (c.Translation.Length > 0) { if (!latency.TryGetValue(c.Stage, out var l)) latency[c.Stage] = l = []; l.Add(c.LatencyMs); }
            if (c.Stage != CaptionStage.Live || args.Contains("--show"))
                Console.WriteLine($"{Stopwatch.GetElapsedTime(start).TotalSeconds,6:0.00} [{c.Track}] #{c.Id} {c.Language} {c.Stage,-8} {c.Source}  =>  {(c.Stage == CaptionStage.Live ? c.Translation[..c.Stable] + "|" + c.Translation[c.Stable..] : c.Translation)} ({c.LatencyMs})");
        }
    };
    var dirs = args.Skip(1).TakeWhile(a => !a.StartsWith("--")).ToArray();
    var take = int.Parse(Arg("take", "3")); var target = Arg("target", "tr"); var lang = Arg("lang", "");
    var cpu = process.TotalProcessorTime; start = Stopwatch.GetTimestamp();
    var feeders = dirs.Select((dir, i) => Task.Run(async () =>
    {
        engine.OpenTrack(i, new TrackSettings(Path.GetFileName(dir), lang.Length > 0 ? lang : null, target, args.Contains("--speak")));
        var audio = new List<float>();
        foreach (var f in Directory.GetFiles(dir, "*.wav").Order().Skip(int.Parse(Arg("skip", "0"))).Take(take)) { audio.AddRange(Wav.Read(f)); audio.AddRange(new float[16000 * 9 / 10]); }
        for (var k = 0; k < audio.Count; k += 320)
        {
            engine.Push(i, [.. audio.GetRange(k, Math.Min(320, audio.Count - k))]);
            var due = (k + 320) / 16.0 - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (due > 1) await Task.Delay((int)due);
        }
    })).ToArray();
    Task.WaitAll(feeders);
    var seconds = Stopwatch.GetElapsedTime(start).TotalSeconds; process.Refresh();
    var used = (process.TotalProcessorTime - cpu).TotalSeconds / seconds / Environment.ProcessorCount * 100;
    Thread.Sleep(1500);
    Threads();
    foreach (var (stage, l) in latency) { l.Sort(); Console.WriteLine($"# {stage}: n {l.Count}, latency p50 {l[l.Count / 2]} p95 {l[(int)(l.Count * .95)]} ms"); }
    Console.WriteLine($"# {seconds:0} s, {updates} updates, CPU {used:0.0} % of machine, ASR load {load / Math.Max(1, loads) * 100:0} %, max backlog {backlog:0} ms, RAM {process.PrivateMemorySize64 >> 20} MB / working {process.WorkingSet64 >> 20} MB");
}

static string FindRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !Directory.Exists(Path.Combine(d.FullName, "native"))) d = d.Parent;
    return d?.FullName ?? Environment.CurrentDirectory;
}

static partial class ThreadStart
{
    [System.Runtime.InteropServices.LibraryImport("kernel32")] private static partial nint OpenThread(uint access, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool inherit, int id);
    [System.Runtime.InteropServices.LibraryImport("kernel32")] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [System.Runtime.InteropServices.LibraryImport("ntdll")] private static partial int NtQueryInformationThread(nint thread, int kind, out nint value, int size, nint length);

    /// <summary>Address at which a thread of this process began.</summary>
    public static nint Of(int id)
    {
        var h = OpenThread(0x40, false, id);
        if (h == 0) return 0;
        var ok = NtQueryInformationThread(h, 9, out var address, nint.Size, 0) >= 0;
        CloseHandle(h);
        return ok ? address : 0;
    }
}
