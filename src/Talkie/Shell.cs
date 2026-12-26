using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Talkie;

static partial class Shell
{
    const int GWL_EXSTYLE = -20;
    const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint w, int i);
    [LibraryImport("user32", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint w, int i, nint v);
    [LibraryImport("user32")] private static partial int SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport("user32", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindow(string? cls, string title);
    [LibraryImport("user32")] private static partial int SetForegroundWindow(nint w);
    [LibraryImport("user32")] private static partial int ShowWindow(nint w, int cmd);
    [LibraryImport("user32")] public static partial int RegisterHotKey(nint w, int id, uint modifiers, uint key);
    [LibraryImport("user32")] public static partial int UnregisterHotKey(nint w, int id);
    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint w, int attribute, in int value, int size);

    /// <summary>Lets clicks fall through to the game, and keeps the overlay out of Alt+Tab.</summary>
    public static void SetClickThrough(Window w, bool on)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == 0) return;
        long style = GetWindowLongPtr(h, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        style = on ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(h, GWL_EXSTYLE, (nint)style);
    }

    /// <summary>Games that raise themselves would otherwise cover the overlay.</summary>
    public static void KeepOnTop(Window w) => SetWindowPos(new WindowInteropHelper(w).Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);

    public static void PaintTitleBar(Window w, int colorRef)
    {
        var h = new WindowInteropHelper(w).Handle;
        DwmSetWindowAttribute(h, 20, 1, 4);
        DwmSetWindowAttribute(h, 35, colorRef, 4);
    }

    public static void ShowRunningInstance()
    {
        var h = FindWindow(null, "Talkie");
        if (h == 0) return;
        ShowWindow(h, 9);
        SetForegroundWindow(h);
    }
}
