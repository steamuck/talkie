using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Subtitles at one of nine places above the game. Clicks go through it unless it is being placed.</summary>
public partial class OverlayWindow : Window
{
    sealed record Measures(Brush Shade, double TextSize, double NameSize, double SourceSize, bool ShowOriginal, bool ShowNames, HorizontalAlignment Side, double Anchor);

    readonly Settings _settings;
    readonly int _place;
    /// <summary>The user is content with where it stands.</summary>
    public event Action? Placed;
    public ObservableCollection<LineView> Lines { get; } = [];

    /// <param name="place">Counted like letters on a page: 0 is at the top left, 8 at the bottom right.</param>
    public OverlayWindow(Settings settings, int place)
    {
        InitializeComponent();
        (_settings, _place) = (settings, place);
        Stack.ItemsSource = Lines;
        ApplyLook();
        Stand();
        SourceInitialized += (_, _) => Shell.SetClickThrough(this, true);
    }

    public void ApplyLook()
    {
        var shade = new SolidColorBrush(Color.FromArgb((byte)(_settings.OverlayShade * 255), 0x0E, 0x0C, 0x14));
        shade.Freeze();
        var size = _settings.OverlayFont;
        DataContext = new Measures(shade, size, Math.Max(12, size * .7), Math.Max(12, size * .7), _settings.ShowOriginal, _settings.ShowNames,
            (_place % 3) switch { 0 => HorizontalAlignment.Left, 1 => HorizontalAlignment.Center, _ => HorizontalAlignment.Right }, _place / 3 / 2.0);
    }

    /// <summary>Goes where the user left it, or where its place says.</summary>
    public void Stand()
    {
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (_settings.Areas.GetValueOrDefault(_place) is [var x, var y, var w, var h] && screen.IntersectsWith(new(x + 40, y + 40, Math.Max(1, w - 80), Math.Max(1, h - 80)))) { (Left, Top, Width, Height) = (x, y, w, h); return; }
        var desk = SystemParameters.WorkArea;
        var (column, row) = (_place % 3, _place / 3);
        Width = Math.Min(column == 1 ? 760 : 620, desk.Width * (column == 1 ? .9 : .44));
        Height = Math.Min(360, desk.Height * .45);
        Left = desk.Left + column switch { 0 => 28, 1 => (desk.Width - Width) / 2, _ => desk.Width - Width - 28 };
        Top = desk.Top + row switch { 0 => 40, 1 => (desk.Height - Height) / 2, _ => desk.Height - Height - 60 };
    }

    /// <param name="who">Whose words will appear here.</param>
    public void BeginPlacing(string who)
    {
        Who.Text = Look.Capitals(who);
        Show();
        Stack.Visibility = Visibility.Hidden;
        Frame.Visibility = Visibility.Visible;
        Shell.SetClickThrough(this, false);
    }

    public void EndPlacing()
    {
        Frame.Visibility = Visibility.Collapsed;
        Stack.Visibility = Visibility.Visible;
        Shell.SetClickThrough(this, true);
        _settings.Areas[_place] = [Left, Top, Width, Height];
    }

    void OnDone(object sender, RoutedEventArgs e) => Placed?.Invoke();
    void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    void OnResize(object sender, DragDeltaEventArgs e) { Width = Math.Max(320, Width + e.HorizontalChange); Height = Math.Max(150, Height + e.VerticalChange); }
}
