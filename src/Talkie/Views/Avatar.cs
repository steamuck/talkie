using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Round picture or initial, with a ring in the speaker's colour while they talk.</summary>
public sealed class Avatar : FrameworkElement
{
    public static readonly DependencyProperty PersonProperty = DependencyProperty.Register(nameof(Person), typeof(Person), typeof(Avatar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((Avatar)d).Load()));
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(Avatar), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Dictionary<string, BitmapImage> Pictures = [];
    static readonly Typeface Face = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Ink = Frozen("#141412"), Shade = Frozen("#66000000");
    BitmapImage? _picture;

    public Person? Person { get => (Person?)GetValue(PersonProperty); set => SetValue(PersonProperty, value); }
    public static readonly DependencyProperty InitialProperty = DependencyProperty.Register(nameof(Initial), typeof(string), typeof(Avatar), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Initial { get => (string)GetValue(InitialProperty); set => SetValue(InitialProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    static Brush Frozen(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }

    void Load()
    {
        _picture = null;
        if (Person?.Avatar is not { } url) return;
        if (!Pictures.TryGetValue(url, out _picture))
        {
            Pictures[url] = _picture = new BitmapImage();
            _picture.BeginInit();
            _picture.UriSource = new Uri(url);
            _picture.DecodePixelWidth = 64;
            _picture.EndInit();
        }
        if (_picture.IsDownloading) _picture.DownloadCompleted += (_, _) => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        if (Person is not { } p) return;
        var size = Math.Min(ActualWidth, ActualHeight);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = size / 2 - 3;
        if (_picture is { IsDownloading: false, PixelWidth: > 1 })
        {
            var brush = new ImageBrush(_picture) { Stretch = Stretch.UniformToFill };
            d.DrawEllipse(brush, null, center, r, r);
        }
        else
        {
            d.DrawEllipse(p.Brush, null, center, r, r);
            var t = new FormattedText(p.Initial, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, r * 1.05, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            d.DrawText(t, new Point(center.X - t.Width / 2, center.Y - t.Height / 2));
        }
        if (p.Muted) d.DrawEllipse(Shade, null, center, r, r);
        if (Active) d.DrawEllipse(null, new Pen(p.Brush, 2), center, r + 2, r + 2);
    }
}
