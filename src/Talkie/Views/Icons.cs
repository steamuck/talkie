using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Talkie.Views;

/// <summary>Line drawings on a field of 24 × 24, from Lucide (ISC); the Discord sign from Simple Icons (CC0).</summary>
static partial class Icons
{
    static readonly Dictionary<string, string> Data = new()
    {
        ["globe"] = "M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0zM12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0 -20M2 12h20",
        ["moon"] = "M12 3a6 6 0 0 0 9 9 9 9 0 1 1 -9 -9z",
        ["sun"] = "M8 12a4 4 0 1 0 8 0a4 4 0 1 0 -8 0zM12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41",
        ["mic"] = "M12 2a3 3 0 0 0 -3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0 -3 -3zM19 10v2a7 7 0 0 1 -14 0v-2M12 19v3",
        ["monitor"] = "M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2v-10a2 2 0 0 1 2 -2zM8 21h8M12 17v4",
        ["captions"] = "M5 5h14a2 2 0 0 1 2 2v10a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-10a2 2 0 0 1 2 -2zM7 15h4M15 15h2M7 11h2M13 11h4",
        ["copy"] = "M10 8h10a2 2 0 0 1 2 2v10a2 2 0 0 1 -2 2h-10a2 2 0 0 1 -2 -2v-10a2 2 0 0 1 2 -2zM4 16c-1.1 0 -2 -.9 -2 -2V4c0 -1.1 .9 -2 2 -2h10c1.1 0 2 .9 2 2",
        ["save"] = "M21 15v4a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2v-4M7 10l5 5 5 -5M12 15V3",
        ["trash"] = "M3 6h18M19 6v14c0 1 -1 2 -2 2H7c-1 0 -2 -1 -2 -2V6M8 6V4c0 -1 1 -2 2 -2h4c1 0 2 1 2 2v2",
        ["check"] = "M20 6 9 17l-5 -5",
        ["plus"] = "M5 12h14M12 5v14",
        ["close"] = "M18 6 6 18M6 6l12 12",
        ["down"] = "M6 9l6 6 6 -6",
        ["languages"] = "M5 8l6 6M4 14l6 -6 2 -3M2 5h12M7 2h1M22 22l-5 -10 -5 10M14 18h6",
        ["info"] = "M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0zM12 16v-4M12 8h.01",
        ["alert"] = "M21.73 18l-8 -14a2 2 0 0 0 -3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73 -3M12 9v4M12 17h.01",
        ["gauge"] = "M12 14l4 -4M3.34 19a10 10 0 1 1 17.32 0",
        ["volume"] = "M11 5 6 9H2v6h4l5 4zM15.54 8.46a5 5 0 0 1 0 7.07M19.07 4.93a10 10 0 0 1 0 14.14",
        ["play"] = "M6 3l14 9 -14 9z",
        ["stop"] = "M7 5h10a2 2 0 0 1 2 2v10a2 2 0 0 1 -2 2h-10a2 2 0 0 1 -2 -2v-10a2 2 0 0 1 2 -2z",
        ["move"] = "M5 9l-3 3 3 3M9 5l3 -3 3 3M15 19l-3 3 -3 -3M19 9l3 3 -3 3M2 12h20M12 2v20",
        ["user"] = "M7 8a5 5 0 1 0 10 0a5 5 0 1 0 -10 0zM20 21a8 8 0 0 0 -16 0",
        ["back"] = "M12 19l-7 -7 7 -7M19 12H5",
        ["discord"] = "M20.317 4.3698a19.7913 19.7913 0 0 0 -4.8851 -1.5152 .0741 .0741 0 0 0 -.0785 .0371c-.211 .3753 -.4447 .8648 -.6083 1.2495 -1.8447 -.2762 -3.68 -.2762 -5.4868 0 -.1636 -.3933 -.4058 -.8742 -.6177 -1.2495a.077 .077 0 0 0 -.0785 -.037 19.7363 19.7363 0 0 0 -4.8852 1.515 .0699 .0699 0 0 0 -.0321 .0277C.5334 9.0458 -.319 13.5799 .0992 18.0578a.0824 .0824 0 0 0 .0312 .0561c2.0528 1.5076 4.0413 2.4228 5.9929 3.0294a.0777 .0777 0 0 0 .0842 -.0276c.4616 -.6304 .8731 -1.2952 1.226 -1.9942a.076 .076 0 0 0 -.0416 -.1057c-.6528 -.2476 -1.2743 -.5495 -1.8722 -.8923a.077 .077 0 0 1 -.0076 -.1277c.1258 -.0943 .2517 -.1923 .3718 -.2914a.0743 .0743 0 0 1 .0776 -.0105c3.9278 1.7933 8.18 1.7933 12.0614 0a.0739 .0739 0 0 1 .0785 .0095c.1202 .099 .246 .1981 .3728 .2924a.077 .077 0 0 1 -.0066 .1276 12.2986 12.2986 0 0 1 -1.873 .8914 .0766 .0766 0 0 0 -.0407 .1067c.3604 .698 .7719 1.3628 1.225 1.9932a.076 .076 0 0 0 .0842 .0286c1.961 -.6067 3.9495 -1.5219 6.0023 -3.0294a.077 .077 0 0 0 .0313 -.0552c.5004 -5.177 -.8382 -9.6739 -3.5485 -13.6604a.061 .061 0 0 0 -.0312 -.0286zM8.02 15.3312c-1.1825 0 -2.1569 -1.0857 -2.1569 -2.419 0 -1.3332 .9555 -2.4189 2.157 -2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332 -.9555 2.4189 -2.1569 2.4189zm7.9748 0c-1.1825 0 -2.1569 -1.0857 -2.1569 -2.419 0 -1.3332 .9554 -2.4189 2.1569 -2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332 -.946 2.4189 -2.1568 2.4189z",
    };
    static readonly Dictionary<string, Geometry> Drawn = [];
    static readonly Dictionary<string, ImageSource?> Programs = new(StringComparer.OrdinalIgnoreCase);

    public static Geometry Get(string name)
    {
        if (Drawn.TryGetValue(name, out var g)) return g;
        g = Geometry.Parse(Data[name]);
        g.Freeze();
        return Drawn[name] = g;
    }

    /// <summary>Drawings that are areas, not lines.</summary>
    public static bool Solid(string name) => name is "discord" or "play" or "stop";

    [LibraryImport("user32", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PrivateExtractIcons(string file, int index, int width, int height, out nint icon, out uint id, uint count, uint flags);
    [LibraryImport("user32")] private static partial int DestroyIcon(nint icon);

    /// <summary>The sign of a program, or null if it has none.</summary>
    public static ImageSource? Of(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (Programs.TryGetValue(path, out var known)) return known;
        ImageSource? image = null;
        if (PrivateExtractIcons(path, 0, 48, 48, out var icon, out _, 1, 0) is > 0 and < uint.MaxValue && icon != 0)
        {
            image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            DestroyIcon(icon);
        }
        return Programs[path] = image;
    }
}

/// <summary>A drawing by its name, in XAML.</summary>
[MarkupExtensionReturnType(typeof(Geometry))]
public sealed class IconExtension(string name) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => Icons.Get(name);
}
