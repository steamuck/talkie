using System.Runtime.InteropServices;

namespace Talkie.Discord;

/// <summary>One element of a window as screen readers see it.</summary>
public sealed record UiNode(int Type, string Class, string Name, string Role, bool On, IReadOnlyList<UiNode> Children)
{
    public const int Link = 50005, ListItem = 50007, Text = 50020;

    /// <summary>Itself and everything inside, from top to bottom.</summary>
    public IEnumerable<UiNode> All()
    {
        yield return this;
        foreach (var c in Children) foreach (var n in c.All()) yield return n;
    }

    /// <summary>Class names of web pages carry a random ending ("username_YUoOxm"), so only their start is compared.</summary>
    public bool Is(string start)
    {
        for (var at = Class.IndexOf(start, StringComparison.Ordinal); at >= 0; at = Class.IndexOf(start, at + 1, StringComparison.Ordinal))
            if (at == 0 || Class[at - 1] == ' ') return true;
        return false;
    }

    public UiNode? Find(string start) => All().FirstOrDefault(n => n.Is(start));
    public string Words => string.Concat(All().Where(n => n.Type == Text).Select(n => n.Name)).Trim();
}

/// <summary>
/// Reads another program's window through UI Automation, the Windows interface made for screen readers. It only looks:
/// nothing in the other program is changed, clicked or typed.
/// </summary>
public sealed unsafe partial class UiReader : IDisposable
{
    const int Name = 30005, ControlType = 30003, ClassName = 30012, AriaRole = 30101, ToggleState = 30086;
    const int Element = 1, Descendants = 4, Subtree = 7, MatchSubstring = 2;

    [StructLayout(LayoutKind.Sequential)] struct Variant { public ushort Type; ushort _a, _b, _c; public nint Value, _d; }

    [LibraryImport("ole32")] private static partial int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint* result);
    [LibraryImport("oleaut32")] private static partial int VariantClear(Variant* v);

    /// <summary>A place in the other window that can be looked at again cheaply.</summary>
    public sealed class Handle : IDisposable
    {
        internal nint Pointer;
        internal Handle(nint p) => Pointer = p;
        public void Dispose() { Release(ref Pointer); GC.SuppressFinalize(this); }
        ~Handle() => Release(ref Pointer);
    }

    nint _automation, _whole, _single, _raw, _walker;
    readonly Dictionary<string, nint> _conditions = [];

    public UiReader()
    {
        var cls = new Guid("e22ad333-b25f-460c-83d0-0581107395c9");
        var iid = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
        nint a;
        Marshal.ThrowExceptionForHR(CoCreateInstance(&cls, 0, 1, &iid, &a));
        _automation = a;
        nint p;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, nint*, int>)Slot(a, 17))(a, &p)); _raw = p;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, nint*, int>)Slot(a, 16))(a, &p)); _walker = p;
        _whole = Request(Subtree);
        _single = Request(Element);
    }

    nint Request(int scope)
    {
        nint r;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, nint*, int>)Slot(_automation, 20))(_automation, &r));
        foreach (var id in (int[])[Name, ControlType, ClassName, AriaRole, ToggleState]) ((delegate* unmanaged<nint, int, int>)Slot(r, 3))(r, id);
        ((delegate* unmanaged<nint, int, int>)Slot(r, 7))(r, scope);
        ((delegate* unmanaged<nint, nint, int>)Slot(r, 9))(r, _raw);
        return r;
    }

    static nint Slot(nint obj, int index) => (*(nint**)obj)[index];
    static void Release(ref nint p) { if (Interlocked.Exchange(ref p, 0) is not 0 and var o) Marshal.Release(o); }

    /// <summary>Null when the window is gone or does not answer.</summary>
    public Handle? Window(nint hwnd)
    {
        nint e = 0;
        return ((delegate* unmanaged<nint, nint, nint*, int>)Slot(_automation, 6))(_automation, hwnd, &e) >= 0 && e != 0 ? new Handle(e) : null;
    }

    nint Condition(string part)
    {
        if (_conditions.TryGetValue(part, out var known)) return known;
        nint c;
        var v = new Variant { Type = 8, Value = Marshal.StringToBSTR(part) };
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, int, Variant, int, nint*, int>)Slot(_automation, 24))(_automation, ClassName, v, MatchSubstring, &c));
        VariantClear(&v);
        return _conditions[part] = c;
    }

    /// <summary>First element whose class contains the text.</summary>
    public Handle? Find(Handle under, string part)
    {
        nint e = 0;
        return ((delegate* unmanaged<nint, int, nint, nint, nint*, int>)Slot(under.Pointer, 7))(under.Pointer, Descendants, Condition(part), _single, &e) >= 0 && e != 0 ? new Handle(e) : null;
    }

    public List<Handle> FindAll(Handle under, string part)
    {
        nint array = 0;
        var found = new List<Handle>();
        if (((delegate* unmanaged<nint, int, nint, nint, nint*, int>)Slot(under.Pointer, 8))(under.Pointer, Descendants, Condition(part), _single, &array) < 0 || array == 0) return found;
        foreach (var e in Elements(array)) found.Add(new Handle(e));
        return found;
    }

    public Handle? Parent(Handle of)
    {
        nint e = 0;
        return ((delegate* unmanaged<nint, nint, nint, nint*, int>)Slot(_walker, 9))(_walker, of.Pointer, _single, &e) >= 0 && e != 0 ? new Handle(e) : null;
    }

    /// <summary>The element with everything inside as it is now. Null when it no longer exists.</summary>
    public UiNode? Read(Handle at)
    {
        nint e = 0;
        if (((delegate* unmanaged<nint, nint, nint*, int>)Slot(at.Pointer, 9))(at.Pointer, _whole, &e) < 0 || e == 0) return null;
        return Build(e, 0);
    }

    /// <summary>The element alone, without asking the other program again.</summary>
    public static int TypeOf(Handle at) => (int)Property(at.Pointer, ControlType).Value;

    static UiNode Build(nint e, int depth)
    {
        try
        {
            var kids = new List<UiNode>();
            nint array = 0;
            if (depth < 60 && ((delegate* unmanaged<nint, nint*, int>)Slot(e, 19))(e, &array) >= 0 && array != 0) foreach (var c in Elements(array)) kids.Add(Build(c, depth + 1));
            return new UiNode((int)Property(e, ControlType).Value, Words(e, ClassName), Words(e, Name), Words(e, AriaRole), (int)Property(e, ToggleState).Value == 1, kids);
        }
        finally { Marshal.Release(e); }
    }

    static List<nint> Elements(nint array)
    {
        var list = new List<nint>();
        int n = 0;
        ((delegate* unmanaged<nint, int*, int>)Slot(array, 3))(array, &n);
        for (var i = 0; i < n; i++)
        {
            nint e = 0;
            if (((delegate* unmanaged<nint, int, nint*, int>)Slot(array, 4))(array, i, &e) >= 0 && e != 0) list.Add(e);
        }
        Marshal.Release(array);
        return list;
    }

    static (ushort Type, nint Value) Property(nint e, int id)
    {
        Variant v = default;
        if (((delegate* unmanaged<nint, int, Variant*, int>)Slot(e, 12))(e, id, &v) < 0 || v.Type != 3) { VariantClear(&v); return default; }
        return (v.Type, (nint)(int)v.Value);
    }

    static string Words(nint e, int id)
    {
        Variant v = default;
        if (((delegate* unmanaged<nint, int, Variant*, int>)Slot(e, 12))(e, id, &v) < 0) return "";
        var s = v.Type == 8 && v.Value != 0 ? Marshal.PtrToStringBSTR(v.Value) : "";
        VariantClear(&v);
        return s;
    }

    public void Dispose()
    {
        foreach (var c in _conditions.Values) Marshal.Release(c);
        _conditions.Clear();
        Release(ref _whole); Release(ref _single); Release(ref _raw); Release(ref _walker); Release(ref _automation);
    }
}
