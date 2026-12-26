namespace Talkie.Bench;

static class Wav
{
    public static float[] Read(string path)
    {
        var b = File.ReadAllBytes(path);
        int bits = 16, format = 1;
        for (var i = 12; i + 8 <= b.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, i, 4);
            var n = (int)Math.Min(BitConverter.ToUInt32(b, i + 4), b.Length - i - 8);
            if (id == "fmt ") { format = BitConverter.ToUInt16(b, i + 8); bits = BitConverter.ToUInt16(b, i + 22); }
            if (id == "data")
            {
                var x = new float[n / (bits / 8)];
                for (var k = 0; k < x.Length; k++) x[k] = bits == 32 ? BitConverter.ToSingle(b, i + 8 + 4 * k) : BitConverter.ToInt16(b, i + 8 + 2 * k) / 32768f;
                return x;
            }
            i += 8 + n + (n & 1);
        }
        throw new InvalidDataException(path);
    }

    public static void Write(string path, float[] pcm, int rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + pcm.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(pcm.Length * 2);
        foreach (var x in pcm) w.Write((short)(Math.Clamp(x, -1, 1) * 32767));
    }

    public static float[] Downsample(float[] x, int from, int to)
    {
        var ratio = (double)from / to; var half = (int)(16 * ratio); var y = new float[(int)(x.Length / ratio)];
        for (var i = 0; i < y.Length; i++)
        {
            double centre = i * ratio, sum = 0, weight = 0;
            for (var k = Math.Max(0, (int)centre - half); k <= Math.Min(x.Length - 1, (int)centre + half); k++)
            {
                double d = k - centre, t = d / ratio * .95, w = (Math.Abs(t) < 1e-9 ? 1 : Math.Sin(Math.PI * t) / (Math.PI * t)) * (.5 + .5 * Math.Cos(Math.PI * d / (half + 1)));
                sum += x[k] * w; weight += w;
            }
            y[i] = (float)(sum / weight);
        }
        return y;
    }

    /// <summary>Scale-invariant signal-to-distortion ratio at the best alignment.</summary>
    public static (double Sdr, int Shift) Distortion(float[] clean, float[] heard)
    {
        double best = double.MinValue; var at = 0; var n = Math.Min(clean.Length, 16000 * 8);
        double Score(int shift, int step)
        {
            double xy = 0, xx = 0, yy = 0;
            for (var i = 0; i < n; i += step) { var j = i + shift; var y = j >= 0 && j < heard.Length ? heard[j] : 0; xy += clean[i] * y; xx += clean[i] * clean[i]; yy += y * y; }
            var target = xy * xy / Math.Max(1e-12, xx); return 10 * Math.Log10(target / Math.Max(1e-12, yy - target) + 1e-9);
        }
        for (var s = -1000; s <= 9000; s += 2) if (Score(s, 9) is var v && v > best) (best, at) = (v, s);
        best = double.MinValue; var middle = at;
        for (var s = middle - 3; s <= middle + 3; s++) if (Score(s, 1) is var v && v > best) (best, at) = (v, s);
        return (best, at);
    }
}
