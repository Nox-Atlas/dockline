using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dockline;

/// <summary>The phone's screen, view only.</summary>
sealed class ScreenView : Grid
{
    private readonly Action<JsonObject> send;
    private readonly Func<int> bitrate;
    private readonly Func<bool> connected;
    private readonly Image picture = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock waiting = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Width = 260, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White };
    private readonly Border frame = new() { Background = new SolidColorBrush(Color.FromRgb(5, 7, 11)), CornerRadius = new CornerRadius(34), Padding = new Thickness(9), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button start = new() { Content = "Démarrer le partage" };
    private readonly Button halt = new() { Content = "Arrêter le partage" };
    private readonly TextBlock info = new();
    private readonly BlockingCollection<byte[]> frames = new();
    private WriteableBitmap? bitmap;
    private bool wanted;
    private bool sharing;

    public ScreenView(Action<JsonObject> send, Func<int> bitrate, Func<bool> connected)
    {
        this.send = send;
        this.bitrate = bitrate;
        this.connected = connected;
        Margin = new Thickness(32, 24, 32, 24);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        var inside = new Grid { MinWidth = 300 };
        inside.Children.Add(picture);
        inside.Children.Add(waiting);
        frame.Child = inside;
        Children.Add(frame);

        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 0, 0) };
        SetColumn(side, 1);
        var title = new TextBlock { Text = "Écran du téléphone" };
        title.SetResourceReference(StyleProperty, "Title");
        var help = new TextBlock { Text = "Affichage seul : touche le téléphone pour agir.", Margin = new Thickness(0, 6, 0, 14) };
        help.SetResourceReference(StyleProperty, "Hint");
        side.Children.Add(title);
        side.Children.Add(help);
        start.SetResourceReference(StyleProperty, "Primary");
        halt.SetResourceReference(StyleProperty, "Danger");
        side.Children.Add(start);
        info.SetResourceReference(StyleProperty, "Hint");
        var note = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(14), Child = info, Margin = new Thickness(0, 4, 0, 8) };
        note.SetResourceReference(Border.BackgroundProperty, "Tint");
        info.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        side.Children.Add(note);
        side.Children.Add(halt);
        Children.Add(side);

        start.Click += (_, _) => Start();
        halt.Click += (_, _) => Stop();
        Show("Démarre le partage pour voir le téléphone ici.");
        Refresh();
        new Thread(Decode) { IsBackground = true }.Start();
    }

    /// <summary>Called from the network thread with a video frame.</summary>
    public void Add(byte[] data) => frames.Add(data);

    public void Start()
    {
        if (!connected()) { Show("Le téléphone n'est pas connecté."); return; }
        wanted = true;
        Show("Demande envoyée au téléphone…");
        send(new JsonObject { ["t"] = "screen.start", ["bitrate"] = bitrate() });
        Refresh();
    }

    public void Stop()
    {
        if (!wanted && !sharing) return;
        wanted = sharing = false;
        send(new JsonObject { ["t"] = "screen.stop" });
        Show("Partage arrêté.");
        Refresh();
    }

    public void Connection(bool up)
    {
        // The route may have changed, so the phone is told the new bitrate.
        if (up && wanted) Start();
        if (!up) { sharing = false; Refresh(); }
    }

    public void ShowState(string state)
    {
        sharing = state == "on";
        if (state is "off" or "refused") wanted = false;
        if (state == "asking") Show("Accepte le partage sur le téléphone (notification Dockline).");
        else if (state == "refused") Show("Partage refusé sur le téléphone.");
        else if (state == "off") Show("Partage arrêté.");
        Refresh();
    }

    private void Show(string text)
    {
        picture.Source = null;
        bitmap = null;
        waiting.Text = text;
        waiting.Visibility = Visibility.Visible;
    }

    private void Refresh()
    {
        start.Visibility = wanted ? Visibility.Collapsed : Visibility.Visible;
        halt.Visibility = wanted ? Visibility.Visible : Visibility.Collapsed;
        start.Margin = new Thickness(0, 0, 0, 8);
        info.Text = "Le téléphone doit confirmer chaque partage et rester déverrouillé.";
    }

    private void Decode()
    {
        H264Decoder? decoder = null;
        try
        {
            decoder = new H264Decoder();
            foreach (var data in frames.GetConsumingEnumerable())
            {
                var decoded = decoder.Decode(data, 6);
                send(new JsonObject { ["t"] = "screen.ack", ["n"] = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(2)) });
                if (decoded != null) Dispatcher.BeginInvoke(() => Paint(decoded));
            }
        }
        catch (Exception e)
        {
            Settings.Log($"vidéo : {e.GetType().Name} {e.Message}");
            Dispatcher.BeginInvoke(() => Show("La vidéo ne peut pas être affichée (détail dans le journal)."));
        }
        finally { decoder?.Dispose(); }
    }

    private void Paint(Picture decoded)
    {
        if (!wanted) return;
        if (bitmap == null || bitmap.PixelWidth != decoded.Width || bitmap.PixelHeight != decoded.Height)
        {
            bitmap = new WriteableBitmap(decoded.Width, decoded.Height, 96, 96, PixelFormats.Bgr32, null);
            picture.Source = bitmap;
            waiting.Visibility = Visibility.Collapsed;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, decoded.Width, decoded.Height), decoded.Pixels, decoded.Width * 4, 0);
    }

#if PREVIEW
    public void Demo()
    {
        wanted = true;
        ShowState("on");
        waiting.Text = "(image du téléphone)";
    }
#endif
}
