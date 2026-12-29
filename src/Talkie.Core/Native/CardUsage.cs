using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>
/// How much memory of the graphics card all programs together use. Windows counts that for the cards of every maker,
/// while Vulkan only tells what this program may still ask for, even when that would push a game's pictures out.
/// </summary>
sealed unsafe partial class CardUsage : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Item { public char* Name; public uint Status; public long Value; }

    const uint Large = 0x400, MoreData = 0x800007D2;
    [LibraryImport("pdh")] private static partial uint PdhOpenQueryW(nint source, nint user, out nint query);
    [LibraryImport("pdh", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh")] private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, uint* size, uint* count, Item* items);
    [LibraryImport("pdh")] private static partial uint PdhCloseQuery(nint query);

    nint _query;
    readonly nint _counter;

    public CardUsage()
    {
        if (PdhOpenQueryW(0, 0, out _query) != 0) _query = 0;
        else if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _counter) != 0) _counter = 0;
    }

    /// <summary>Bytes in use on the fullest card, or -1 if Windows does not know.</summary>
    public long Read()
    {
        if (_counter == 0 || PdhCollectQueryData(_query) != 0) return -1;
        uint size = 0, count = 0;
        if (PdhGetFormattedCounterArrayW(_counter, Large, &size, &count, null) != MoreData) return -1;
        var buffer = new byte[size];
        fixed (byte* b = buffer)
        {
            var items = (Item*)b;
            if (PdhGetFormattedCounterArrayW(_counter, Large, &size, &count, items) != 0) return -1;
            var most = -1L;
            for (var i = 0; i < count; i++) if (items[i].Status <= 1) most = Math.Max(most, items[i].Value);
            return most;
        }
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }
}
