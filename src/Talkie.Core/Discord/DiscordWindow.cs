using System.Runtime.InteropServices;
using System.Text.Json;
using Talkie.Audio;

namespace Talkie.Discord;

/// <param name="Readable">False until Discord has been on screen once: it builds its texts for other programs only then.</param>
/// <param name="Shown">Its window is on screen, at least partly.</param>
/// <param name="People">Everybody in the call but the user. Null when the list is not on screen right now.</param>
/// <param name="Live">Discord is keeping the speaking signs up to date.</param>
/// <param name="Fresh">Even if it is not, they were just brought up to date, so that they are true at this moment.</param>
public sealed record CallView(int ProcessId, bool Readable, string? Room, bool Muted, IReadOnlyList<(string Name, bool Speaking)>? People, bool Live, bool Shown = false, bool Fresh = false);

/// <summary>Reads from the user's open Discord window which call they are in, who else is there and who is speaking.</summary>
public sealed unsafe partial class DiscordWindow : IDisposable
{
    sealed record Marks(string[] Programs, string Panel, string Connection, string Account, string AccountName, string Switch, string Person, string PersonName, string Speaking, string Call, string CallPerson);

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [LibraryImport("user32")] private static partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);
    [LibraryImport("user32")] private static partial int GetWindowThreadProcessId(nint hwnd, int* pid);
    [LibraryImport("user32", EntryPoint = "GetClassNameW")] private static partial int GetClassName(nint hwnd, char* name, int length);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint hwnd);
    [LibraryImport("user32")] private static partial int IsIconic(nint hwnd);
    [LibraryImport("user32")] private static partial int IsWindow(nint hwnd);
    [LibraryImport("user32")] private static partial int GetWindowRect(nint hwnd, Rect* r);
    [LibraryImport("user32")] private static partial nint WindowFromPoint(long point);
    [LibraryImport("user32")] private static partial nint GetAncestor(nint hwnd, int kind);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial int ShowWindowAsync(nint hwnd, int command);
    [LibraryImport("user32")] private static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    readonly Marks _marks;
    readonly UiReader _ui = new();
    readonly int _only;
    nint _hwnd, _unread;
    int _process;
    UiReader.Handle? _window, _panel, _row;
    long _nextPanel, _nextList, _alive, _nextGlance;
    readonly Pulse _pulse = new();
    bool _onScreen;
    string _clock = "", _me = "", _signs = "";
    string? _room;
    bool _muted;
    IReadOnlyList<(string, bool)>? _tiles;

    /// <param name="only">Looks at this process only, for tests.</param>
    public DiscordWindow(string marks, int only = 0)
    {
        _marks = JsonSerializer.Deserialize<Marks>(File.ReadAllText(marks), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        _only = only;
    }

    [UnmanagedCallersOnly]
    static int Collect(nint hwnd, nint state)
    {
        var name = stackalloc char[24];
        if (GetClassName(hwnd, name, 24) == 18 && new ReadOnlySpan<char>(name, 18).SequenceEqual("Chrome_WidgetWin_1")) ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(hwnd);
        return 1;
    }

    /// <summary>Discord's main window also counts while it is minimised to the tray.</summary>
    bool Attach()
    {
        if (_hwnd != 0 && IsWindow(_hwnd) != 0) return true;
        Detach();
        var tree = ProcessTree.Snapshot();
        var windows = new List<nint>();
        var pin = GCHandle.Alloc(windows);
        try { EnumWindows(&Collect, GCHandle.ToIntPtr(pin)); } finally { pin.Free(); }
        var anyProcess = 0;
        _unread = 0;
        foreach (var w in windows)
        {
            int pid;
            GetWindowThreadProcessId(w, &pid);
            if (!tree.TryGetValue(pid, out var p) || (_only != 0 ? ProcessTree.Root(pid, tree) != _only : !_marks.Programs.Contains(p.Exe, StringComparer.OrdinalIgnoreCase))) continue;
            Rect r;
            GetWindowRect(w, &r);
            if (IsWindowVisible(w) == 0 && r.Right - r.Left < 300) continue; // helper windows
            (_unread, anyProcess) = (w, pid);
            if (_ui.Window(w) is not { } window) continue;
            if (_ui.Find(window, _marks.Panel) is not { } panel) { window.Dispose(); continue; }
            (_hwnd, _process, _window, _panel) = (w, ProcessTree.Root(pid, tree), window, panel);
            return true;
        }
        _process = _unread != 0 ? ProcessTree.Root(anyProcess, tree) : 0;
        return false;
    }

    void Detach()
    {
        _window?.Dispose(); _panel?.Dispose(); _row?.Dispose();
        (_window, _panel, _row, _hwnd, _process, _room, _tiles) = (null, null, null, 0, 0, null, null);
    }

    /// <summary>Whether any part of the window is on screen. A covered page stops updating itself.</summary>
    static bool OnScreen(nint hwnd)
    {
        if (IsWindowVisible(hwnd) == 0 || IsIconic(hwnd) != 0) return false;
        Rect r;
        GetWindowRect(hwnd, &r);
        for (var y = 1; y < 8; y++)
            for (var x = 1; x < 12; x++)
            {
                long px = r.Left + (r.Right - r.Left) * x / 12, py = r.Top + (r.Bottom - r.Top) * y / 8;
                if (GetAncestor(WindowFromPoint(px & 0xffffffff | py << 32), 2) == hwnd) return true;
            }
        return false;
    }

    /// <summary>
    /// Shows a Discord that has not been readable yet right behind the window in use, without giving it the keyboard.
    /// A Discord that was closed to the tray is left alone.
    /// </summary>
    public void Raise()
    {
        if (_unread == 0 || IsWindowVisible(_unread) == 0) return;
        if (IsIconic(_unread) != 0) ShowWindowAsync(_unread, 4);
        SetWindowPos(_unread, GetForegroundWindow(), 0, 0, 0, 0, 0x4013); // same place and size, not activated, do not wait
    }

    public CallView Look()
    {
        var now = Environment.TickCount64;
        if (!Attach()) return new(_process, false, null, false, null, false, _unread != 0 && OnScreen(_unread));
        if (now >= _nextPanel)
        {
            _nextPanel = now + 700;
            if (_panel == null || _ui.Read(_panel) is not { } panel || panel.Class.Length == 0)
            {
                _panel?.Dispose();
                _panel = _ui.Find(_window!, _marks.Panel);
                // Settings pages hide the panel for a while; the call goes on.
                if (_panel == null) return new(_process, true, _room, _muted, null, false);
                _nextPanel = now;
            }
            else ReadPanel(panel);
        }
        if (_room == null) { _row?.Dispose(); (_row, _tiles) = (null, null); return new(_process, true, null, _muted, null, false); }

        var row = _row != null ? _ui.Read(_row) : null;
        if (row != null && row.Find(_marks.Person) == null) row = null;
        if (row == null)
        {
            _row?.Dispose();
            _row = null;
            if (now >= _nextList) { _nextList = now + (_tiles == null ? 1500 : 3000); FindList(); }
            return new(_process, true, _room, _muted, _tiles, false);
        }
        var people = new List<(string, bool)>();
        foreach (var p in row.All().Where(n => n.Is(_marks.Person)))
            if (p.Find(_marks.PersonName) is { } name && name.Words is { Length: > 0 } text && text != _me && !people.Exists(x => x.Item1 == text)) people.Add((text, name.Is(_marks.Speaking)));

        // The call's clock proves that the page is alive. It stands still at times, and then the signs prove it.
        var clock = string.Concat(row.All().Where(n => n.Role == "timer").Select(n => n.Words));
        var signs = string.Join('\n', people.Where(p => p.Item2).Select(p => p.Item1));
        var (changed, fresh) = (signs != _signs, signs != _signs || clock != _clock);
        (_clock, _signs) = (clock, signs);
        if (fresh) _alive = now;
        if (now >= _nextGlance) (_onScreen, _nextGlance) = (OnScreen(_hwnd), now + 200);
        // Behind another window the page may be as alive as ever. When it is minimised or in the tray, it never is.
        if (_onScreen || IsIconic(_hwnd) != 0 || IsWindowVisible(_hwnd) == 0) _pulse.Reset(); else if (fresh) _pulse.Beat(now, changed);
        var live = _onScreen ? clock.Length == 0 || now - _alive < 2600 : _pulse.Quick && now - _alive < 2600;
        return new(_process, true, _room, _muted, people, live, false, fresh);
    }

    void ReadPanel(UiNode panel)
    {
        var connection = panel.Find(_marks.Connection);
        _room = connection == null ? null : panel.All().FirstOrDefault(n => n.Type == UiNode.Link && n.Name.Length > 0)?.Name ?? "Arama";
        _me = panel.Find(_marks.Account)?.Find(_marks.AccountName)?.Words ?? _me;
        // Microphone or headphones off: either way nobody hears the user.
        _muted = panel.All().Any(n => n.Is(_marks.Switch) && n.On);
    }

    /// <summary>Several calls of a server can be on screen. The user's own has a running clock and the user in it.</summary>
    void FindList()
    {
        UiReader.Handle? mine = null;
        var skip = 0;
        foreach (var person in _ui.FindAll(_window!, _marks.Person))
        {
            if (mine != null || skip-- > 0) { person.Dispose(); continue; } // same call as the one before
            var at = person;
            for (var i = 0; i < 8 && at != null && UiReader.TypeOf(at) != UiNode.ListItem; i++) { var up = _ui.Parent(at); at.Dispose(); at = up; }
            if (at == null) continue;
            if (_ui.Read(at) is not { } row) { at.Dispose(); continue; }
            skip = row.All().Count(n => n.Is(_marks.Person)) - 1;
            if (row.All().Any(n => n.Role == "timer") || row.All().Any(n => n.Is(_marks.PersonName) && n.Words == _me)) mine = at;
            else at.Dispose();
        }
        if (mine != null) { (_row, _tiles, _clock, _signs, _alive) = (mine, null, "", "", Environment.TickCount64); return; }

        // Private and group calls have no list; their pictures carry the names.
        if (_ui.Find(_window!, _marks.Call) is not { } call) return;
        using (call)
            if (_ui.Read(call) is { } view)
            {
                var names = view.All().Where(n => n.Is(_marks.CallPerson) && n.Name.Length > 0 && n.Name != _me).Select(n => (n.Name, false)).Distinct().ToList();
                if (names.Count > 0) _tiles = names;
            }
    }

    public void Dispose() { Detach(); _ui.Dispose(); }
}
