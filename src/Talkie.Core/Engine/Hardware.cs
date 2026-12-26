using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using Talkie.Native;

namespace Talkie.Engine;

public enum DeviceChoice { Auto, Gpu, Cpu }
public enum PolishChoice { Auto, On, Off }

/// <summary>Turns "whatever this computer has" into concrete engine settings.</summary>
public static unsafe partial class Hardware
{
    const long GB = 1L << 30;

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended; }
    [LibraryImport("kernel32")] private static partial int GlobalMemoryStatusEx(MemoryStatus* s);

    public static (long Total, long Available) Memory()
    {
        MemoryStatus s;
        s.Length = (uint)sizeof(MemoryStatus);
        return GlobalMemoryStatusEx(&s) != 0 ? ((long)s.Total, (long)s.Available) : (8 * GB, 4 * GB);
    }

    /// <summary>Whether the sentence polisher is worth its download here. Asked before any native library is loaded.</summary>
    public static bool FitsPolish()
    {
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var name in adapters?.GetSubKeyNames() ?? [])
            try
            {
                using var adapter = adapters!.OpenSubKey(name);
                if (adapter?.GetValue("HardwareInformation.qwMemorySize") is long bytes && bytes > PolishMemory) return true;
            }
            catch (System.Security.SecurityException) { }
        return false;
    }

    const long PolishMemory = 11 * GB / 2;

    public static EngineSettings Choose(EngineSettings s)
    {
        if (!Avx2.IsSupported) throw new PlatformNotSupportedException("Bu işlemci AVX2 komutlarını desteklemiyor (2013'ten eski). Talkie bu bilgisayarda çalışamaz.");
        NativeRuntime.Initialize(Path.Combine(s.Root, "native"), s.Device != DeviceChoice.Cpu);
        List<GpuDevice> gpus = s.Device == DeviceChoice.Cpu || NativeRuntime.LoadedFlavor != "vulkan" ? [] : GpuInfo.List();
        return Choose(s, gpus, Environment.ProcessorCount);
    }

    internal static EngineSettings Choose(EngineSettings s, IReadOnlyList<GpuDevice> gpus, int threads)
    {
        // An integrated GPU shares its memory bandwidth with the game, so the CPU is the better default there.
        var best = gpus.Where(g => g.Discrete || s.Device == DeviceChoice.Gpu).OrderByDescending(g => g.Discrete).ThenByDescending(g => g.FreeBytes).FirstOrDefault();
        var asr = best != null && (s.Device == DeviceChoice.Gpu || best.FreeBytes > 3 * GB / 2) ? best.Index : -1;
        var polish = -1;
        if (best is { Discrete: true } && s.Polish != PolishChoice.Off)
        {
            // The rewriter needs about 2 GB next to the recogniser; a game must still have room.
            var needed = s.Polish == PolishChoice.On ? 5 * GB / 2 : 7 * GB / 2;
            if (best.FreeBytes >= needed && (s.Polish == PolishChoice.On || best.TotalBytes > PolishMemory)) polish = best.Index;
        }
        return s with
        {
            AsrGpu = asr,
            QualityGpu = polish,
            RightContext = asr < 0 && threads <= 4 ? 6 : 3,
            Listeners = threads <= 2 ? 1 : threads < 8 ? 2 : 3,
            TranslatorThreads = threads <= 4 ? 1 : 2,
        };
    }
}
