using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dockline;

/// <summary>The phone's screen. Mouse, keyboard and dimming only exist with the complete phone app.</summary>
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
    private readonly Button dim = new() { Content = "Assombrir le téléphone" };
    private readonly Button paste = new() { Content = "Coller le texte du PC" };
    private readonly List<Button> keys = [];
    private readonly TextBlock info = new();
    private readonly TextBlock help = new();
    private readonly System.Windows.Controls.Primitives.UniformGrid row = new() { Columns = 3, Margin = new Thickness(-4, 0, -4, 8) };
    private bool complete;
    private readonly BlockingCollection<byte[]> frames = new();
    private WriteableBitmap? bitmap;
    private System.Windows.Point? from;
    private long pressed;
    private bool wanted;
    private bool sharing;
    private bool control;
    private bool dimmed;

    public ScreenView(Action<JsonObject> send, Func<int> bitrate, Func<bool> connected)
    {
        this.send = send;
        this.bitrate = bitrate;
        this.connected = connected;
        Focusable = true;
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
        help.Margin = new Thickness(0, 6, 0, 14);
        help.SetResourceReference(StyleProperty, "Hint");
        side.Children.Add(title);
        side.Children.Add(help);
        start.SetResourceReference(StyleProperty, "Primary");
        halt.SetResourceReference(StyleProperty, "Danger");
        foreach (var (label, key) in new[] { ("Retour", "back"), ("Accueil", "home"), ("Applis", "recents") })
        {
            var button = new Button { Content = label, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(0), Focusable = false };
            button.Click += (_, _) => SendKey(key);
            keys.Add(button);
            row.Children.Add(button);
        }
        side.Children.Add(start);
        side.Children.Add(row);
        foreach (var button in new[] { dim, paste })
        {
            button.Focusable = false;
            button.Margin = new Thickness(0, 0, 0, 8);
            side.Children.Add(button);
        }
        info.SetResourceReference(StyleProperty, "Hint");
        var note = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(14), Child = info, Margin = new Thickness(0, 4, 0, 8) };
        note.SetResourceReference(Border.BackgroundProperty, "Tint");
        info.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        side.Children.Add(note);
        side.Children.Add(halt);
        Children.Add(side);

        start.Click += (_, _) => Start();
        halt.Click += (_, _) => Stop();
        dim.Click += (_, _) => send(new JsonObject { ["t"] = "screen.dim", ["on"] = !dimmed });
        paste.Click += (_, _) => Paste();

        picture.MouseDown += (_, e) =>
        {
            Focus();
            if (e.ChangedButton == MouseButton.Right) { SendKey("back"); return; }
            if (e.ChangedButton != MouseButton.Left) return;
            from = Position(e);
            pressed = Environment.TickCount64;
            picture.CaptureMouse();
        };
        picture.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || from is not { } begin) return;
            from = null;
            picture.ReleaseMouseCapture();
            var end = Position(e);
            var moved = Math.Abs(end.X - begin.X) > 0.015 || Math.Abs(end.Y - begin.Y) > 0.008;
            var held = Environment.TickCount64 - pressed;
            Touch(begin, moved ? end : begin, moved ? Math.Max(held, 80) : held > 450 ? 700 : 40);
        };
        picture.MouseWheel += (_, e) =>
        {
            var at = Position(e);
            Touch(at, new System.Windows.Point(at.X, Math.Clamp(at.Y + (e.Delta > 0 ? 0.2 : -0.2), 0, 1)), 150);
        };
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key switch { Key.Back => "backspace", Key.Enter => "enter", Key.Escape => "back", _ => null };
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) Paste();
            else if (e.Key == Key.Space) Type(" ");
            else if (key != null) SendKey(key);
            else return;
            e.Handled = true;
        };
        PreviewTextInput += (_, e) =>
        {
            if (e.Text.Length > 0 && !char.IsControl(e.Text[0])) Type(e.Text);
            e.Handled = true;
        };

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

    public void ShowState(string state, bool? allowed, bool? canDim, bool isDimmed)
    {
        complete = allowed != null;
        control = allowed == true;
        dimmed = isDimmed;
        sharing = state == "on";
        if (state is "off" or "refused") wanted = false;
        if (state == "asking") Show("Accepte le partage sur le téléphone (notification Dockline).");
        else if (state == "refused") Show("Partage refusé sur le téléphone.");
        else if (state == "off") Show("Partage arrêté.");
        dim.Content = canDim == false ? "Assombrir : à autoriser sur le téléphone" : isDimmed ? "Rallumer l'écran" : "Assombrir le téléphone";
        Refresh();
        dim.IsEnabled = sharing && canDim == true;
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
        var extras = complete ? Visibility.Visible : Visibility.Collapsed;
        row.Visibility = dim.Visibility = paste.Visibility = extras;
        help.Text = complete ? "Clic pour toucher, molette pour défiler, clic droit pour revenir." : "Affichage seul : touche le téléphone pour agir.";
        foreach (var button in keys) button.IsEnabled = sharing && control;
        paste.IsEnabled = sharing && control;
        dim.IsEnabled = sharing && dim.IsEnabled;
        info.Text = !sharing ? "Le téléphone doit confirmer chaque partage et rester déverrouillé."
            : !complete ? "Le téléphone doit rester déverrouillé."
            : control ? "Contrôle actif. Coupe-le sur le téléphone avant d'ouvrir une appli bancaire."
            : "Affichage seul : le contrôle est coupé sur le téléphone.";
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

    // Where the mouse falls on the phone screen, from 0 to 1.
    private System.Windows.Point Position(MouseEventArgs e)
    {
        var at = e.GetPosition(picture);
        return new System.Windows.Point(Math.Clamp(at.X / Math.Max(picture.ActualWidth, 1), 0, 1), Math.Clamp(at.Y / Math.Max(picture.ActualHeight, 1), 0, 1));
    }

    private void Touch(System.Windows.Point a, System.Windows.Point b, long ms)
    {
        if (control && sharing) send(new JsonObject { ["t"] = "screen.touch", ["x1"] = a.X, ["y1"] = a.Y, ["x2"] = b.X, ["y2"] = b.Y, ["ms"] = ms });
    }

    private void SendKey(string key)
    {
        if (control && sharing) send(new JsonObject { ["t"] = "screen.key", ["key"] = key });
    }

    private void Type(string text)
    {
        if (control && sharing) send(new JsonObject { ["t"] = "screen.text", ["text"] = text });
    }

    private void Paste()
    {
        if (Clipboard.ContainsText()) Type(Clipboard.GetText());
    }

#if PREVIEW
    public void Demo()
    {
        wanted = true;
        ShowState("on", true, true, false);
        waiting.Text = "(image du téléphone)";
    }
#endif
}
