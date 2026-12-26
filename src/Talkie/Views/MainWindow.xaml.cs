using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Talkie.Models;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Views;

public partial class MainWindow : Window
{
    sealed record SourceItem(string Text, DesktopSource Kind, string? Exe);

    readonly Session _session;
    readonly OverlayWindow _overlay;
    readonly ModelStore _store = new(Paths.Root);
    ScrollViewer? _scroll;
    bool _filling;

    Settings S => _session.Settings;

    public MainWindow(Session session)
    {
        InitializeComponent();
        DataContext = _session = session;
        _overlay = new OverlayWindow(session);
        _overlay.Placed += () => { if (!S.Overlay) _overlay.Hide(); };
        (S.Mode == AppMode.Discord ? ModeDiscord : ModeDesktop).IsChecked = true;
        if (S.WindowPlace is [var x, var y, var w, var h] && x > SystemParameters.VirtualScreenLeft - 50 && y >= SystemParameters.VirtualScreenTop && x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 && y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            (WindowStartupLocation, Left, Top, Width, Height) = (WindowStartupLocation.Manual, x, y, w, h);

        session.PropertyChanged += OnSessionChanged;
        session.Lines.CollectionChanged += OnLines;
        ShowSettings();
        FillSources();
        UpdateAll();
        ApplyOverlay();

        SourceInitialized += (_, _) =>
        {
            Shell.PaintTitleBar(this, 0x121414);
            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(OnMessage);
            Shell.RegisterHotKey(source.Handle, 1, 0x4003, 'T');
            Shell.RegisterHotKey(source.Handle, 2, 0x4003, 'O');
        };
        Loaded += (_, _) =>
        {
            _scroll = Find<ScrollViewer>(Transcript);
            if (_store.Missing(S.Spoken).Any()) ShowSetup();
        };
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal) S.WindowPlace = [Left, Top, Width, Height];
            S.Save();
            _overlay.Close();
            session.Dispose();
        };
    }

    nint OnMessage(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != 0x0312) return 0;
        handled = true;
        if (w == 1) Toggle();
        else { S.Overlay = !S.Overlay; S.Save(); ApplyOverlay(); }
        return 0;
    }

    static T? Find<T>(DependencyObject o) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is T t || (t = Find<T>(c)!) != null) return t;
        }
        return null;
    }

    // ---- state to screen -------------------------------------------------------------------------------------------

    void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Session.State) or nameof(Session.Notice) or nameof(Session.Phase) or nameof(Session.Room) or nameof(Session.Status) or nameof(Session.Advice) or nameof(Session.MineHint)) UpdateAll();
    }

    void UpdateAll()
    {
        static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        var discord = S.Mode == AppMode.Discord;
        DiscordPanel.Visibility = Show(discord);
        DesktopPanel.Visibility = Show(!discord);
        NoticeBox.Visibility = Show(!string.IsNullOrEmpty(_session.Notice));
        LevelBar.Visibility = Show(_session.IsActive);
        (_filling, MineSwitch.IsChecked) = (true, S.HearsMe);
        _filling = false;
        ShareHint.Visibility = Show(S.HearsMe);
        ShareHint.Text = S.Overlay ? "Karşındakilerin de okuması için ekran paylaşırken tüm ekranını paylaş. Yalnızca bir pencereyi paylaşırsan altyazı onlara gitmez." : "Altyazı penceresi kapalı. Ekranda görünmesi için yukarıdan Altyazı'yı aç.";

        RoomTitle.Text = _session.Room.Length > 0 ? _session.Room : _session.Phase switch
        {
            DiscordPhase.Consent => "İznin bekleniyor",
            DiscordPhase.NoDiscord => "Discord bekleniyor",
            DiscordPhase.Hidden => "Discord'u bir kez göster",
            DiscordPhase.Waiting => "Arama bekleniyor",
            _ => "Discord",
        };
        RoomHint.Text = _session.Phase switch
        {
            DiscordPhase.Offline => "Başlat'a bas ve her zamanki gibi bir ses kanalına ya da aramaya gir. Kurulum yok, kanala bot girmez.",
            DiscordPhase.InCall => _session.Advice ?? "Konuşmaların yazıya döküldüğünü oradakilere söylemeyi unutma.",
            DiscordPhase.Consent => "Discord penceresinde açılan soruda Yetkilendir'e bas. Bu yalnızca bir kez sorulur.",
            _ => _session.Status,
        };
        StartButton.Content = _session.State switch { RunState.Starting => "Başlatılıyor…", RunState.Running => "Durdur", _ => "Başlat" };
        StartButton.SetResourceReference(BackgroundProperty, _session.IsActive ? "Raised" : "Signal");
        StartButton.SetResourceReference(ForegroundProperty, _session.IsActive ? "Text" : "OnSignal");
        Led.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, _session.State switch { RunState.Running => "Alive", RunState.Starting => "Signal", RunState.Failed => "Alarm", _ => "Faint" });
        ModeDiscord.IsEnabled = ModeDesktop.IsEnabled = !_session.IsActive;

        var mine = Languages.Find(S.MyLanguage)!.Name;
        Empty.Visibility = Show(_session.Lines.Count == 0);
        EmptyTitle.Text = _session.State == RunState.Running ? "Seni dinliyorum" : "Kim ne diyor, anında oku";
        EmptyText.Text = _session.State == RunState.Running
            ? $"Biri konuştuğu anda sözleri kelime kelime {mine} olarak burada belirecek."
            : discord ? $"Kanaldaki herkes kendi adı ve rengiyle, {mine} olarak burada akar." : $"Oyun, video ya da görüşme sesini seç. Çeviri {mine} olarak burada akar.";
    }

    void OnLines(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Empty.Visibility = _session.Lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Follow the conversation unless the reader scrolled back.
        if (_scroll == null || _scroll.VerticalOffset >= _scroll.ScrollableHeight - 140) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => _scroll?.ScrollToEnd());
    }

    // ---- actions -----------------------------------------------------------------------------------------------------

    void OnStart(object sender, RoutedEventArgs e) => Toggle();

    void Toggle()
    {
        if (_session.IsActive) { _session.Stop(); return; }
        if (_store.Missing(S.Spoken).Any()) { ShowSetup(); return; }
        SettingsButton.IsChecked = false;
        _session.Start();
    }

    void OnMine(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        S.HearsMe = MineSwitch.IsChecked == true;
        _session.MineChanged(S.Route != OutgoingRoute.Text);
    }

    void OnMode(object sender, RoutedEventArgs e)
    {
        S.Mode = ModeDiscord.IsChecked == true ? AppMode.Discord : AppMode.Desktop;
        S.Save();
        UpdateAll();
    }

    void OnSettings(object sender, RoutedEventArgs e) => SettingsHost.Visibility = SettingsButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    void OnOverlay(object sender, RoutedEventArgs e) { S.Overlay = OverlayButton.IsChecked == true; S.Save(); ApplyOverlay(); }

    void ApplyOverlay()
    {
        OverlayButton.IsChecked = S.Overlay;
        if (S.Overlay) _overlay.Show(); else _overlay.Hide();
        UpdateAll();
    }

    void OnSourceOpened(object? sender, EventArgs e) => FillSources();

    void FillSources()
    {
        _filling = true;
        var items = new List<SourceItem> { new("Bilgisayardaki tüm sesler", DesktopSource.System, null) };
        items.AddRange(AudioDevices.Apps().Select(a => new SourceItem(a.Active ? a.Name + "  •  ses var" : a.Name, DesktopSource.App, a.Exe)));
        if (S.AppExe != null && items.All(i => i.Exe != S.AppExe)) items.Add(new(Path.GetFileNameWithoutExtension(S.AppExe) + "  •  kapalı", DesktopSource.App, S.AppExe));
        items.Add(new("Hiçbiri, yalnızca mikrofonum", DesktopSource.None, null));
        SourceBox.ItemsSource = items;
        SourceBox.SelectedItem = items.FirstOrDefault(i => i.Kind == S.Source && (i.Kind != DesktopSource.App || i.Exe == S.AppExe)) ?? items[0];
        _filling = false;
        SourceHint.Text = "Bir uygulama seçersen yalnızca onun sesi çevrilir. Listede yoksa uygulamada bir ses çaldır.";
    }

    void OnSource(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || SourceBox.SelectedItem is not SourceItem i) return;
        (S.Source, S.AppExe) = (i.Kind, i.Exe ?? S.AppExe);
        S.Save();
        if (_session.IsActive) { _session.Stop(); _session.Start(); }
    }

    void OnPerson(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Person p } b) return;
        var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Right };
        void Item(string text, bool on, Action act) { var m = new MenuItem { Header = text, IsChecked = on }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        if (!p.IsMe) Item("Dili otomatik algıla", p.Language == null, () => _session.SetLanguage(p, null));
        foreach (var l in Languages.All.Where(l => S.Expected.Contains(l.Code))) Item(l.Name + " konuşuyor", p.Language == l.Code, () => _session.SetLanguage(p, l.Code));
        menu.Items.Add(new Separator());
        foreach (var o in _session.Candidates(p)) Item("Bu ses: " + o.Name, false, () => _session.Identify(p, o));
        Item("Bu kişiyi çevirme", p.Muted, () => _session.SetMuted(p, !p.Muted));
        menu.IsOpen = true;
    }

    void ShowSettings()
    {
        var page = new SettingsPage(_session, _overlay);
        page.ModelsWanted += ShowSetup;
        SettingsHost.Child = page;
    }

    void ShowSetup()
    {
        var page = new SetupPage(_store, S.Spoken);
        page.Done += () => { SetupHost.Visibility = Visibility.Collapsed; SetupHost.Child = null; ShowSettings(); };
        SetupHost.Child = page;
        SetupHost.Visibility = Visibility.Visible;
    }
}
