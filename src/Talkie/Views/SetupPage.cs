using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Talkie.Engine;
using Talkie.Model;
using Talkie.Models;

namespace Talkie.Views;

/// <summary>The first questions, and the download of the models that the answers need. Can be interrupted and continues where it stopped.</summary>
public sealed class SetupPage : UserControl
{
    readonly Session _session;
    readonly Downloads _downloads;
    readonly StackPanel _body = new() { MaxWidth = 680, Margin = new(30, 34, 30, 40) };
    ProgressBar? _bar;
    TextBlock? _state;
    bool _loading;

    /// <summary>Finished. Tells whether to start at once.</summary>
    public event Action<bool>? Done;
    /// <summary>The user would rather do without the choice that led here.</summary>
    public event Action? GivenUp;

    Settings S => _session.Settings;

    public SetupPage(Session session, Downloads downloads)
    {
        (_session, _downloads) = (session, downloads);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _body };
        downloads.PropertyChanged += OnDownload;
        Unloaded += (_, _) => downloads.PropertyChanged -= OnDownload;
        Build();
    }

    void OnDownload(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Show();

    public void Build()
    {
        (_bar, _state) = (null, null);
        _body.Children.Clear();
        var first = !S.Welcomed;
        Add(Rows.Text(Look.Capitals(Texts.T(first ? "setup.title" : "setup.more")), "Headline", 0, 10));
        Add(Rows.Text(Texts.T("setup.text"), "Body", 0, 22));
        if (_loading)
        {
            Add(_state = Rows.Text("", "Body", 0, 10));
            Add(_bar = new ProgressBar { Height = 8, Maximum = 1 });
            var stop = Rows.Push(Texts.T("setup.pause"), _downloads.Cancel);
            (stop.HorizontalAlignment, stop.Margin) = (HorizontalAlignment.Left, new(0, 20, 0, 0));
            Add(stop);
            Show();
            return;
        }

        if (first) Question(1, "setup.read", Rows.Choice([.. Languages.All.Select(l => (Texts.Name(l.Code), l.Code))], S.MyLanguage, v => { S.MyLanguage = v; Again(); }, 300));
        // Whoever added one language may want to add another before the download.
        Question(first ? 2 : 1, "setup.spoken", Rows.Chips(Languages.All.Select(l => (Texts.Name(l.Code), S.Expected.Contains(l.Code), (Action<bool>)(on =>
        {
            if (on) S.Expected.Add(l.Code); else S.Expected.Remove(l.Code);
            if (S.Expected.Count == 0) S.Expected.Add(S.MyLanguage);
            Again();
        })))));
        if (first)
        {
            var sources = new UniformGrid { Rows = 1 };
            foreach (var (o, icon) in new[] { (Origin.Discord, "discord"), (Origin.Desktop, "monitor"), (Origin.Me, "mic") })
            {
                var box = new ToggleButton { IsChecked = S.Hears(o), Style = Look.Find<Style>("Chip"), Margin = new(0, 0, 8, 0), Content = Rows.Line(Rows.Drawing(icon, "Ink2", 15), new TextBlock { Text = Texts.T("source." + o) }) };
                AutomationProperties.SetName(box, Texts.T("source." + o));
                box.Follow(on => { _session.Switch(o, on); Again(); });
                sources.Children.Add(box);
            }
            Question(3, "setup.sources", sources);
        }

        var wanted = _downloads.Wanted.Where(w => !_downloads.Has(w.Part)).ToArray();
        var needed = wanted.Where(w => w.Essential).Select(w => w.Part).ToArray();
        foreach (var p in needed) Add(Rows.Row(_downloads.Describe(p), p.Model, Rows.Text(Downloads.Size(p.Size), "Small")));
        if (wanted.Any(w => !w.Essential))
        {
            Add(Rows.Text(Texts.T("setup.extras"), "Heading", 14, 2));
            Add(Rows.Text(Texts.T("setup.extras.help"), "Small", 0, 4));
            foreach (var (part, _) in wanted.Where(w => !w.Essential))
                Add(Rows.Row(_downloads.Describe(part), part.Model, Rows.Line(Rows.Text(Downloads.Size(part.Size), "Small"), Rows.Toggle(!S.Declined.Contains(part.Target), on => { if (on) S.Declined.Remove(part.Target); else S.Declined.Add(part.Target); }))));
        }
        if (_downloads.Error is { } error) Add(Rows.Text(error.ToString(), "Small", 8).With(TextBlock.ForegroundProperty, "Danger"));
        var go = Rows.Push(needed.Length > 0 ? Texts.T("setup.load", Downloads.Size(needed.Sum(p => p.Size))) : Texts.T("setup.go"), () => Load(needed), "Primary");
        (go.Height, go.FontSize) = (54, 17);
        var buttons = Rows.Line(go);
        if (!first) buttons.Children.Add(Rows.Push(Texts.T("setup.back"), () => { GivenUp?.Invoke(); Done?.Invoke(false); }, "Quiet"));
        buttons.Margin = new(0, 20, 0, 0);
        Add(buttons);
        Add(Rows.Text(Texts.T("setup.licence"), "Small", 18).With(TextBlock.ForegroundProperty, "Faint"));
    }

    void Add(UIElement e) => _body.Children.Add(e);
    void Again() { S.Save(); Build(); }

    void Question(int number, string key, FrameworkElement answer)
    {
        Add(Rows.Step(number, Texts.T(key)));
        answer.HorizontalAlignment = HorizontalAlignment.Left;
        answer.Margin = new(42, -4, 0, 20);
        AutomationProperties.SetName(answer, Texts.T(key));
        Add(answer);
    }

    void Show()
    {
        if (_bar == null || _state == null) return;
        _bar.Value = _downloads.Share;
        _state.Text = _downloads.Now is { } part ? $"{_downloads.Describe(part)}  ·  {_downloads.Share.ToString("P0", Texts.Culture)}" : "";
    }

    async void Load(ModelPart[] needed)
    {
        if (needed.Length > 0)
        {
            _loading = true;
            Build();
            var complete = await _downloads.Fetch(needed);
            _loading = false;
            if (!complete) { Build(); return; }
        }
        S.Welcomed = true;
        S.Save();
        Done?.Invoke(true);
        _downloads.FetchExtras();
    }
}
