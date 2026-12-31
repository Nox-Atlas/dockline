using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Dockline;

/// <summary>The colours of the two Windows themes; the styles themselves are in Theme.xaml.</summary>
static class Theme
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static bool Dark { get; private set; }

    public static bool SystemIsDark =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static void Apply(Application app, bool dark)
    {
        Dark = dark;
        using var styles = typeof(Theme).Assembly.GetManifestResourceStream("Theme.xaml")!;
        var resources = (ResourceDictionary)XamlReader.Load(styles);
        foreach (var (name, light, night) in new[]
        {
            ("Bg", "#EEF2F5", "#0A0F17"), ("Card", "#FFFFFF", "#131B27"), ("Soft", "#F5F7F9", "#0F1621"),
            ("Ink", "#0E1726", "#EAF0F7"), ("Mute", "#4E5B72", "#A3B1C6"), ("Line", "#DDE3EA", "#243044"),
            ("Acc", "#0B6E6E", "#4FD1C5"), ("On", "#FFFFFF", "#06201E"), ("Tint", "#DDF1EF", "#12312F"),
            ("Hot", "#B42318", "#FF8A80")
        })
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
            brush.Freeze();
            resources[name] = brush;
        }
        resources["Font"] = new FontFamily(new Uri("pack://application:,,,/Dockline;component/Assets/"), "./#Dockline Sans");
        app.Resources = resources;
    }

    /// <summary>Gives the title bar the colour of the theme.</summary>
    public static void TitleBar(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var on = Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref on, sizeof(int));
        };
    }
}
