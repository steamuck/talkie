using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Where the subtitles stand and how they look, on a small picture of the screen.</summary>
public sealed class SubtitlePage : UserControl
{
    static readonly Origin[] Sources = [Origin.Discord, Origin.Desktop, Origin.Me];
    const double MapWidth = 560, MapHeight = 315;

    readonly Session _session;
    readonly Subtitles _subtitles;
    readonly StackPanel _body = new() { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(38, 22, 30, 40) };
    readonly Canvas _map = new() { Width = MapWidth, Height = MapHeight, ClipToBounds = true };
    readonly UniformGrid4 _presets = new();

    Settings S => _session.Settings;

    public SubtitlePage(Session session, Subtitles subtitles)
    {
        (_session, _subtitles) = (session, subtitles);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _body };
        Build();
    }

    void Build()
    {
        _body.Children.Add(Rows.Text(Look.Capitals(Texts.T("tab.subtitles")), "Headline", 0, 4));
        _body.Children.Add(Rows.Row(Texts.T("subtitles.show"), Texts.T("subtitles.show.help"), Rows.Toggle(S.Overlay, v => { S.Overlay = v; Styled(); })));

        _body.Children.Add(Rows.Text(Texts.T("subtitles.layout"), "Heading", 18, 10));
        _body.Children.Add(_presets);
        var frame = new Border { Child = _map, CornerRadius = new(14), BorderThickness = new(1), Width = MapWidth + 2, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 14, 0, 0) }.With(Border.BackgroundProperty, "Bg2").With(Border.BorderBrushProperty, "LineStrong");
        var tools = new StackPanel { Margin = new(24, 14, 0, 0), Width = 280 };
        tools.Children.Add(Rows.Text(Texts.T("subtitles.drag"), "Body", 0, 14));
        tools.Children.Add(Rows.Push(Texts.T("subtitles.hand"), _subtitles.BeginPlacing));
        tools.Children.Add(Rows.Text(Texts.T("subtitles.hand.help"), "Small", 10, 14));
        tools.Children.Add(Rows.Push(Texts.T("subtitles.reset"), () => { S.Areas.Clear(); (S.Layout, S.Places) = (null, []); Moved(); }, "Quiet"));
        ((Button)tools.Children[^1]).HorizontalAlignment = HorizontalAlignment.Left;
        _body.Children.Add(new WrapPanel { Children = { frame, tools } });
        Fill();

        _body.Children.Add(Rows.Text(Texts.T("subtitles.look"), "Heading", 28, 4));
        void Slide(string key, double min, double max, double step, double value, Func<double, string> show, Action<double> set) => _body.Children.Add(Rows.Row(Texts.T(key), null, Rows.Slide(min, max, step, value, show, v => { set(v); Styled(); })));
        Slide("subtitles.size", 14, 40, 1, S.OverlayFont, v => $"{v:0}", v => S.OverlayFont = v);
        Slide("subtitles.shade", 0, 1, .05, S.OverlayShade, v => v.ToString("P0", Texts.Culture), v => S.OverlayShade = v);
        Slide("subtitles.lines", 1, 8, 1, S.OverlayLines, v => $"{v:0}", v => S.OverlayLines = (int)v);
        Slide("subtitles.seconds", 2, 20, 1, S.OverlaySeconds, v => Texts.T("subtitles.seconds.n", v), v => S.OverlaySeconds = v);
        _body.Children.Add(Rows.Row(Texts.T("subtitles.names"), null, Rows.Toggle(S.ShowNames, v => { S.ShowNames = v; Styled(); })));
        _body.Children.Add(Rows.Row(Texts.T("subtitles.original"), null, Rows.Toggle(S.ShowOriginal, v => { S.ShowOriginal = v; Styled(); })));
    }

    void Styled() { S.Save(); _subtitles.Restyle(); _subtitles.Sample(); }

    void Moved()
    {
        S.Save();
        _subtitles.Rearrange();
        _subtitles.Sample();
        Fill();
    }

    /// <summary>Draws the presets and the sources at their places.</summary>
    void Fill()
    {
        _presets.Children.Clear();
        foreach (var layout in Enum.GetValues<Layout>())
        {
            var picture = new Canvas { Width = 96, Height = 54, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 9) }.With(Panel.BackgroundProperty, "Surface3");
            picture.Clip = new RectangleGeometry(new(0, 0, 96, 54), 5, 5);
            foreach (var g in Sources.GroupBy(o => S.Place(o, layout)))
                foreach (var (o, i) in g.Select((o, i) => (o, i))) Stand(new Rectangle { Width = 26, Height = 6, RadiusX = 2, RadiusY = 2, Fill = Colour(o) }, picture, g.Key, i, g.Count(), 26, 6, 96, 54, 6, 6, 3);
            var tile = Rows.Tile("Layout", S.UsedLayout == layout, () => { S.Layout = layout; Moved(); }, picture, new TextBlock { Text = Texts.T("layout." + layout), FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            AutomationProperties.SetName(tile, Texts.T("layout." + layout));
            tile.Margin = new(0, 0, 10, 0);
            _presets.Children.Add(tile);
        }

        _map.Children.Clear();
        for (var i = 0; i < 9; i++)
        {
            var cell = new Border { Width = MapWidth / 3 - 16, Height = MapHeight / 3 - 16, CornerRadius = new(8), BorderThickness = new(1) }.With(Border.BorderBrushProperty, "Line");
            Canvas.SetLeft(cell, i % 3 * MapWidth / 3 + 8);
            Canvas.SetTop(cell, i / 3 * MapHeight / 3 + 8);
            _map.Children.Add(cell);
        }
        foreach (var g in Sources.GroupBy(o => S.Place(o)))
            foreach (var (o, i) in g.Select((o, i) => (o, i))) Stand(Piece(o), _map, g.Key, i, g.Count(), 150, 26, MapWidth, MapHeight, 18, 9, 5);
    }

    static Brush Colour(Origin o) { var t = o == Origin.Me ? Tint.Mine : Tint.Of((int)o); return Look.Dark ? t.Bright : t.Deep; }

    /// <summary>Puts the n-th of several things at one of the nine places of a picture.</summary>
    static void Stand(FrameworkElement thing, Canvas picture, int place, int n, int count, double width, double height, double fullWidth, double fullHeight, double side, double edge, double gap)
    {
        var all = count * height + (count - 1) * gap;
        Canvas.SetLeft(thing, (place % 3) switch { 0 => side, 1 => (fullWidth - width) / 2, _ => fullWidth - width - side });
        Canvas.SetTop(thing, (place / 3) switch { 0 => edge, 1 => (fullHeight - all) / 2, _ => fullHeight - all - edge } + n * (height + gap));
        picture.Children.Add(thing);
    }

    /// <summary>A source as a small subtitle that can be dragged, or moved with the arrow keys.</summary>
    Border Piece(Origin o)
    {
        var words = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(9, 0, 9, 0) };
        words.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Colour(o), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 1, 7, 0) });
        words.Children.Add(new TextBlock { Text = Texts.T("source." + o), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 116 });
        var piece = new Border { Child = words, Width = 150, Height = 26, CornerRadius = new(7), BorderThickness = new(1), Cursor = Cursors.SizeAll, Focusable = true, FocusVisualStyle = Look.Find<Style>("Ring"), Opacity = S.Hears(o) ? 1 : .5 }.With(Border.BackgroundProperty, "Surface3").With(Border.BorderBrushProperty, "LineHover");
        AutomationProperties.SetName(piece, Texts.T("source." + o));
        Point grip = default;
        piece.MouseLeftButtonDown += (_, e) => { grip = e.GetPosition(piece); piece.Focus(); piece.CaptureMouse(); Panel.SetZIndex(piece, 1); };
        piece.MouseMove += (_, e) =>
        {
            if (!piece.IsMouseCaptured) return;
            var p = e.GetPosition(_map);
            Canvas.SetLeft(piece, Math.Clamp(p.X - grip.X, 0, MapWidth - piece.Width));
            Canvas.SetTop(piece, Math.Clamp(p.Y - grip.Y, 0, MapHeight - piece.Height));
        };
        piece.MouseLeftButtonUp += (_, _) =>
        {
            if (!piece.IsMouseCaptured) return;
            piece.ReleaseMouseCapture();
            Put(o, (int)((Canvas.GetTop(piece) + piece.Height / 2) / (MapHeight / 3)) * 3 + (int)((Canvas.GetLeft(piece) + piece.Width / 2) / (MapWidth / 3)));
        };
        piece.KeyDown += (_, e) =>
        {
            var (column, row) = (S.Place(o) % 3, S.Place(o) / 3);
            switch (e.Key) { case Key.Left: column--; break; case Key.Right: column++; break; case Key.Up: row--; break; case Key.Down: row++; break; default: return; }
            e.Handled = true;
            Put(o, Math.Clamp(row, 0, 2) * 3 + Math.Clamp(column, 0, 2));
            _map.Children.OfType<Border>().FirstOrDefault(b => AutomationProperties.GetName(b) == Texts.T("source." + o))?.Focus();
        };
        return piece;
    }

    void Put(Origin o, int place)
    {
        if (place == S.Place(o)) { Fill(); return; }
        // The others stay where they are.
        S.Places = Sources.ToDictionary(x => x, x => x == o ? place : S.Place(x));
        S.Layout = Layout.Own;
        Moved();
    }

    /// <summary>Four equal columns.</summary>
    sealed class UniformGrid4 : System.Windows.Controls.Primitives.UniformGrid { public UniformGrid4() { (Rows, Columns, Width, HorizontalAlignment) = (1, 4, 640, HorizontalAlignment.Left); } }
}
