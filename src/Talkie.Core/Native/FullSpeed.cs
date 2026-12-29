using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>
/// Windows takes a program without a window for something unimportant and crowds its threads onto as few processor cores
/// as possible. For somebody who waits for a translation that is half as fast again.
/// </summary>
public static unsafe partial class FullSpeed
{
    [StructLayout(LayoutKind.Sequential)]
    struct Throttling { public uint Version, Control, State; }
    [LibraryImport("kernel32")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32")] private static partial int SetProcessInformation(nint process, int kind, void* information, uint size);

    /// <summary>Tells Windows that this program is not to be slowed down, or leaves the decision to it.</summary>
    public static void Ask(bool wanted)
    {
        const int PowerThrottling = 4;
        const uint ExecutionSpeed = 1;
        var t = new Throttling { Version = 1, Control = wanted ? ExecutionSpeed : 0 };
        _ = SetProcessInformation(GetCurrentProcess(), PowerThrottling, &t, (uint)sizeof(Throttling));
    }
}
