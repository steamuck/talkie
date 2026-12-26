using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Talkie.Models;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>All choices on one scrolling page. Every change is saved and applied at once.</summary>
public sealed class SettingsPage : UserControl
{
    readonly Session _session;
    readonly OverlayWindow _overlay;
    /// <summary>The user wants a model that was skipped.</summary>
    public event Action? ModelsWanted;
    readonly StackPanel _root = new() { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(30, 24, 30, 40) };
    Settings S => _session.Settings;

    public SettingsPage(Session session, OverlayWindow overlay)
    {
        (_session, _overlay) = (session, overlay);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _root, Focusable = false };
        IsVisibleChanged += (_, _) => { if (IsVisible) Build(); };
    }

    void Apply() { S.Save(); _session.Refresh(); }
    void Reload() { S.Save(); _session.ReloadEngine(); }
    void Look() { S.Save(); _overlay.ApplyLook(); }

    void Build()
    {
        _root.Children.Clear();
        var languages = Languages.All.Select(l => (l.Name, l.Code)).ToArray();

        Section("Diller");
        Row("Bana şu dilde göster", "Herkesin sözü bu dile çevrilir.", Choice(languages, S.MyLanguage, v => { S.MyLanguage = v; Expect(v); }));
        Row("Kanalda konuşulan diller", "Az dil seçmek hatayı azaltır. Türkçe, Rusça ve İngilizce en iyi anlaşılan dillerdir; başka bir dil eklemek ayrı bir model ister.", null);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var l in Languages.All)
        {
            var chip = new ToggleButton { Content = l.Name, IsChecked = S.Expected.Contains(l.Code), Style = Res<Style>("Chip") };
            void Changed()
            {
                if (chip.IsChecked == true) S.Expected.Add(l.Code); else S.Expected.Remove(l.Code);
                if (S.Expected.Count == 0) { S.Expected.Add(S.MyLanguage); Build(); }
                Reload();
            }
            chip.Checked += (_, _) => Changed();
            chip.Unchecked += (_, _) => Changed();
            chips.Children.Add(chip);
        }
        _root.Children.Add(chips);

        Section("Altyazı penceresi");
        Row("Özgün cümleyi de göster", null, Toggle(S.ShowOriginal, v => { S.ShowOriginal = v; Look(); }));
        Row("Yazı boyutu", null, Slide(14, 38, 1, S.OverlayFont, v => $"{v:0}", v => { S.OverlayFont = v; Look(); }));
        Row("Arka plan koyuluğu", null, Slide(0, 1, .02, S.OverlayShade, v => $"%{v * 100:0}", v => { S.OverlayShade = v; Look(); }));
        Row("En çok satır", null, Slide(1, 8, 1, S.OverlayLines, v => $"{v:0}", v => { S.OverlayLines = (int)v; S.Save(); }));
        Row("Ekranda kalma süresi", null, Slide(2, 20, 1, S.OverlaySeconds, v => $"{v:0} sn", v => { S.OverlaySeconds = v; S.Save(); }));
        Row("Yeri ve boyutu", "Oyun kenarlıksız pencere kipinde olmalı. Tam ekran kipi hiçbir pencereyi üste almaz.", Push("Yerleştir", _overlay.BeginPlacing));

        Section("Onları sesli dinle");
        Row("Çevirileri kulaklığıma oku", "Her kişi farklı bir sesle konuşur.", Toggle(S.SpeakIncoming, v => { S.SpeakIncoming = v; Reload(); Build(); }));
        if (S.SpeakIncoming)
        {
            Row("Çıkış aygıtı", null, Choice([("Varsayılan", ""), .. AudioDevices.Outputs().Select(d => (d.Name, d.Id))], S.HeadphonesId ?? "", v => { S.HeadphonesId = v.Length > 0 ? v : null; Apply(); }));
            Row("Ses düzeyi", null, Slide(.1, 1.5, .05, S.SpeechVolume, v => $"%{v * 100:0}", v => { S.SpeechVolume = v; S.Save(); }));
        }

        Section("Benim sesim");
        void Mine() { _session.MineChanged(S.Route != OutgoingRoute.Text); Build(); }
        Row("Discord'da sözlerimi çevir", "Ekranını paylaşırken karşındakiler seni kendi dillerinde okur. Discord'da kendini susturursan Talkie de dinlemez.", Toggle(S.TranslateMeInCalls, v => { S.TranslateMeInCalls = v; Mine(); }));
        Row("Masaüstü kipinde sözlerimi çevir", "Oyun ya da başka bir görüşme sırasında. Tek başına video izlerken kapalı kalsın.", Toggle(S.TranslateMe, v => { S.TranslateMe = v; Mine(); }));
        if (S.TranslateMe || S.TranslateMeInCalls)
        {
            Row("Hangi dilde yazılsın", S.FollowTheirs ? "Kimin ne konuştuğu duyuldukça seçilir. İki dil konuşuluyorsa ikisi alt alta yazılır." : null, Choice([("Karşımdakilerin dili", "auto"), .. languages], S.FollowTheirs ? "auto" : S.TheirLanguage, v =>
            {
                S.FollowTheirs = v == "auto";
                if (S.FollowTheirs) { Apply(); Build(); return; }
                S.TheirLanguage = v;
                Expect(v);
                Build();
            }));
            if (S.FollowTheirs) Row("Daha kimse konuşmadıysa", null, Choice(languages, S.TheirLanguage, v => { S.TheirLanguage = v; Expect(v); }));
            Row("Altyazıda adım", "Boş bırakırsan gelişmiş bağlantıda Discord'daki adın, yoksa Sen yazar.", Input(S.MyName ?? "", v => { S.MyName = v.Length > 0 ? v : null; Apply(); }));
            Row("Çeviri nereye gitsin", S.Route switch
            {
                OutgoingRoute.Cable => AudioDevices.Cable() is { } c ? $"Oyunda ya da Discord'da mikrofon olarak {c.Microphone} seç." : "Sanal kablo yok. VB-CABLE vb-audio.com/Cable adresinden ücretsiz kurulur.",
                _ => "Karşındakiler, paylaştığın ekrandan okur.",
            }, Choice([("Yalnızca ekranda", "Text"), ("Sanal mikrofona", "Cable")], S.Route.ToString(), v => { S.Route = Enum.Parse<OutgoingRoute>(v); Reload(); Apply(); Build(); }));
            Row("Mikrofon", null, Choice([("Varsayılan", ""), .. AudioDevices.Inputs().Select(d => (d.Name, d.Id))], S.MicrophoneId ?? "", v => { S.MicrophoneId = v.Length > 0 ? v : null; _session.MineChanged(microphone: true); }));
            if (S.Route != OutgoingRoute.Text)
            {
                var voices = new StackPanel { Orientation = Orientation.Horizontal };
                voices.Children.Add(Choice([.. Enumerable.Range(0, 10).Select(i => ($"Ses {i + 1}", i.ToString()))], S.MyVoice.ToString(), v => { S.MyVoice = int.Parse(v); Apply(); }, 110));
                var listen = Push("Dinle", _session.PreviewVoice);
                listen.Margin = new Thickness(8, 0, 0, 0);
                listen.IsEnabled = _session.CanPreviewVoice;
                listen.ToolTip = "Talkie çalışırken dinleyebilirsin";
                ToolTipService.SetShowOnDisabled(listen, true);
                voices.Children.Add(listen);
                Row("Ses", null, voices);
            }
        }

        Section("Performans");
        Row("Çalışma yeri", "Otomatik, bilgisayarı ölçüp en uygununu seçer.", Choice([("Otomatik", "Auto"), ("Ekran kartı", "Gpu"), ("Yalnızca işlemci", "Cpu")], S.Device.ToString(), v => { S.Device = Enum.Parse<DeviceChoice>(v); Reload(); }));
        var hasQuality = new ModelStore(Paths.Root).Has(ModelStore.Parts.First(p => p.Target == "quality.gguf"));
        Row("Biten cümleyi cilala", hasQuality ? "Cümle bitince daha doğal bir çeviriyle değişir. Yaklaşık 2 GB ekran kartı belleği kullanır." : "Cilalama modeli indirilmemiş.", hasQuality
            ? Choice([("Otomatik", "Auto"), ("Her zaman", "On"), ("Kapalı", "Off")], S.Polish.ToString(), v => { S.Polish = Enum.Parse<PolishChoice>(v); Reload(); })
            : Push("İndir", () => ModelsWanted?.Invoke()));

        Section("Discord");
        Row("Gelişmiş bağlantı", "Çoğu kişiye gerekmez. Üst üste konuşanları tam ayırır, ama Discord'un geliştirici sayfasında kendi uygulamanı oluşturman gerekir. Adımlar KULLANIM.md dosyasında.", Toggle(S.DiscordByApp, v => { S.DiscordByApp = v; S.Save(); Build(); if (S.Mode == AppMode.Discord) _session.Restart(); }));
        if (!S.DiscordByApp) { Shortcuts(); Credits(); return; }
        Row("Application ID", "Discord'un sorusunu Yetkilendir ile onaylaman gerekir. Uygulama, Discord'da açık olan hesapla oluşturulmuş olmalı.", Input(S.DiscordApp ?? "", v =>
        {
            if (v.Length > 0 && !DiscordLink.IsClientId(v)) { _session.Tell("Application ID 17-20 rakamdan oluşur."); return; }
            if (v == (S.DiscordApp ?? "")) return;
            (S.DiscordApp, S.Pass) = (v.Length == 0 ? null : v, null);
            _session.Tell("");
            S.Save();
        }));
        Row("Sesleri sağa sola yerleştir", "Aynı anda konuşanlar böyle ayrılır. Discord'da herkesi hafifçe farklı bir yönden duyarsın. Kapatırsan üst üste konuşmalar karışır.", Toggle(S.SpreadVoices, v => { S.SpreadVoices = v; S.Save(); if (S.Mode == AppMode.Discord) _session.Restart(); }));

        Shortcuts();
        Credits();
    }

    void Shortcuts()
    {
        Section("Kısayollar");
        Row("Başlat / durdur", null, new TextBlock { Text = "Ctrl + Alt + T", Foreground = Res<Brush>("Dim") });
        Row("Altyazıyı aç / kapat", null, new TextBlock { Text = "Ctrl + Alt + O", Foreground = Res<Brush>("Dim") });
    }

    void Credits()
    {
        Section("Hakkında");
        Row("Powered by mihu", "Türkçe konuşma tanıma mihu modeliyle, Rusça ve İngilizce GigaAM ile çalışır. Tüm lisanslar LISANSLAR.md dosyasında.", null);
    }

    void Expect(string language)
    {
        if (S.Expected.Contains(language)) { Apply(); return; }
        S.Expected.Add(language);
        Reload();
        Apply();
        Build();
    }

    T Res<T>(string key) => (T)FindResource(key);

    void Section(string title) => _root.Children.Add(new TextBlock { Text = title, Style = Res<Style>("Heading"), Margin = new Thickness(0, _root.Children.Count == 0 ? 0 : 26, 0, 6) });

    void Row(string label, string? help, FrameworkElement? control)
    {
        var g = new Grid { MinHeight = 38, Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        if (help != null) text.Children.Add(new TextBlock { Text = help, Style = Res<Style>("Body"), FontSize = 12, Foreground = Res<Brush>("Faint"), LineHeight = 17 });
        g.Children.Add(text);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(control, label);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
        }
        _root.Children.Add(g);
    }

    CheckBox Toggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Style = Res<Style>("Switch") };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    ComboBox Choice((string Text, string Value)[] items, string value, Action<string> set, double width = 230)
    {
        var c = new ComboBox { Width = width };
        foreach (var (text, _) in items) c.Items.Add(text);
        c.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Value == value));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(items[c.SelectedIndex].Value); };
        return c;
    }

    FrameworkElement Slide(double min, double max, double step, double value, Func<double, string> show, Action<double> set)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var s = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 2, TickFrequency = step, IsSnapToTickEnabled = true, Value = value, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = show(value), Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Res<Brush>("Dim"), Margin = new Thickness(12, 0, 0, 0) };
        s.ValueChanged += (_, e) => { t.Text = show(e.NewValue); set(e.NewValue); };
        p.Children.Add(s);
        p.Children.Add(t);
        return p;
    }

    Button Push(string text, Action act)
    {
        var b = new Button { Content = text, Style = Res<Style>("Quiet") };
        b.Click += (_, _) => act();
        return b;
    }

    TextBox Input(string value, Action<string> set)
    {
        var t = new TextBox { Text = value, Width = 230 };
        t.LostFocus += (_, _) => set(t.Text.Trim());
        return t;
    }
}
