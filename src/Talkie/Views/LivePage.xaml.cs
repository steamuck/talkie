using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>Who is heard on the left, what they say on the right.</summary>
public partial class LivePage : UserControl
{
    readonly Session _session;
    readonly Subtitles _subtitles;
    readonly ICollectionView _shown;
    ScrollViewer? _scroll;
    Origin? _filter;
    bool _filling;
    double? _held;

    /// <summary>The big button was pressed.</summary>
    public event Action? Toggled;

    Settings S => _session.Settings;

    public LivePage(Session session, Subtitles subtitles)
    {
        InitializeComponent();
        DataContext = _session = session;
        _subtitles = subtitles;
        _shown = CollectionViewSource.GetDefaultView(session.Lines);
        Transcript.ItemsSource = _shown;
        session.PropertyChanged += OnSessionChanged;
        session.Programs.CollectionChanged += (_, _) => NoPrograms.Visibility = Shown.Show(session.Programs.Count == 0);
        session.Lines.CollectionChanged += OnLines;
        Loaded += (_, _) => _scroll = (ScrollViewer)Transcript.Template.FindName("Scroll", Transcript);
        Transcript.AddHandler(TextBoxBase.SelectionChangedEvent, new RoutedEventHandler((_, _) => { if (_held != null) OnLines(null, null); }));
        // A press beside the marked words is the end of marking.
        Transcript.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => { if (Marked is { IsMouseOver: false }) { _scroll?.Focus(); if (_held != null) OnLines(null, null); } }), true);
        foreach (RadioButton f in Filters.Children) f.Checked += OnFilter;
        Every.Checked += (_, _) => { if (!_filling) session.SetEveryProgram(true); };
        Chosen.Checked += (_, _) => { if (!_filling) session.SetEveryProgram(false); };
        Refresh();
    }

    // ---- state to screen -------------------------------------------------------------------------------------------

    void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Session.MineLevel): MineLevel.Width = Math.Min(1, _session.MineLevel) * ((FrameworkElement)MineLevel.Parent).ActualWidth; break;
            case nameof(Session.State) or nameof(Session.Notice) or nameof(Session.Phase) or nameof(Session.Room) or nameof(Session.DiscordText) or nameof(Session.Advice) or nameof(Session.Settings): Refresh(); break;
        }
    }

    /// <summary>Everything that does not follow by binding.</summary>
    public void Refresh()
    {
        _filling = true;
        var active = _session.IsActive;
        (DiscordSwitch.IsChecked, DesktopSwitch.IsChecked, MineSwitch.IsChecked, OverlaySwitch.IsChecked) = (S.HearDiscord, S.HearDesktop, S.HearMe, S.Overlay);
        (DiscordBody.Visibility, DesktopBody.Visibility, MineBody.Visibility, DesktopOff.Visibility) = (Visibility.Visible, Shown.Show(S.HearDesktop), Shown.Show(S.HearMe), Shown.Show(!S.HearDesktop));
        (Every.IsChecked, Chosen.IsChecked) = (S.EveryProgram, !S.EveryProgram);
        NoPrograms.Visibility = Shown.Show(_session.Programs.Count == 0);
        NoticeBox.Visibility = Shown.Show(_session.Notice != null);

        Spoken.Children.Clear();
        foreach (var l in S.Expected) Spoken.Children.Add(Pill(Texts.Name(l)));
        Into.ItemsSource = Languages.All.Select(l => Texts.Name(l.Code)).ToArray();
        Into.SelectedIndex = Languages.All.TakeWhile(l => l.Code != S.MyLanguage).Count();

        DiscordState.Text = !S.HearDiscord ? Texts.T("discord.off") : !active ? Texts.T("discord.idle") : _session.Phase switch
        {
            DiscordPhase.InCall => _session.Room + "\n" + (_session.Advice?.ToString() ?? Texts.T("discord.tell")),
            _ => _session.DiscordText?.ToString() ?? "",
        };
        MineInto.Child = Rows.Into(_session);
        MineAdd.Visibility = Shown.Show(S.Choices.Length == 0);
        // Whoever reads along on a shared screen only sees the subtitles when the whole screen is shared.
        ShareHint.Text = Texts.T(S.Overlay ? "mine.share" : "mine.nosubtitles");

        StartButton.Content = Texts.T(_session.State switch { RunState.Starting => "live.starting", RunState.Running => "live.stop", _ => "live.start" });
        StartButton.Style = Look.Find<Style>(active ? "Ghost" : "Primary");
        Ui.SetIcon(StartButton, active ? null : Icons.Get("play"));
        FillEmpty();
        _filling = false;
    }

    ToggleButton Pill(string language)
    {
        var p = new ToggleButton { Style = Look.Find<Style>("Chip"), IsChecked = true, Content = language };
        // The choice is made in the menu; a press alone changes nothing.
        p.Unchecked += (_, _) => { p.IsChecked = true; ChooseSpoken(); };
        return p;
    }

    void OnSpoken(object sender, RoutedEventArgs e) => ChooseSpoken();

    void ChooseSpoken()
    {
        var menu = new ContextMenu { PlacementTarget = Spoken, Placement = PlacementMode.Bottom };
        var before = S.Expected.ToArray();
        foreach (var l in Languages.All)
        {
            var item = new MenuItem { Header = Texts.Name(l.Code), IsCheckable = true, IsChecked = S.Expected.Contains(l.Code), StaysOpenOnClick = true };
            item.Checked += (_, _) => { if (!S.Expected.Contains(l.Code)) S.Expected.Add(l.Code); Refresh(); };
            item.Unchecked += (_, _) => { if (S.Expected.Count > 1) S.Expected.Remove(l.Code); else item.IsChecked = true; Refresh(); };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => { if (!before.ToHashSet().SetEquals(S.Expected)) _session.EngineChanged(); };
        menu.IsOpen = true;
    }

    void FillEmpty()
    {
        Empty.Visibility = Shown.Show(_shown.IsEmpty);
        Empty.Children.Clear();
        if (_session.State == RunState.Running)
        {
            Empty.Children.Add(new TextBlock { Text = Look.Capitals(Texts.T("empty.listening")), Style = Look.Find<Style>("Headline") });
            Empty.Children.Add(new TextBlock { Text = Texts.T("empty.soon", Texts.Name(S.MyLanguage)), Style = Look.Find<Style>("Body"), FontSize = 16, LineHeight = 24, Margin = new(0, 12, 0, 0) });
            return;
        }
        Empty.Children.Add(new TextBlock { Text = Look.Capitals(Texts.T("empty.title")), Style = Look.Find<Style>("Headline"), FontSize = 52, LineHeight = 58 });
        Empty.Children.Add(new TextBlock { Text = Texts.T("empty.text"), Style = Look.Find<Style>("Body"), FontSize = 16, LineHeight = 24, Margin = new(0, 12, 0, 22) });
        for (var i = 1; i <= 3; i++) Empty.Children.Add(Rows.Step(i, Texts.T("empty.step" + i)));
    }

    /// <summary>The words somebody has marked, or is about to.</summary>
    TextBox? Marked => Keyboard.FocusedElement is TextBox t && Transcript.IsAncestorOf(t) && (t.SelectionLength > 0 || t.IsMouseCaptureWithin) ? t : null;

    void OnLines(object? sender, NotifyCollectionChangedEventArgs? e)
    {
        if (Empty.IsVisible != _shown.IsEmpty) FillEmpty();
        // Follow the conversation unless the reader scrolled back.
        var at = _scroll?.VerticalOffset ?? 0;
        var follow = _scroll == null || at >= _scroll.ScrollableHeight - 140;
        if (Marked is { } marked)
        {
            // Marked words stay where they are, until the reader moves on to the end.
            if (_held == null && follow) _held = at;
            if (!follow || at <= _held + 1 || marked.IsMouseCaptureWithin) return;
            marked.Select(0, 0);
        }
        else if (_held is { } held && Math.Abs(at - held) < 1) follow = true;
        _held = null;
        if (follow) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _scroll?.ScrollToEnd());
    }

    // ---- actions -----------------------------------------------------------------------------------------------------

    void OnStart(object sender, RoutedEventArgs e) => Toggled?.Invoke();

    void OnInto(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Into.SelectedIndex < 0) return;
        S.MyLanguage = Languages.All[Into.SelectedIndex].Code;
        _session.EngineChanged();
    }

    void OnSource(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        var box = (CheckBox)sender;
        _session.Switch(Enum.Parse<Origin>((string)box.Tag), box.IsChecked == true);
        Refresh();
        _session.LookAround();
    }

    void OnProgram(object sender, RoutedEventArgs e) { if (sender is CheckBox { DataContext: Person p } box && box.IsChecked != p.Wanted) _session.SetMuted(p, box.IsChecked != true); }
    void OnOverlay(object sender, RoutedEventArgs e) { if (_filling) return; S.Overlay = OverlaySwitch.IsChecked == true; S.Save(); _subtitles.Restyle(); Refresh(); }

    void OnPerson(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Person p } b) return;
        var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Right };
        Fill(menu, p);
        menu.IsOpen = true;
    }

    /// <summary>The same with the right button, where the mouse is.</summary>
    void OnPersonMenu(object sender, ContextMenuEventArgs e) { if (sender is Button { DataContext: Person p, ContextMenu: { } menu }) Fill(menu, p); }

    void Fill(ContextMenu menu, Person p)
    {
        menu.Items.Clear();
        void Item(string text, bool on, Action act) { var m = new MenuItem { Header = text, IsChecked = on }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        // A voice without a name is pressed to give it one.
        if (_session.Candidates(p) is { Count: > 0 } all)
        {
            menu.Items.Add(Rows.Title("person.who"));
            foreach (var o in all) menu.Items.Add(Rows.Pick(o, false, () => _session.Identify(p, o)));
            menu.Items.Add(new Separator());
        }
        Item(Texts.T("person.detect"), p.Language == null, () => _session.SetLanguage(p, null));
        foreach (var l in Languages.All.Where(l => S.Expected.Contains(l.Code))) Item(Texts.Name(l.Code), p.Language == l.Code, () => _session.SetLanguage(p, l.Code));
        menu.Items.Add(new Separator());
        Item(Texts.T("person.skip"), p.Muted, () => _session.SetMuted(p, !p.Muted));
    }

    // ---- the transcript ------------------------------------------------------------------------------------------------

    void OnFilter(object sender, RoutedEventArgs e)
    {
        _filter = ((RadioButton)sender).Tag is string name ? Enum.Parse<Origin>(name) : null;
        _shown.Filter = _filter is { } f ? l => ((LineView)l).Person.Origin == f : null;
        FillEmpty();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _scroll?.ScrollToEnd());
    }

    string Write()
    {
        var text = new StringBuilder();
        foreach (LineView l in _shown)
        {
            text.Append('[').Append(l.TimeText).Append("] ").Append(l.Person.Label).Append(": ").AppendLine(l.Text);
            if (l.HasMore) text.Append("    ").AppendLine(l.More.Replace("\n", "\n    "));
            if (l.HasSource) text.Append("    ").AppendLine(l.Source);
        }
        return text.ToString();
    }

    void OnCopy(object sender, RoutedEventArgs e) { if (!_shown.IsEmpty) Copy(Write(), (Button)sender); }
    void OnCopyLine(object sender, RoutedEventArgs e) { if (sender is Button { DataContext: LineView l } b) Copy(l.Translations, b); }

    /// <param name="pressed">Shows for a moment that it has worked.</param>
    static void Copy(string text, Button? pressed = null)
    {
        // Another program may hold the clipboard for a moment.
        try { Clipboard.SetText(text.ReplaceLineEndings()); }
        catch (System.Runtime.InteropServices.ExternalException) { return; }
        if (pressed == null) return;
        Ui.SetIcon(pressed, Icons.Get("check"));
        var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        back.Tick += (_, _) => { back.Stop(); Ui.SetIcon(pressed, Icons.Get("copy")); };
        back.Start();
    }

    void OnLineMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Grid { DataContext: LineView l, ContextMenu: { } menu } row) return;
        menu.Items.Clear();
        void Item(string key, string text, string keys = "") { var m = new MenuItem { Header = Texts.T(key), InputGestureText = keys }; m.Click += (_, _) => Copy(text); menu.Items.Add(m); }
        if (Marked is { SelectedText: { Length: > 0 } some } box && row.IsAncestorOf(box)) Item("copy.marked", some, "Ctrl+C");
        if (!l.HasSource) Item("copy.message", l.Translations);
        else
        {
            Item("copy.translation", l.Translations);
            Item("copy.source", l.Source);
            Item("copy.both", l.Translations + "\n" + l.Source);
        }
        var (speakers, more) = _session.Speakers(l);
        if (speakers.Count == 0) return;
        menu.Items.Add(new Separator());
        menu.Items.Add(Rows.Title("line.who"));
        foreach (var p in speakers) menu.Items.Add(Rows.Pick(p, p == l.Person, () => _session.Correct(l, p)));
        if (!more) return;
        var other = new MenuItem { Header = Texts.T("line.other") };
        other.Click += (_, _) => _session.Correct(l, null);
        menu.Items.Add(other);
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        if (_shown.IsEmpty) return;
        var dialog = new SaveFileDialog { FileName = $"Talkie {DateTime.Now:yyyy-MM-dd HH.mm}", Filter = $"{Texts.T("live.astext")}|*.txt|{Texts.T("live.assrt")}|*.srt" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, dialog.FileName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) ? WriteSrt() : Write()); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { _session.Tell(new("load.failed", x.Message)); }
    }

    string WriteSrt()
    {
        var text = new StringBuilder();
        var lines = _shown.Cast<LineView>().ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var (from, to) = (lines[i].Time - lines[0].Time, lines[i].Ended - lines[0].Time);
            text.Append(i + 1).AppendLine().Append(from.ToString(@"hh\:mm\:ss\,fff")).Append(" --> ").AppendLine(to.ToString(@"hh\:mm\:ss\,fff"));
            text.Append(lines[i].Person.Label).Append(": ").AppendLine(lines[i].Text).AppendLine();
        }
        return text.ToString();
    }

    void OnClear(object sender, RoutedEventArgs e) => _session.ClearLines();
}
