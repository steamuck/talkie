using System.Diagnostics;
using Talkie.Voices;

namespace Talkie.Tests;

public class ApartTests
{
    static string Assets
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root.FullName, "assets", "voices.bin"))) root = root.Parent!;
            return Path.Combine(root.FullName, "assets");
        }
    }

    /// <summary>Takes nothing apart, but takes its time.</summary>
    sealed class Slow : ISplitter
    {
        public volatile int Pause, Looks;
        public bool Few { get; set; }
        public void Run(ReadOnlySpan<float> mix, Guide one, Guide two, Span<float> a, Span<float> b, int known) { Looks++; Thread.Sleep(Pause); }
        public void Dispose() { }
    }

    static bool Soon(Func<bool> what, int seconds = 10)
    {
        var t = Stopwatch.StartNew();
        while (!what()) { if (t.Elapsed.TotalSeconds > seconds) return false; Thread.Sleep(5); }
        return true;
    }

    /// <summary>At the start everything else is being loaded as well. That says nothing about the computer.</summary>
    [Fact]
    public void A_computer_that_is_only_busy_at_the_start_gets_another_try_soon()
    {
        if (!Splitter.Works) return;
        var splitter = new Slow { Pause = 900 };
        using var apart = new Apart(Assets, splitter, 100);
        var news = 0;
        apart.Changed += () => news++;
        apart.Use(new(1, 28));
        Assert.True(Soon(() => splitter.Looks == 3));
        splitter.Pause = 5;
        Assert.False(apart.Ready);
        Assert.True(Soon(() => apart.Ready));
        // Nobody was told that it is too slow.
        Assert.False(apart.TooSlow);
        Assert.Equal(1, news);
        Assert.False(apart.Few);
        apart.Use(null);
        Assert.False(apart.Ready);
    }
}
