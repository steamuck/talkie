using System.Runtime.InteropServices;
using System.Text;

namespace Talkie.Audio;

/// <summary>Process names, paths and ancestry without opening the processes for more than a name query.</summary>
public static unsafe partial class ProcessTree
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size, Usage, Id;
        public nuint HeapId;
        public uint ModuleId, Threads, ParentId;
        public int Priority;
        public uint Flags;
        public fixed char Exe[260];
    }

    [LibraryImport("kernel32")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [LibraryImport("kernel32", EntryPoint = "Process32FirstW")] private static partial int First(nint snapshot, Entry* e);
    [LibraryImport("kernel32", EntryPoint = "Process32NextW")] private static partial int Next(nint snapshot, Entry* e);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint h);
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32", EntryPoint = "QueryFullProcessImageNameW")] private static partial int QueryName(nint process, uint flags, char* name, uint* size);

    public static Dictionary<int, (int Parent, string Exe)> Snapshot()
    {
        var map = new Dictionary<int, (int, string)>();
        var s = CreateToolhelp32Snapshot(2, 0);
        if (s == -1) return map;
        try
        {
            Entry e;
            e.Size = (uint)sizeof(Entry);
            for (var ok = First(s, &e); ok != 0; ok = Next(s, &e)) map[(int)e.Id] = ((int)e.ParentId, new string(e.Exe));
        }
        finally { CloseHandle(s); }
        return map;
    }

    /// <summary>Topmost ancestor running the same program: the process whose tree holds all of its audio.</summary>
    public static int Root(int pid, Dictionary<int, (int Parent, string Exe)> map)
    {
        if (!map.TryGetValue(pid, out var me)) return pid;
        for (var i = 0; i < 16 && map.TryGetValue(me.Parent, out var up) && me.Parent != pid && up.Exe.Equals(me.Exe, StringComparison.OrdinalIgnoreCase); i++) (pid, me) = (me.Parent, up);
        return pid;
    }

    public static string? PathOf(int pid)
    {
        var h = OpenProcess(0x1000, 0, (uint)pid);
        if (h == 0) return null;
        try
        {
            var buffer = stackalloc char[1024];
            uint n = 1024;
            return QueryName(h, 0, buffer, &n) != 0 ? new string(buffer, 0, (int)n) : null;
        }
        finally { CloseHandle(h); }
    }
}
