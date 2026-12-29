using System.Windows.Threading;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Puts what is said on the screen, each source at the place that was chosen for it.</summary>
public sealed class Subtitles : IDisposable
{
    static readonly Origin[] Sources = [Origin.Discord, Origin.Desktop, Origin.Me];

    readonly Session _session;
    readonly Dictionary<int, OverlayWindow> _windows = [];
    readonly DispatcherTimer _tick;
    readonly List<LineView> _samples = [];
    int _beats;

    Settings S => _session.Settings;
    public bool Placing { get; private set; }
    public event Action? Placed;

    public Subtitles(Session session)
    {
        _session = session;
        session.Said += OnSaid;
        session.Unsaid += Forget;
        _tick = new(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        Look.Changed += Restyle;
    }

    OverlayWindow At(int place)
    {
        if (_windows.TryGetValue(place, out var w)) return w;
        w = _windows[place] = new(S, place);
        w.Placed += EndPlacing;
        return w;
    }

    void OnSaid(LineView line)
    {
        if (!S.Overlay || Placing || line is { Past: true, IsLive: false }) return;
        if (_samples.Count > 0) ClearSamples();
        Put(line);
    }

    void Put(LineView line)
    {
        var w = At(S.Place(line.Person.Origin));
        if (!w.Lines.Contains(line)) w.Lines.Add(line);
        while (w.Lines.Count > S.OverlayLines) { w.Lines[0].Past = true; w.Lines.RemoveAt(0); }
        if (w.IsVisible) return;
        w.Show();
        Shell.KeepOnTop(w);
    }

    void Forget(LineView line) { foreach (var w in _windows.Values) w.Lines.Remove(line); }

    void Tick()
    {
        if (Placing) return;
        var limit = Environment.TickCount64 - (long)(S.OverlaySeconds * 1000);
        if (_samples.Count > 0 && _samples[0].TouchedAt < Environment.TickCount64 - 4500) ClearSamples();
        var raise = ++_beats % 8 == 0;
        foreach (var w in _windows.Values)
        {
            for (var i = w.Lines.Count - 1; i >= 0; i--)
                if (w.Lines[i] is var l && l.TouchedAt < limit && !(l.IsLive && l.Person.Speaking)) { l.Past = true; w.Lines.RemoveAt(i); }
            if (!w.IsVisible) continue;
            // A window nobody needs would only cost the game time.
            if (w.Lines.Count == 0) w.Hide(); else if (raise) Shell.KeepOnTop(w);
        }
    }

    /// <summary>After any choice about the subtitles.</summary>
    public void Restyle()
    {
        foreach (var w in _windows.Values) w.ApplyLook();
        if (!S.Overlay) Clear();
    }

    /// <summary>After the sources got other places.</summary>
    public void Rearrange()
    {
        Clear();
        foreach (var w in _windows.Values) w.Close();
        _windows.Clear();
    }

    void Clear() { foreach (var w in _windows.Values) { w.Lines.Clear(); w.Hide(); } _samples.Clear(); }

    void ClearSamples()
    {
        foreach (var l in _samples) Forget(l);
        _samples.Clear();
    }

    /// <summary>Shows for a moment what the choices look like, unless somebody is talking anyway.</summary>
    public void Sample()
    {
        if (Placing || !S.Overlay || _windows.Values.Any(w => w.Lines.Except(_samples).Any())) return;
        ClearSamples();
        foreach (var o in Sources.Where(S.Hears))
        {
            var name = o == Origin.Discord ? "Alex" : Texts.T(o == Origin.Desktop ? "sample.program" : "person.me");
            var line = new LineView(new Person(0, "", name, null, o == Origin.Me ? Tint.Mine : Tint.Of((int)o), o), 0);
            var (mine, theirs) = (Texts.T("sample." + o), Texts.In(Texts.Language == "en" ? "de" : "en", "sample." + o));
            line.Apply(o == Origin.Me ? new(0, 0, null, mine, theirs, 999, CaptionStage.Final, 0) : new(0, 0, null, theirs, mine, 999, CaptionStage.Final, 0));
            _samples.Add(line);
            Put(line);
        }
    }

    /// <summary>Shows a frame for every place in use, to be moved and stretched on the real screen.</summary>
    public void BeginPlacing()
    {
        if (Placing) return;
        Clear();
        Placing = true;
        foreach (var place in Sources.Where(S.Hears).DefaultIfEmpty(Origin.Discord).GroupBy(o => S.Place(o))) At(place.Key).BeginPlacing(string.Join(" + ", place.Select(o => Texts.T("source." + o))));
    }

    void EndPlacing()
    {
        Placing = false;
        foreach (var w in _windows.Values.Where(w => w.IsVisible)) { w.EndPlacing(); w.Hide(); }
        S.Save();
        Placed?.Invoke();
    }

    public void Dispose()
    {
        _tick.Stop();
        foreach (var w in _windows.Values) w.Close();
    }
}
