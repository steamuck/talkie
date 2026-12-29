using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Talkie.Views;

/// <summary>Colours, fonts and language of everything on the screen. All can change while the window is open.</summary>
public static class Look
{
    static readonly Uri Here = new("pack://application:,,,/");
    static bool _loaded;

    public static bool Dark { get; private set; } = true;
    /// <summary>Colours or language are different now.</summary>
    public static event Action? Changed;

    /// <param name="dark">Null = like Windows.</param>
    /// <param name="language">Null = the language of Windows.</param>
    public static void Use(bool? dark, string? language)
    {
        var code = language ?? Texts.OfUser;
        var night = dark ?? WindowsIsDark();
        if (_loaded && night == Dark && code == Texts.Language) return;
        var all = Application.Current.Resources;
        if (!_loaded || night != Dark) all.MergedDictionaries[0] = new() { Source = new(Here, night ? "Views/Dark.xaml" : "Views/Light.xaml") };
        // Sofia Sans writes Latin and Cyrillic; signs come from the font Windows uses in that country.
        var signs = code switch { "zh" => "Microsoft YaHei UI", "ja" => "Yu Gothic UI", "ko" => "Malgun Gothic", _ => "Segoe UI" };
        all["Face"] = new FontFamily(Here, $"./Fonts/#Sofia Sans, {signs}");
        // Titles are narrow, but not between signs of full width.
        all["Narrow"] = code is "zh" or "ja" or "ko" ? FontStretches.Normal : FontStretches.ExtraCondensed;
        (_loaded, Dark) = (true, night);
        Texts.Use(code);
        Changed?.Invoke();
    }

    static bool WindowsIsDark() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static T Find<T>(string key) => (T)Application.Current.FindResource(key);

    /// <summary>Sets a colour that follows the theme.</summary>
    public static T With<T>(this T element, DependencyProperty property, string brush) where T : FrameworkElement
    {
        element.SetResourceReference(property, brush);
        return element;
    }

    /// <summary>Titles are written in capitals where the script has them. A name does not get a Turkish İ.</summary>
    public static string Capitals(string text) => Texts.Culture.TextInfo.ToUpper(text.Replace("Discord", "DISCORD"));
}

/// <summary>The texts as something the window can bind to.</summary>
public sealed class TextSource : INotifyPropertyChanged
{
    public static TextSource Now { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    TextSource() => Texts.Changed += () => PropertyChanged?.Invoke(this, new(Binding.IndexerName));
    public string this[string key] => Texts.T(key);
}

/// <summary>A text by its key, in XAML. Follows the language of the window.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension(string key) : MarkupExtension
{
    public bool Upper { get; set; }
    public override object ProvideValue(IServiceProvider services) => new Binding($"[{key}]") { Source = TextSource.Now, Converter = Upper ? Capitals.Now : null, Mode = BindingMode.OneWay }.ProvideValue(services);
}

public sealed class Capitals : IValueConverter
{
    public static Capitals Now { get; } = new();
    public object Convert(object value, Type target, object parameter, CultureInfo culture) => Look.Capitals(value?.ToString() ?? "");
    public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True, a text or a thing: shown. Anything else: gone. With the parameter "not" the other way round.</summary>
public sealed class Shown : IValueConverter
{
    public static Shown Now { get; } = new();
    public object Convert(object value, Type target, object parameter, CultureInfo culture) => value is bool b ? Show(b ^ parameter is "not") : Show(value is not null and not "" ^ parameter is "not");
    public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
    public static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>What the control templates know beyond WPF's own properties.</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(Geometry), typeof(Ui));
    public static Geometry? GetIcon(DependencyObject o) => (Geometry?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, Geometry? v) => o.SetValue(IconProperty, v);

    /// <summary>Ground while the mouse is over it.</summary>
    public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached("Hover", typeof(Brush), typeof(Ui));
    public static Brush? GetHover(DependencyObject o) => (Brush?)o.GetValue(HoverProperty);
    public static void SetHover(DependencyObject o, Brush? v) => o.SetValue(HoverProperty, v);

    /// <summary>What an empty input box asks for.</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui));
    public static string? GetHint(DependencyObject o) => (string?)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string? v) => o.SetValue(HintProperty, v);
}
