using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Subtitles above the game. Clicks go through it unless it is being placed.</summary>
public partial class OverlayWindow : Window
{
    sealed record Look(Brush Shade, double TextSize, double NameSize, double SourceSize, bool ShowOriginal);

    readonly Session _session;
    readonly DispatcherTimer _raise;
    public event Action? Placed;

    public OverlayWindow(Session session)
    {
        InitializeComponent();
        _session = session;
        Lines.ItemsSource = session.OverlayLines;
        ApplyLook();
        Place();
        SourceInitialized += (_, _) => Shell.SetClickThrough(this, true);
        _raise = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => { if (IsVisible && session.OverlayLines.Count > 0) Shell.KeepOnTop(this); }, Dispatcher);
        Closed += (_, _) => _raise.Stop();
    }

    public void ApplyLook()
    {
        var s = _session.Settings;
        var shade = new SolidColorBrush(Color.FromArgb((byte)(s.OverlayShade * 255), 0x12, 0x12, 0x10));
        shade.Freeze();
        DataContext = new Look(shade, s.OverlayFont, Math.Max(11, s.OverlayFont * .66), Math.Max(11, s.OverlayFont * .68), s.ShowOriginal);
    }

    void Place()
    {
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (_session.Settings.OverlayPlace is [var x, var y, var w, var h] && screen.IntersectsWith(new Rect(x + 40, y + 40, Math.Max(1, w - 80), Math.Max(1, h - 80)))) (Left, Top, Width, Height) = (x, y, w, h);
        else
        {
            var area = SystemParameters.WorkArea;
            (Left, Top) = (area.Left + (area.Width - Width) / 2, area.Bottom - Height - 60);
        }
    }

    public void BeginPlacing()
    {
        Show();
        Lines.Visibility = Visibility.Hidden;
        Frame.Visibility = Visibility.Visible;
        Shell.SetClickThrough(this, false);
    }

    void OnDone(object sender, RoutedEventArgs e)
    {
        Frame.Visibility = Visibility.Collapsed;
        Lines.Visibility = Visibility.Visible;
        Shell.SetClickThrough(this, true);
        _session.Settings.OverlayPlace = [Left, Top, Width, Height];
        _session.Settings.Save();
        Placed?.Invoke();
    }

    void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    void OnResize(object sender, DragDeltaEventArgs e) { Width = Math.Max(320, Width + e.HorizontalChange); Height = Math.Max(130, Height + e.VerticalChange); }
}
