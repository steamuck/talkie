using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using Talkie.Native;
using Talkie.Voices;

namespace Talkie.Engine;

/// <summary>Turns "whatever this computer has" into concrete engine settings.</summary>
public static unsafe partial class Hardware
{
    const long GB = 1L << 30;

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended; }
    [LibraryImport("kernel32")] private static partial int GlobalMemoryStatusEx(MemoryStatus* s);

    static long Memory()
    {
        MemoryStatus s;
        s.Length = (uint)sizeof(MemoryStatus);
        return GlobalMemoryStatusEx(&s) != 0 ? (long)s.Total : 8 * GB;
    }

    /// <summary>Memory of the biggest graphics card, asked before any native library is loaded.</summary>
    public static long CardMemory()
    {
        var most = 0L;
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var name in adapters?.GetSubKeyNames() ?? [])
            try
            {
                using var adapter = adapters!.OpenSubKey(name);
                if (adapter?.GetValue("HardwareInformation.qwMemorySize") is long bytes) most = Math.Max(most, bytes);
            }
            catch (System.Security.SecurityException) { }
        return most;
    }

    /// <summary>What "automatic" means on this computer.</summary>
    public static PowerLevel Suggest() => Suggest(Environment.ProcessorCount, Memory(), CardMemory());

    internal static PowerLevel Suggest(int threads, long memory, long card) =>
        threads <= 4 || memory < 15 * GB / 2 ? PowerLevel.Light :
        threads < 12 || memory < 15 * GB ? PowerLevel.Balanced :
        threads >= 16 && memory > 30 * GB && card > 9 * GB ? PowerLevel.Max : PowerLevel.High;

    /// <summary>What the helpers take on the graphics card, measured.</summary>
    internal const long CardEarMemory = 16 * GB / 10, PolishMemory = 17 * GB / 10;

    /// <summary>Whether a card of this size carries the second listener, or the rewriting as well.</summary>
    public static bool FitsCard(PowerLevel level, Extra graphics, long card) => graphics != Extra.Off && (level >= PowerLevel.High || graphics == Extra.On) && card > 7 * GB / 2;
    public static bool FitsPolish(PowerLevel level, Extra graphics, Extra polish, long card) => polish switch
    {
        Extra.Off => false,
        Extra.On => graphics != Extra.Off && card > PolishMemory,
        _ => FitsCard(level, graphics, card) && card > 11 * GB / 2,
    };

    /// <summary>How the voices of people who talk at the same time are taken apart.</summary>
    public static Apart.Plan Separation(PowerLevel level, bool always = false)
    {
        int Threads(int wanted) => Math.Clamp(wanted, 1, Math.Max(1, Environment.ProcessorCount / 2));
        return (level == PowerLevel.Auto ? Suggest() : level) switch
        {
            PowerLevel.Light => new(1, 36, always, true),
            PowerLevel.Balanced => new(Threads(2), 28, always),
            PowerLevel.High => new(Threads(3), 24, always),
            _ => new(Threads(4), 20, always),
        };
    }

    public static EngineSettings Choose(EngineSettings s)
    {
        if (!Avx2.IsSupported || !Fma.IsSupported) throw new EngineException(Trouble.TooOldProcessor);
        NativeRuntime.Initialize(Path.Combine(s.Root, "native"), s.Graphics != Extra.Off);
        List<GpuDevice> gpus = NativeRuntime.Graphics ? GpuInfo.List() : [];
        return Choose(s, gpus, Environment.ProcessorCount, Memory());
    }

    internal static EngineSettings Choose(EngineSettings s, IReadOnlyList<GpuDevice> gpus, int threads, long memory)
    {
        // An integrated GPU shares its memory bandwidth with the game, so only real graphics cards help.
        var card = gpus.Where(g => g.Discrete).MaxBy(g => g.TotalBytes);
        var level = s.Level == PowerLevel.Auto ? Suggest(threads, memory, card?.TotalBytes ?? 0) : s.Level;
        // Somebody may ask for more than the processor has; more threads than cores would only slow it down.
        int Threads(int wanted) => Math.Clamp(wanted, 1, Math.Max(1, threads / 2));
        s = level switch
        {
            PowerLevel.Light => s with { Pace = new(1.1f, .6f, 3, 1), ListenThreads = 1, CheckThreads = 1, TranslatorThreads = 1 },
            PowerLevel.Balanced => s with { Pace = new(.9f, .4f, 1.5f, 2), ListenThreads = Threads(2), CheckThreads = Threads(2), TranslatorThreads = Threads(2) },
            PowerLevel.High => s with { Pace = new(.8f, .28f, 1, 3), ListenThreads = Threads(3), CheckThreads = Threads(2), TranslatorThreads = Threads(3), Strong = true },
            _ => s with { Pace = new(.7f, .2f, .5f, 4), ListenThreads = Threads(4), CheckThreads = Threads(4), TranslatorThreads = Threads(4), Strong = true },
        };
        if (threads <= 2) s = s with { Pace = s.Pace with { Listeners = 1 } };
        // Whether there is room right now is seen when they are loaded: a game may come and go.
        return s with
        {
            Level = level,
            Card = card != null && FitsCard(level, s.Graphics, card.TotalBytes) && s.Expected.Any(CardEar.Knows),
            QualityGpu = card != null && FitsPolish(level, s.Graphics, s.Polish, card.TotalBytes) ? card.Index : -1,
            CardMemory = card?.TotalBytes ?? 0,
        };
    }
}
