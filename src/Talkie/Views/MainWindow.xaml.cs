using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Views;

public partial class MainWindow : Window
{
    readonly Session _session;
    readonly Subtitles _subtitles;
    readonly Downloads _downloads;
    readonly LivePage _live;
    SettingsPage? _settings;
    SetupPage? _setup;

    Settings S => _session.Settings;

    public MainWindow(Session session)
    {
        InitializeComponent();
        (Width, Height) = (Math.Min(Width, SystemParameters.WorkArea.Width - 40), Math.Min(Height, SystemParameters.WorkArea.Height - 40));
        DataContext = _session = session;
        _subtitles = new(session);
        _subtitles.Placed += () => { Show(); Activate(); };
        _downloads = new(session);
        _live = new(session, _subtitles);
        _live.Toggled += Toggle;
        session.Changed += Check;
        session.PropertyChanged += OnSessionChanged;
        _downloads.PropertyChanged += (_, _) => ShowReport();
        Look.Changed += OnLook;
        if (S.WindowPlace is [var x, var y, var w, var h] && x > SystemParameters.VirtualScreenLeft - 50 && y >= SystemParameters.VirtualScreenTop && x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 && y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            (WindowStartupLocation, Left, Top, Width, Height) = (WindowStartupLocation.Manual, x, y, Math.Max(w, MinWidth), Math.Max(h, MinHeight));

        SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(OnMessage);
            Shell.RegisterHotKey(source.Handle, 1, 0x4003, 'T');
            Shell.RegisterHotKey(source.Handle, 2, 0x4003, 'O');
            Shell.PaintFrame(this, Look.Dark);
        };
        StateChanged += (_, _) =>
        {
            // A window that fills the screen reaches over its edges by the width of its frame.
            Root.Padding = WindowState == WindowState.Maximized ? Shell.FrameWidth(this) : new(0);
            MaximiseButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        _needs = S.Needs;
        Loaded += (_, _) => { LiveTab.IsChecked = true; OnLook(); if (!S.Welcomed) ShowSetup(); else Check(); };
        IsVisibleChanged += (_, _) => _session.Watched = IsVisible;
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal) S.WindowPlace = [Left, Top, Width, Height];
            S.Save();
            _downloads.Dispose();
            _subtitles.Dispose();
            session.Dispose();
        };
    }

    nint OnMessage(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != 0x0312) return 0;
        handled = true;
        if (w == 1) Toggle();
        else { S.Overlay = !S.Overlay; S.Save(); _subtitles.Restyle(); _live.Refresh(); }
        return 0;
    }

    // ---- pages -----------------------------------------------------------------------------------------------------

    void OnTab(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        Slide(tab);
        if (tab != LiveTab) _settings?.Leave();
        Open(tab == LiveTab ? _live : tab == SubtitleTab ? new SubtitlePage(_session, _subtitles) : _settings = new(_session, _subtitles, _downloads));
    }

    void Open(FrameworkElement page)
    {
        if (page == _live) _live.Refresh();
        Host.Children.Clear();
        Host.Children.Add(page);
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    /// <summary>Moves the violet bar below the chosen page.</summary>
    void Slide(RadioButton tab)
    {
        tab.UpdateLayout();
        var left = tab.TranslatePoint(new(2, 0), Tabs).X;
        var time = TimeSpan.FromMilliseconds(Bar.Width > 0 ? 240 : 0);
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        BarPlace.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(left, time) { EasingFunction = ease });
        Bar.BeginAnimation(WidthProperty, new DoubleAnimation(Math.Max(0, tab.ActualWidth - 4), time) { EasingFunction = ease });
    }

    /// <summary>The first questions, or the download of what a choice has made necessary.</summary>
    void ShowSetup()
    {
        if (_setup != null) return;
        _setup = new(_session, _downloads);
        _setup.Done += start =>
        {
            _setup = null;
            Tabs.Visibility = Visibility.Visible;
            if (LiveTab.IsChecked == true) Open(_live); else LiveTab.IsChecked = true;
            if (start) _session.Start();
        };
        _setup.GivenUp += () => { S.Needs = _needs; _session.EngineChanged(); };
        // One thing at a time.
        Tabs.Visibility = Visibility.Hidden;
        Open(_setup);
    }

    /// <summary>After a choice that may need a model that is not here yet.</summary>
    void Check()
    {
        if (_setup != null || _session.IsDemo) return;
        if (_downloads.Missing.Any()) { _session.Stop(); ShowSetup(); return; }
        _needs = S.Needs;
        if (S.Welcomed) _downloads.FetchExtras();
    }
    /// <summary>The last choices that everything was here for.</summary>
    (string[], string, string, string[], bool, PowerLevel) _needs;

    // ---- state to screen -------------------------------------------------------------------------------------------

    void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Session.State) or null) Led.With(Shape.FillProperty, _session.State switch { RunState.Running => "Ok", RunState.Starting => "Warn", RunState.Failed => "Danger", _ => "Faint" });
        if (e.PropertyName is nameof(Session.Load) or nameof(Session.Report) or null) ShowReport();
    }

    void ShowReport()
    {
        var parts = new List<string>();
        if (_downloads.Text is { } loading) parts.Add(loading);
        if (_session.Load is var (cpu, memory)) parts.Add(Texts.T("live.load", cpu.ToString("0", Texts.Culture), memory.ToString("0.0", Texts.Culture)));
        if (_session.Report is { } r) parts.Add(Texts.T("level." + r.Level));
        Report.Text = string.Join("   ·   ", parts);
    }

    void OnLook()
    {
        LanguageButton.Content = Texts.Language.ToUpperInvariant();
        Ui.SetIcon(ThemeButton, Icons.Get(Look.Dark ? "moon" : "sun"));
        Shell.PaintFrame(this, Look.Dark);
        _session.Repaint();
        _live.Refresh();
        ShowReport();
        OnSessionChanged(null, new(null));
        // Words are longer or shorter now.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => Slide(SettingsTab.IsChecked == true ? SettingsTab : SubtitleTab.IsChecked == true ? SubtitleTab : LiveTab));
        if (_setup != null) _setup.Build();
        else if (SettingsTab.IsChecked == true) _settings?.Build();
        else if (SubtitleTab.IsChecked == true) Open(new SubtitlePage(_session, _subtitles));
    }

    // ---- actions -----------------------------------------------------------------------------------------------------

    /// <summary>Starts or stops, or fetches first what is missing.</summary>
    public void Toggle()
    {
        if (_session.IsActive) { _session.Stop(); return; }
        if (_setup != null || _downloads.Missing.Any()) { ShowSetup(); return; }
        _session.Start();
    }

    void OnLanguage(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = 6 };
        foreach (var l in Languages.All)
        {
            var item = new MenuItem { Header = l.Own, InputGestureText = l.Code.ToUpperInvariant(), IsChecked = l.Code == Texts.Language };
            item.Click += (_, _) => { S.Language = l.Code; S.Save(); Look.Use(S.Dark, l.Code); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void OnTheme(object sender, RoutedEventArgs e) { S.Dark = !Look.Dark; S.Save(); Look.Use(S.Dark, S.Language); }
    void OnMinimise(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void OnMaximise(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    void OnClose(object sender, RoutedEventArgs e) => Close();
}
