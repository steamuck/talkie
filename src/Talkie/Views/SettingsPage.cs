using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Model;
using Talkie.Models;

namespace Talkie.Views;

/// <summary>Every choice, in seven sections. Each is saved and applied at once.</summary>
public sealed class SettingsPage : UserControl
{
    readonly Session _session;
    readonly Subtitles _subtitles;
    readonly Downloads _downloads;
    readonly StackPanel _chapters = new() { Width = 214, Margin = new(24, 26, 0, 0) };
    readonly StackPanel _body = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 40) };
    readonly ScrollViewer _scroll;
    static string _section = "languages";

    Settings S => _session.Settings;
    (string Key, Action Fill)[] Sections => [("languages", Tongues), ("power", Power), ("people", Who), ("mine", Mine), ("voices", Voices), ("discord", DiscordSection), ("general", General)];

    public SettingsPage(Session session, Subtitles subtitles, Downloads downloads)
    {
        (_session, _subtitles, _downloads) = (session, subtitles, downloads);
        var all = new DockPanel();
        DockPanel.SetDock(_chapters, Dock.Left);
        all.Children.Add(_chapters);
        all.Children.Add(_scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Padding = new(38, 22, 0, 0), Content = _body });
        _scroll.SizeChanged += (_, e) => _body.Width = Math.Clamp(e.NewSize.Width - 80, 100, 720);
        Content = all;
        downloads.PropertyChanged += OnDownload;
        session.PropertyChanged += OnSession;
        Build();
    }

    /// <summary>Another page is shown now.</summary>
    public void Leave() { _downloads.PropertyChanged -= OnDownload; _session.PropertyChanged -= OnSession; }

    void Again() { var at = _scroll.VerticalOffset; Build(); _scroll.ScrollToVerticalOffset(at); }

    public void Build()
    {
        _chapters.Children.Clear();
        foreach (var (key, _) in Sections)
        {
            var c = new RadioButton { Content = Texts.T("section." + key), Style = Look.Find<Style>("Chapter"), GroupName = "Chapters", IsChecked = key == _section };
            c.Checked += (_, _) => { _section = key; Fill(); _scroll.ScrollToTop(); };
            _chapters.Children.Add(c);
        }
        Fill();
    }

    void Fill()
    {
        (_progress, _separating) = (null, null);
        _body.Children.Clear();
        Add(Rows.Text(Look.Capitals(Texts.T("section." + _section)), "Headline", 0, 14));
        Sections.First(s => s.Key == _section).Fill();
    }

    void Add(UIElement e) => _body.Children.Add(e);
    void Row(string key, FrameworkElement? control, string? help = null) => Add(Rows.Row(Texts.T(key), help ?? Texts.Find(key + ".help"), control));
    void Heading(string key) => Add(Rows.Text(Texts.T(key), "Heading", 26, 4));

    static (string, string)[] AllLanguages => [.. Languages.All.Select(l => (Texts.Name(l.Code), l.Code))];
    static (string, string)[] Extras => [(Texts.T("extra.Auto"), "Auto"), (Texts.T("extra.On"), "On"), (Texts.T("extra.Off"), "Off")];

    // ---- languages ---------------------------------------------------------------------------------------------------

    void Tongues()
    {
        Row("live.into", Rows.Choice(AllLanguages, S.MyLanguage, v => { S.MyLanguage = v; _session.EngineChanged(); }));
        Row("live.spoken", null);
        Add(Rows.Chips(Languages.All.Select(l => (Texts.Name(l.Code), S.Expected.Contains(l.Code), (Action<bool>)(on =>
        {
            if (on) S.Expected.Add(l.Code); else S.Expected.Remove(l.Code);
            if (S.Expected.Count == 0) S.Expected.Add(S.MyLanguage);
            _session.EngineChanged();
            Again();
        })))));
        Add(Rows.Rule());
        Row("language.familiar", Rows.Toggle(S.Familiar, v => { S.Familiar = v; _session.EngineChanged(); }));
    }

    // ---- power -------------------------------------------------------------------------------------------------------

    void Power()
    {
        Add(Rows.Text(Texts.T("power.text"), "Body", 0, 14));
        var suggested = Hardware.Suggest();
        foreach (var level in (PowerLevel[])[PowerLevel.Auto, PowerLevel.Light, PowerLevel.Balanced, PowerLevel.High, PowerLevel.Max])
        {
            var title = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold };
            title.Inlines.Add(Texts.T("level." + level));
            if (level == PowerLevel.Auto || level == suggested) title.Inlines.Add(new Run("   " + (level == PowerLevel.Auto ? Texts.T("level." + suggested) : Texts.T("power.fits"))) { FontSize = 13, Foreground = Look.Find<System.Windows.Media.Brush>("Accent") });
            var tile = Rows.Tile("Level", S.Level == level, () => { S.Level = level; _session.EngineChanged(); Again(); }, title, Rows.Text(Texts.T($"level.{level}.help"), "Small", 2));
            tile.Margin = new(0, 0, 0, 8);
            Add(tile);
        }
        Add(_report = Rows.Text("", "Small", 4, 4));
        Report();
        Row("power.graphics", Rows.Choice(Extras, S.Graphics.ToString(), v => { S.Graphics = Enum.Parse<Extra>(v); _session.EngineChanged(); Again(); }));
        Row("power.polish", Rows.Choice(Extras, S.Polish.ToString(), v => { S.Polish = Enum.Parse<Extra>(v); _session.EngineChanged(); Again(); }));
        Models();
    }
    TextBlock? _report;

    void Report()
    {
        if (_report == null || _section != "power") return;
        _report.Text = _session.Report is not { } r ? Texts.T("power.later") : Texts.T("power.now", Texts.T("level." + r.Level)) +
            string.Concat(new[] { (r.TurkishCheck, "model.check"), (r.Card, "model.card"), (r.Polish, "model.polish"), (r.Voice, "model.voice") }.Where(x => x.Item1).Select(x => "\n+ " + Texts.T(x.Item2))) + (r.Crowded ? "\n" + Texts.T("power.crowded") : "");
    }

    void OnSession(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(Session.Report)) Report(); else if (e.PropertyName is nameof(Session.Separating)) Separating(); }

    ProgressBar? _progress;

    void Models()
    {
        Heading("power.models");
        foreach (var (part, essential) in _downloads.Wanted)
        {
            var (have, declined) = (_downloads.Has(part), S.Declined.Contains(part.Target));
            FrameworkElement state;
            if (_downloads.Now == part)
            {
                state = _progress = new ProgressBar { Width = 130, Maximum = 1, Value = _downloads.Share };
            }
            else if (have) state = Rows.Drawing("check", "Ok");
            else if (essential) state = Rows.Text(Downloads.Size(part.Size), "Small");
            // What only makes the result better is the user's decision.
            else state = Rows.Line(Rows.Text(Downloads.Size(part.Size), "Small"), Rows.Toggle(!declined, on =>
            {
                if (on) S.Declined.Remove(part.Target); else S.Declined.Add(part.Target);
                S.Save();
                if (on) _downloads.FetchExtras(); else if (_downloads.Now == part) _downloads.Cancel();
            }));
            Add(Rows.Row(_downloads.Describe(part), part.Model, state));
        }
        if (_downloads.Error is { } error) Add(Rows.Text(error.ToString(), "Small", 4, 4).With(TextBlock.ForegroundProperty, "Danger"));
        if (!_session.IsActive && _downloads.Leftovers() is { Size: > 0 } old) Row("power.leftovers", Rows.Push(Texts.T("power.delete", Downloads.Size(old.Size)), () => { _downloads.DeleteLeftovers(); Again(); }));
    }

    void OnDownload(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_section != "power") return;
        if (e.PropertyName == nameof(Downloads.Share)) { if (_progress != null) _progress.Value = _downloads.Share; }
        else Again();
    }

    // ---- several people ------------------------------------------------------------------------------------------------

    TextBlock? _separating;

    void Who()
    {
        Add(Rows.Text(Texts.T("people.text"), "Body", 0, 8));
        Row("people.apart", Rows.Choice(Extras, S.Apart.ToString(), v => { S.Apart = Enum.Parse<Extra>(v); _session.ApartChanged(); Again(); }));
        if (S.Apart != Extra.Off)
        {
            Add(_separating = Rows.Text("", "Small", 0, 8));
            Separating();
            Row("people.programs", Rows.Toggle(S.SplitPrograms, v => { S.SplitPrograms = v; _session.ApartChanged(); }));
        }
        Add(Rows.Rule());
        Add(Rows.Text(Texts.T("people.memory"), "Small", 4, 4));
    }

    void Separating()
    {
        if (_separating == null || _section != "people") return;
        _separating.Text = _session.Separating switch { null => Texts.T("power.later"), 0 => Texts.T("people.slow"), { } speed => Texts.T("people.ready", speed.ToString("0.0", Texts.Culture)) };
    }

    // ---- the user's own voice ----------------------------------------------------------------------------------------

    void Mine()
    {
        Row("mine.hear", Rows.Toggle(S.HearMe, v => { _session.Switch(Origin.Me, v); Again(); }));
        if (!S.HearMe) return;
        Row("mine.target", null);
        Add(Rows.Into(_session, Again));
        if (S.Choices.Length == 0) Add(Rows.Text(Texts.T("mine.add"), "Small", 0, 6));
        if (S.Chosen.Length == 0) Row("mine.first", Rows.Choice(AllLanguages, S.TheirLanguage, v => { S.TheirLanguage = v; _session.MineChanged(true); }));
        Row("mine.name", Rows.Input(S.MyName ?? "", Texts.T("person.me"), v => { S.MyName = v.Length > 0 ? v : null; _session.MineChanged(); }));
        Row("mine.microphone", Rows.Choice([(Texts.T("audio.default"), ""), .. AudioDevices.Inputs().Select(d => (d.Name, d.Id))], S.MicrophoneId ?? "", v => { S.MicrophoneId = v.Length > 0 ? v : null; _session.MineChanged(microphone: true); }));
        Row("mine.route", Rows.Choice([(Texts.T("route.Text"), "Text"), (Texts.T("route.Cable"), "Cable")], S.Route.ToString(), v => { S.Route = Enum.Parse<OutgoingRoute>(v); _session.MineChanged(true, true); Again(); }),
            S.Route == OutgoingRoute.Text ? Texts.T("route.Text.help") : AudioDevices.Cable() is { } c ? Texts.T("route.Cable.help", c.Microphone) : Texts.T("route.nocable"));
        if (S.Route == OutgoingRoute.Text) return;
        var listen = Rows.Push(Texts.T("mine.listen"), _session.PreviewVoice);
        listen.IsEnabled = _session.CanPreviewVoice;
        listen.ToolTip = Texts.T("mine.listen.help");
        ToolTipService.SetShowOnDisabled(listen, true);
        Row("mine.voice", Rows.Line(Rows.Choice([.. Enumerable.Range(0, 10).Select(i => (Texts.T("mine.voice.n", i + 1), i.ToString()))], S.MyVoice.ToString(), v => { S.MyVoice = int.Parse(v); _session.MineChanged(); }, 130), listen));
    }

    // ---- reading aloud -----------------------------------------------------------------------------------------------

    void Voices()
    {
        var able = SpeechSynthesizer.Supports(S.MyLanguage);
        Row("voices.read", Rows.Toggle(S.SpeakIncoming, v => { S.SpeakIncoming = v; _session.EngineChanged(); Again(); }), able ? null : Texts.T("voices.unable", Texts.Name(S.MyLanguage)));
        if (!S.SpeakIncoming) return;
        Row("voices.output", Rows.Choice([(Texts.T("audio.default"), ""), .. AudioDevices.Outputs().Select(d => (d.Name, d.Id))], S.HeadphonesId ?? "", v => { S.HeadphonesId = v.Length > 0 ? v : null; S.Save(); _session.Refresh(); }));
        Row("voices.volume", Rows.Slide(.1, 1.5, .05, S.SpeechVolume, Percent, v => { S.SpeechVolume = v; S.Save(); }));
    }

    static string Percent(double v) => v.ToString("P0", Texts.Culture);

    // ---- Discord -----------------------------------------------------------------------------------------------------

    void DiscordSection()
    {
        Add(Rows.Text(Texts.T("discord.easy"), "Body", 0, 8));
        Row("discord.advanced", Rows.Toggle(S.DiscordByApp, v => { S.DiscordByApp = v; S.Save(); _session.Restart(); Again(); }));
        if (!S.DiscordByApp) return;
        Row("discord.appid", Rows.Input(S.DiscordApp ?? "", "123456789012345678", v =>
        {
            if (v.Length > 0 && !DiscordLink.IsClientId(v)) { _session.Tell(new("discord.badid")); return; }
            if (v == (S.DiscordApp ?? "")) return;
            (S.DiscordApp, S.Pass) = (v.Length == 0 ? null : v, null);
            _session.Tell(null);
            S.Save();
        }));
    }

    // ---- the program itself ------------------------------------------------------------------------------------------

    void General()
    {
        Row("general.language", Rows.Choice([.. Languages.All.Select(l => (l.Own, l.Code))], Texts.Language, v => { S.Language = v; S.Save(); Look.Use(S.Dark, v); }));
        Row("general.theme", Rows.Choice([(Texts.T("theme.system"), ""), (Texts.T("theme.dark"), "True"), (Texts.T("theme.light"), "False")], S.Dark?.ToString() ?? "", v => { S.Dark = v.Length == 0 ? null : bool.Parse(v); S.Save(); Look.Use(S.Dark, S.Language); }));
        Row("general.start", Rows.Toggle(S.StartAtOnce, v => { S.StartAtOnce = v; S.Save(); }));
        Heading("general.keys");
        Row("general.keys.start", Rows.Text("Ctrl + Alt + T", "Body"));
        Row("general.keys.overlay", Rows.Text("Ctrl + Alt + O", "Body"));
        Heading("general.about");
        var version = typeof(SettingsPage).Assembly.GetName().Version!;
        Row("general.version", Rows.Text(version.ToString(3), "Body"));
        Row("general.licences", Rows.Push(Texts.T("general.open"), () => Open(Path.Combine(Paths.Root, "LISANSLAR.md"))));
        Add(Rows.Line(Link("Powered by mihu", "https://huggingface.co/mihuai/turkish-stt-66m-v2"), Link("Powered by balbal", "https://github.com/erayyap/balbal")));
    }

    static Button Link(string text, string address) => Rows.Push(text, () => Open(address), "Quiet");

    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
