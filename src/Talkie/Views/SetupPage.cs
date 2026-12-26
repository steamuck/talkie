using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Talkie.Models;

namespace Talkie.Views;

/// <summary>First start: fetches the models by itself, the required ones first. Can be interrupted and continues where it stopped.</summary>
public sealed class SetupPage : UserControl
{
    sealed class PartRow(ModelPart part, CheckBox box, ProgressBar bar, TextBlock state)
    {
        public ModelPart Part => part;
        public CheckBox Box => box;
        public ProgressBar Bar => bar;
        public TextBlock State => state;
    }

    readonly ModelStore _store;
    readonly List<PartRow> _rows = [];
    readonly Button _go;
    readonly TextBlock _error;
    readonly Func<bool> _usable;
    CancellationTokenSource? _running;
    bool _enough;

    public event Action? Done;

    public SetupPage(ModelStore store, IReadOnlyCollection<string> spoken)
    {
        _store = store;
        _usable = () => !store.Missing(spoken).Any();
        T Res<T>(string key) => (T)Application.Current.FindResource(key);
        var root = new StackPanel { MaxWidth = 560, Margin = new Thickness(30, 28, 30, 30), VerticalAlignment = VerticalAlignment.Center };
        root.Children.Add(new TextBlock { Text = "İlk kurulum", Style = Res<Style>("Heading"), FontSize = 26 });
        root.Children.Add(new TextBlock { Text = "Konuşmalar bu bilgisayarda çevrilir, hiçbir ses dışarı gitmez. Bunun için modeller bir kez, kendiliğinden indirilir.", Style = Res<Style>("Body"), FontSize = 14, LineHeight = 21, Margin = new Thickness(0, 8, 0, 18) });
        var needed = store.Missing(spoken).ToHashSet();
        foreach (var part in ModelStore.Parts)
        {
            var have = store.Has(part);
            var g = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new());
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            g.RowDefinitions.Add(new());
            g.RowDefinitions.Add(new());
            var box = new CheckBox { IsChecked = have || needed.Contains(part) || part.Target == "tts" || part.Target == "quality.gguf" && Talkie.Engine.Hardware.FitsPolish(), IsEnabled = !have && !needed.Contains(part), Style = Res<Style>("Switch"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, part.Name);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = part.Name, FontSize = 15, FontFamily = Res<FontFamily>("Label") });
            text.Children.Add(new TextBlock { Text = part.Target switch { "quality.gguf" => $"{part.Purpose} · en az 6 GB bellekli ekran kartı ister", ModelStore.Broad => $"{part.Purpose} · yalnızca Türkçe, Rusça ve İngilizce dışındaki diller için", _ => part.Purpose }, Style = Res<Style>("Body"), FontSize = 12, Foreground = Res<Brush>("Faint") });
            var state = new TextBlock { Text = have ? "Hazır" : Size(part.Size), Foreground = Res<Brush>("Dim"), VerticalAlignment = VerticalAlignment.Center };
            var bar = new ProgressBar { Height = 4, Maximum = 1, Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Hidden };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(state, 2);
            Grid.SetRow(bar, 1);
            Grid.SetColumnSpan(bar, 3);
            g.Children.Add(box); g.Children.Add(text); g.Children.Add(state); g.Children.Add(bar);
            root.Children.Add(g);
            _rows.Add(new(part, box, bar, state));
        }
        _error = new TextBlock { Style = Res<Style>("Body"), Foreground = Res<Brush>("Alarm"), Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(_error);
        _go = new Button { Content = "İndir ve kur", Style = Res<Style>("Primary"), HorizontalAlignment = HorizontalAlignment.Left };
        _go.Click += async (_, _) => { if (_running != null) { _enough = _usable(); _running.Cancel(); } else await Run(); };
        root.Children.Add(_go);
        root.Children.Add(new TextBlock { Text = "Türkçe konuşma: Powered by mihu. Bu model ve canlı çeviri modeli VoxNexus kişisel kullanımda ücretsizdir, ticari kullanım kayıt isteyebilir.", Style = Res<Style>("Body"), FontSize = 12, Foreground = Res<Brush>("Faint"), Margin = new Thickness(0, 16, 0, 0) });
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Loaded += async (_, _) => { if (_running == null) await Run(); };
        Unloaded += (_, _) => _running?.Cancel();
    }

    const string Skip = "Kalanı atla ve başla";

    static string Size(long bytes) => bytes > 1 << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes >> 20} MB";

    async Task Run()
    {
        _error.Text = "";
        _go.Content = _usable() ? Skip : "Durdur";
        _running = new CancellationTokenSource();
        try
        {
            foreach (var row in _rows)
            {
                if (row.Box.IsChecked != true || _store.Has(row.Part)) continue;
                row.Bar.Visibility = Visibility.Visible;
                await _store.Download(row.Part, new Progress<(long Done, long Total, string Step)>(p =>
                {
                    row.Bar.Value = (double)p.Done / p.Total;
                    row.State.Text = p.Done < p.Total ? $"{Size(p.Done)} / {Size(p.Total)}" : p.Step;
                }), _running.Token);
                row.State.Text = "Hazır";
                row.Bar.Visibility = Visibility.Hidden;
                if (_usable()) _go.Content = Skip;
            }
            Done?.Invoke();
        }
        catch (OperationCanceledException) when (_enough) { Done?.Invoke(); }
        catch (OperationCanceledException) { _error.Text = "Durduruldu. Kaldığı yerden devam eder."; }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException) { _error.Text = "İndirilemedi: " + e.Message; }
        finally { _running.Dispose(); _running = null; _go.Content = "Devam et"; }
    }
}
