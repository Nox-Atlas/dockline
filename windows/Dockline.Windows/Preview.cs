#if PREVIEW
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Dockline;

/// <summary>Test build only: draws each page with sample data into PNG files.</summary>
static class Preview
{
    public static void Run(string folder)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var dark in new[] { false, true })
        {
            Theme.Apply(app, dark);
            foreach (var page in new[] { "messages", "notifications", "calls", "apps", "screen", "settings" })
            {
                var window = new MainWindow(Settings.Load()) { Left = -4000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                window.Demo(page);
                Save(window, Path.Combine(folder, $"{page}-{(dark ? "dark" : "light")}.png"));
                window.Hide();
            }
            var call = new CallWindow(() => { }, () => { }) { ShowInTaskbar = false };
            call.Update("ringing", "Yassine");
            call.Show();
            Save(call, Path.Combine(folder, $"call-{(dark ? "dark" : "light")}.png"));
            call.Close();
        }
        app.Shutdown();
    }

    private static void Save(Window window, string path)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            drawing.DrawRectangle(window.Background, null, area);
            drawing.DrawRectangle(new VisualBrush(root), null, area);
        }
        var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
#endif
