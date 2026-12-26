using Talkie.Audio;

namespace Talkie.Bench;

/// <summary>
/// A room with loudspeakers and a microphone: echo OTHERS MINE --echo -10 --delay 60 --pattern turns|over|alone [--out FOLDER]
/// "echo" is how loud the others arrive at the microphone compared to the user; "none" means headphones.
/// </summary>
static class Echo
{
    public static void Run(string others, string mine, Func<string, string, string> arg)
    {
        const int Rate = 16000, Block = 320;
        var skip = int.Parse(arg("skip", "0")); var dice = new Random(5 + skip); var pattern = arg("pattern", "turns"); var level = arg("echo", "-10"); var delay = int.Parse(arg("delay", "60")) * 16;
        var theirs = new List<float>(); var own = new List<float>();
        foreach (var (a, b) in Directory.GetFiles(others, "*.wav").Order().Skip(skip).Take(14).Zip(Directory.GetFiles(mine, "*.wav").Order().Skip(skip * 2 + 3).Take(14)))
        {
            var (x, y) = (Loud(Wav.Read(a), .08), Loud(Wav.Read(b), .08));
            theirs.AddRange(x); own.AddRange(new float[x.Length]);
            if (pattern == "over") { for (var i = 0; i < y.Length && i < x.Length * 6 / 10; i++) own[own.Count - x.Length * 6 / 10 + i] = y[i]; }
            else if (pattern != "alone") { own.AddRange(y); theirs.AddRange(new float[y.Length]); }
            var pause = new float[dice.Next(4000, 12000)]; theirs.AddRange(pause); own.AddRange(pause);
        }
        // The room: the direct way and a dying tail of reflections, through a loudspeaker without bass.
        var echo = new float[theirs.Count];
        if (level != "none")
        {
            var response = Enumerable.Range(0, 4800).Select(i => (float)((i == 0 ? 1 : 0) + .12 * (dice.NextDouble() * 2 - 1) * Math.Exp(-i / 1100.0))).ToArray();
            var dull = 0f; var source = theirs.Select(v => { dull += .12f * (v - dull); return v - dull; }).ToArray();
            Parallel.For(0, echo.Length, t => { var s = 0f; for (var k = 0; k < response.Length && t - delay - k >= 0; k++) s += source[t - delay - k] * response[k]; echo[t] = s; });
            var scale = (float)(.08 * Math.Pow(10, double.Parse(level) / 20) / Math.Sqrt(echo.Where((_, i) => Math.Abs(theirs[i]) > .01f).Average(v => v * v)));
            for (var i = 0; i < echo.Length; i++) echo[i] *= scale;
        }
        var clock = 0.0; var gate = new EchoGate(() => clock); var passed = new List<short>(); var active = 0;
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var t = 0; t + Block <= theirs.Count; t += Block)
        {
            clock = (t + Block) / (double)Rate + dice.NextDouble() * .012;
            // Loopback is silent while nothing plays.
            var play = Enumerable.Range(t, Block).Select(i => (short)(theirs[i] * 32767)).ToArray();
            if (play.Any(v => v != 0)) gate.Played(play);
            gate.Heard(Enumerable.Range(t, Block).Select(i => (short)Math.Clamp((own[i] + echo[i] + .0006 * (dice.NextDouble() * 2 - 1)) * 32767, -32768, 32767)).ToArray(), p => passed.AddRange(p));
            if (gate.Active) active++;
        }
        var cost = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalSeconds / (theirs.Count / (double)Rate) * 100;
        // Blocks held back come out later; the total length tells by how much at the end only, so silence is matched by content.
        int leaked = 0, foreign = 0, kept = 0, said = 0, firstLeak = 0;
        for (var t = 0; t + Block <= passed.Count; t += Block)
        {
            double o = 0, e = 0; for (var i = t; i < t + Block; i++) { o += own[i] * own[i]; e += echo[i] * echo[i]; }
            var through = false; for (var i = t; i < t + Block && !through; i++) through = passed[i] != 0;
            if (o / Block > 1e-5) { said++; if (through) kept++; }
            else if (e / Block > 1e-6) { foreign++; if (through) { leaked++; if (t < 10 * Rate) firstLeak++; } }
        }
        Console.WriteLine($"# echo {level,4} dB, delay {delay / 16,3} ms, {pattern,5}: own speech kept {100.0 * kept / Math.Max(1, said),5:0.0} %, others let through {100.0 * leaked / Math.Max(1, foreign),5:0.0} % ({leaked * .02:0.0} of {foreign * .02:0} s), taken for echo {100.0 * active * Block / theirs.Count:0} % of the time, {cost:0.00} % of a core");
        if (arg("out", "") is { Length: > 0 } folder) { Directory.CreateDirectory(folder); Wav.Write(Path.Combine(folder, "passed.wav"), [.. passed.Select(v => v / 32768f)], Rate); Wav.Write(Path.Combine(folder, "microphone.wav"), [.. own.Zip(echo, (a, b) => a + b)], Rate); }

        static float[] Loud(float[] x, double level) { var g = (float)(level / Math.Sqrt(x.Where(v => Math.Abs(v) > .005f).DefaultIfEmpty(1).Average(v => v * v))); return [.. x.Select(v => Math.Clamp(v * g, -1, 1))]; }
    }
}
