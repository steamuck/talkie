namespace Talkie.Voices;

/// <summary>Sound to spectral lines and back: windows of 40 ms every 10 ms.</summary>
sealed unsafe class Waves
{
    const int Size = Splitter.Size, Hop = Splitter.Hop, Half = Size / 2, Lines = Half + 1;
    // The window is the same from both ends, so mirrored samples are added and subtracted first and half the work remains.
    static readonly Dense Even = new(Half + 1, Lines, (k, i) => (float)Math.Cos(2 * Math.PI * k * i / Size), null);
    static readonly Dense Odd = new(Half + 1, Lines, (k, i) => (float)-Math.Sin(2 * Math.PI * k * i / Size), null);
    static readonly Dense EvenBack = new(Lines, Half + 1, (i, k) => (float)((k is 0 or Half ? 1.0 : 2.0) / Size * Math.Cos(2 * Math.PI * k * i / Size)), null);
    static readonly Dense OddBack = new(Lines, Half + 1, (i, k) => (float)((k is 0 or Half ? 0.0 : -2.0) / Size * Math.Sin(2 * Math.PI * k * i / Size)), null);
    static readonly float[] Window = [.. Enumerable.Range(0, Size).Select(i => (float)(.5 - .5 * Math.Cos(2 * Math.PI * i / Size)))];
    const int Block = 24;

    /// <summary>For every moment the real parts of all lines, then the imaginary ones. Beyond both ends the sound is mirrored.</summary>
    public void Into(ReadOnlySpan<float> sound, float* picture, int moments, Crew crew)
    {
        var length = sound.Length;
        fixed (float* fix = sound)
        {
            var x = fix;
            crew.Run((moments + Block - 1) / Block, (block, _) =>
            {
                int from = block * Block, rows = Math.Min(Block, moments - from), wide = Even.Width;
                using Room room = new(Block * 2 * (Half + 1) + 2 * Block * wide);
                float* even = room.At, odd = even + Block * (Half + 1), re = odd + Block * (Half + 1), im = re + Block * wide;
                float At(int i)
                {
                    if (i < 0) i = -i;
                    if (i >= length) i = 2 * length - 2 - i;
                    return i < 0 ? 0 : x[i];
                }
                for (var r = 0; r < rows; r++)
                {
                    var start = (from + r) * Hop - Half;
                    float* e = even + r * (Half + 1), o = odd + r * (Half + 1);
                    e[0] = 0; o[0] = 0; o[Half] = 0;
                    e[Half] = At(start + Half) * Window[Half];
                    for (var i = 1; i < Half; i++)
                    {
                        float a = At(start + i) * Window[i], b = At(start + Size - i) * Window[i];
                        e[i] = a + b;
                        o[i] = a - b;
                    }
                }
                Even.Run(even, Half + 1, rows, re, wide);
                Odd.Run(odd, Half + 1, rows, im, wide);
                for (var r = 0; r < rows; r++)
                {
                    var to = picture + (long)(from + r) * 2 * Lines;
                    new Span<float>(re + r * wide, Lines).CopyTo(new(to, Lines));
                    new Span<float>(im + r * wide, Lines).CopyTo(new(to + Lines, Lines));
                }
            });
        }
    }

    public void Back(float* picture, int moments, Span<float> sound, Crew crew)
    {
        var length = sound.Length;
        using Room pieces = new(moments * Size);
        var all = pieces.At;
        crew.Run((moments + Block - 1) / Block, (block, _) =>
        {
            int from = block * Block, rows = Math.Min(Block, moments - from), wide = EvenBack.Width;
            using Room room = new(2 * Block * wide);
            float* even = room.At, odd = even + Block * wide;
            EvenBack.Run(picture + (long)from * 2 * Lines, 2 * Lines, rows, even, wide);
            OddBack.Run(picture + (long)from * 2 * Lines + Lines, 2 * Lines, rows, odd, wide);
            for (var r = 0; r < rows; r++)
            {
                float* to = all + (long)(from + r) * Size, e = even + r * wide, o = odd + r * wide;
                for (var i = 0; i <= Half; i++) to[i] = (e[i] + o[i]) * Window[i];
                for (var i = 1; i < Half; i++) to[Size - i] = (e[i] - o[i]) * Window[i];
            }
        });
        for (var i = 0; i < length; i++)
        {
            // The windows that reach this sample.
            int place = i + Half, last = Math.Min(place / Hop, moments - 1), first = Math.Max(0, (place - Size) / Hop + 1);
            float sum = 0, weight = 0;
            for (var m = first; m <= last; m++)
            {
                var k = place - m * Hop;
                sum += all[(long)m * Size + k];
                weight += Window[k] * Window[k];
            }
            sound[i] = weight > 1e-6f ? sum / weight : 0;
        }
    }
}
