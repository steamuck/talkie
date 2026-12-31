using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Talkie.Model;

namespace Talkie.Views;

/// <summary>What the pages of choices are made of: a name, an explanation and a control.</summary>
static class Rows
{
    public static TextBlock Text(string text, string style, double top = 0, double bottom = 0) => new() { Text = text, Style = Look.Find<Style>(style), Margin = new(0, top, 0, bottom) };

    /// <summary>A step of a short instruction, numbered like in the guide on the website.</summary>
    public static FrameworkElement Step(int number, string text)
    {
        var badge = new Border { Width = 28, Height = 28, CornerRadius = new(8), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Top }.With(Border.BackgroundProperty, "Surface2").With(Border.BorderBrushProperty, "Line");
        badge.Child = new TextBlock { Text = number.ToString("00"), FontSize = 12.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.With(TextBlock.ForegroundProperty, "Muted");
        var words = new TextBlock { Text = text, FontSize = 16, LineHeight = 23, TextWrapping = TextWrapping.Wrap, Margin = new(14, 2, 0, 0) }.With(TextBlock.ForegroundProperty, "Ink2");
        var row = new DockPanel { Margin = new(0, 0, 0, 14) };
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        row.Children.Add(words);
        return row;
    }

    public static Grid Row(string label, string? help, FrameworkElement? control)
    {
        var g = new Grid { MinHeight = 44, Margin = new(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new());
        g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 28, 0) };
        text.Children.Add(new TextBlock { Text = label, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (help != null) text.Children.Add(Text(help, "Small", 2));
        g.Children.Add(text);
        if (control == null) return g;
        control.VerticalAlignment = VerticalAlignment.Center;
        // Screen readers say what the switch is for. Buttons have words of their own.
        foreach (var c in control is Panel p ? p.Children.OfType<FrameworkElement>() : [control]) if (c is Control and not Button) AutomationProperties.SetName(c, label);
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// <summary>Mouse, keys and screen readers alike: the last ones change a switch without a click.</summary>
    public static T Follow<T>(this T box, Action<bool> set) where T : ToggleButton
    {
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        return box;
    }

    public static CheckBox Toggle(bool value, Action<bool> set) => new CheckBox { IsChecked = value, Style = Look.Find<Style>("Switch") }.Follow(set);

    public static ComboBox Choice((string Text, string Value)[] items, string value, Action<string> set, double width = 250)
    {
        var c = new ComboBox { Width = width, ItemsSource = items.Select(i => i.Text).ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Value == value)) };
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(items[c.SelectedIndex].Value); };
        return c;
    }

    public static FrameworkElement Slide(double min, double max, double step, double value, Func<double, string> show, Action<double> set)
    {
        var s = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 2, TickFrequency = step, IsSnapToTickEnabled = true, Value = value, Width = 190, VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = show(value), Width = 50, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 14, FontWeight = FontWeights.SemiBold }.With(TextBlock.ForegroundProperty, "Muted");
        t.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        s.ValueChanged += (_, e) => { t.Text = show(e.NewValue); set(e.NewValue); };
        return Line(s, t);
    }

    /// <summary>What the next items of a menu are about.</summary>
    public static MenuItem Title(string key) => new() { Header = new TextBlock { Text = Texts.T(key), FontSize = 12.5, FontWeight = FontWeights.SemiBold }, IsEnabled = false };

    /// <summary>A person in a menu.</summary>
    public static MenuItem Pick(Person p, bool on, Action act)
    {
        var name = new TextBlock { Text = p.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new(9, 0, 0, 0), MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Avatar { Person = p, Tint = p.Tint, Initial = p.Initial, Width = 28, Height = 28, Margin = new(-3, 0, 0, 0) }, name } };
        var item = new MenuItem { Header = row, IsChecked = on };
        AutomationProperties.SetName(item, p.Label);
        item.Click += (_, _) => act();
        return item;
    }

    public static StackPanel Line(params UIElement[] parts)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var x in parts)
        {
            if (p.Children.Count > 0 && x is FrameworkElement f) f.Margin = new(8, 0, 0, 0);
            p.Children.Add(x);
        }
        return p;
    }

    public static Button Push(string text, Action act, string style = "Ghost")
    {
        var b = new Button { Content = text, Style = Look.Find<Style>(style) };
        b.Click += (_, _) => act();
        return b;
    }

    public static TextBox Input(string value, string hint, Action<string> set)
    {
        var t = new TextBox { Text = value, Width = 250 };
        Ui.SetHint(t, hint);
        t.LostFocus += (_, _) => set(t.Text.Trim());
        return t;
    }

    public static WrapPanel Chips(IEnumerable<(string Text, bool On, Action<bool> Set)> chips)
    {
        var p = new WrapPanel();
        foreach (var (text, on, set) in chips) p.Children.Add(new ToggleButton { Content = text, IsChecked = on, Style = Look.Find<Style>("Chip") }.Follow(set));
        return p;
    }

    /// <summary>Automatic, or as many of the expected languages as the user likes.</summary>
    public static WrapPanel Into(Model.Session session, Action? after = null)
    {
        var (s, chosen) = (session.Settings, session.Settings.Chosen);
        (string, bool, Action<bool>) Chip(string text, bool on, string? language) => (text, on, _ => { session.TranslateMeInto(language); after?.Invoke(); });
        return Chips([Chip(Texts.T("extra.Auto"), chosen.Length == 0, null), .. s.Choices.Select(l => Chip(Texts.Name(l), chosen.Contains(l), l))]);
    }

    /// <summary>A large button for one of several ways, with room for an explanation.</summary>
    public static RadioButton Tile(string group, bool on, Action choose, params UIElement[] parts)
    {
        var p = new StackPanel();
        foreach (var x in parts) p.Children.Add(x);
        var b = new RadioButton { GroupName = group, IsChecked = on, Style = Look.Find<Style>("Tile"), Content = p };
        b.Checked += (_, _) => choose();
        return b;
    }

    public static Path Drawing(string icon, string brush = "Muted", double size = 18)
    {
        var p = new Path { Data = Icons.Get(icon), Style = Look.Find<Style>("Drawing"), Width = size, Height = size };
        return Icons.Solid(icon) ? p.With(Shape.FillProperty, brush) : p.With(Shape.StrokeProperty, brush);
    }

    public static Border Rule() => new Border { Height = 1, Margin = new(0, 8, 0, 8) }.With(Border.BackgroundProperty, "Line");
}
