using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Portrait of a speaker: picture or initial in a circle, or the sign of a program. A ring shows that they talk.</summary>
public sealed class Avatar : FrameworkElement
{
    static DependencyProperty Drawn(string name, Type type, object? value, PropertyChangedCallback? changed = null) => DependencyProperty.Register(name, type, typeof(Avatar), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, changed));
    public static readonly DependencyProperty PersonProperty = Drawn(nameof(Person), typeof(Person), null, (d, _) => ((Avatar)d).Load()), ActiveProperty = Drawn(nameof(Active), typeof(bool), false), TintProperty = Drawn(nameof(Tint), typeof(Brush), null), InitialProperty = Drawn(nameof(Initial), typeof(string), ""), WantedProperty = Drawn(nameof(Wanted), typeof(bool), true);
    static readonly Dictionary<string, BitmapImage> Pictures = [];
    BitmapImage? _picture;

    public Person? Person { get => (Person?)GetValue(PersonProperty); set => SetValue(PersonProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public Brush? Tint { get => (Brush?)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public string Initial { get => (string)GetValue(InitialProperty); set => SetValue(InitialProperty, value); }
    public bool Wanted { get => (bool)GetValue(WantedProperty); set => SetValue(WantedProperty, value); }

    void Load()
    {
        _picture = null;
        if (Person?.Picture is not { } url) return;
        if (!Pictures.TryGetValue(url, out _picture))
        {
            Pictures[url] = _picture = new BitmapImage();
            _picture.BeginInit();
            _picture.UriSource = new Uri(url);
            _picture.DecodePixelWidth = 80;
            _picture.EndInit();
        }
        if (_picture.IsDownloading) _picture.DownloadCompleted += (_, _) => InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        if (Person is not { } p) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = Math.Min(ActualWidth, ActualHeight) / 2 - 3;
        var ring = Active ? new Pen(Tint, 2) : null;
        if (!Wanted) d.PushOpacity(.4);
        if (p.Icon != null)
        {
            var side = r * 1.62;
            d.DrawImage(p.Icon, new(center.X - side / 2, center.Y - side / 2, side, side));
            if (ring != null) d.DrawRoundedRectangle(null, ring, new(center.X - r - 1, center.Y - r - 1, 2 * r + 2, 2 * r + 2), 9, 9);
        }
        else
        {
            if (_picture is { IsDownloading: false, PixelWidth: > 1 }) d.DrawEllipse(new ImageBrush(_picture) { Stretch = Stretch.UniformToFill }, null, center, r, r);
            else
            {
                // The colour stays a hint; the letter carries it.
                d.PushOpacity(.2);
                d.DrawEllipse(Tint, null, center, r, r);
                d.Pop();
                var face = new Typeface(Look.Find<FontFamily>("Face"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                var t = new FormattedText(Initial, Texts.Culture, FlowDirection.LeftToRight, face, r * 1.05, Tint, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                d.DrawText(t, new(center.X - t.Width / 2, center.Y - t.Height / 2));
            }
            if (ring != null) d.DrawEllipse(null, ring, center, r + 2, r + 2);
        }
        if (!Wanted) d.Pop();
    }
}
