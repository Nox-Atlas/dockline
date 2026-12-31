using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Dockline.Core;

namespace Dockline;

/// <summary>The phone's screen; mouse and keyboard are sent back when the phone allows control.</summary>
sealed class ScreenForm : Form
{
    private readonly Action<JsonObject> send;
    private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
    private readonly Label info = new() { Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.MiddleCenter };
    private readonly BlockingCollection<byte[]> frames = new();
    private readonly Stopwatch press = new();
    private PointF? from;
    private bool control;
    private bool dimmed;
    private readonly Button dim = new() { Dock = DockStyle.Bottom, Height = 30, TabStop = false, Enabled = false, Text = "Assombrir le téléphone" };

    public ScreenForm(Action<JsonObject> send)
    {
        this.send = send;
        Text = "Dockline : écran";
        ClientSize = new Size(380, 860);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 34, ColumnCount = 3, TabStop = false };
        foreach (var (label, key) in new[] { ("Retour", "back"), ("Accueil", "home"), ("Applis", "recents") })
        {
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            var button = new Button { Text = label, Dock = DockStyle.Fill, TabStop = false };
            button.Click += (_, _) => { Key(key); ActiveControl = null; };
            bar.Controls.Add(button);
        }
        Controls.Add(picture);
        Controls.Add(info);
        Controls.Add(bar);
        Controls.Add(dim);
        dim.Click += (_, _) => { send(new JsonObject { ["t"] = "screen.dim", ["on"] = !dimmed }); ActiveControl = null; };
        info.Text = "Demande envoyée au téléphone…";

        picture.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) { Key("back"); return; }
            if (e.Button != MouseButtons.Left) return;
            from = Position(e.Location);
            press.Restart();
        };
        picture.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || from is not { } start) return;
            from = null;
            var end = Position(e.Location) ?? start;
            var moved = Math.Abs(end.X - start.X) > 0.015 || Math.Abs(end.Y - start.Y) > 0.008;
            Touch(start, moved ? end : start, moved ? Math.Max(press.ElapsedMilliseconds, 80) : press.ElapsedMilliseconds > 450 ? 700 : 40);
        };
        MouseWheel += (_, e) =>
        {
            if (Position(picture.PointToClient(Cursor.Position)) is not { } at) return;
            var step = e.Delta > 0 ? 0.2f : -0.2f;
            Touch(at, new PointF(at.X, Math.Clamp(at.Y + step, 0, 1)), 150);
        };
        KeyDown += (_, e) =>
        {
            var key = e.KeyCode switch { Keys.Back => "backspace", Keys.Enter => "enter", Keys.Escape => "back", _ => null };
            if (e.Control && e.KeyCode == Keys.V && Clipboard.ContainsText())
                send(new JsonObject { ["t"] = "screen.text", ["text"] = Clipboard.GetText() });
            else if (key != null) Key(key);
            else return;
            e.SuppressKeyPress = true;
        };
        KeyPress += (_, e) =>
        {
            if (!char.IsControl(e.KeyChar)) send(new JsonObject { ["t"] = "screen.text", ["text"] = e.KeyChar.ToString() });
        };

        Shown += (_, _) => ActiveControl = null;
        new Thread(Decode) { IsBackground = true }.Start();
    }

    /// <summary>Called from the network thread with a video frame.</summary>
    public void Add(byte[] frame)
    {
        try { frames.Add(frame); } catch (InvalidOperationException) { }
    }

    public void ShowState(string state, bool allowed, bool? canDim, bool isDimmed)
    {
        control = allowed;
        dimmed = isDimmed;
        dim.Enabled = state == "on" && canDim == true;
        dim.Text = canDim == false ? "Assombrir : à autoriser dans l'appli du téléphone"
            : isDimmed ? "Rallumer l'écran du téléphone" : "Assombrir le téléphone";
        info.Text = state switch
        {
            "asking" => "Accepte le partage sur le téléphone\n(notification Dockline).",
            "refused" => "Partage refusé sur le téléphone.",
            "off" => "Partage arrêté. Ferme puis rouvre « Écran » pour reprendre.",
            _ => allowed ? "Contrôle actif : clic, glisser, molette, clavier." : "Affichage seul : le contrôle est coupé sur le téléphone."
        };
    }

    private void Decode()
    {
        H264Decoder? decoder = null;
        try
        {
            decoder = new H264Decoder();
            foreach (var frame in frames.GetConsumingEnumerable())
            {
                var picked = decoder.Decode(frame, 6);
                send(new JsonObject { ["t"] = "screen.ack", ["n"] = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(2)) });
                if (picked == null) continue;
                if (IsDisposed || !IsHandleCreated) picked.Dispose();
                else BeginInvoke(() =>
                {
                    var old = picture.Image;
                    picture.Image = picked;
                    old?.Dispose();
                });
            }
        }
        catch (Exception e)
        {
            Settings.Log($"vidéo : {e.GetType().Name} {e.Message}");
            if (!IsDisposed && IsHandleCreated) BeginInvoke(() => info.Text = "La vidéo ne peut pas être affichée (détail dans le journal).");
        }
        finally { decoder?.Dispose(); }
    }

    // Where a point of the control falls on the phone screen, from 0 to 1, or null outside the picture.
    private PointF? Position(Point point)
    {
        if (picture.Image is not { } image) return null;
        var scale = Math.Min((float)picture.Width / image.Width, (float)picture.Height / image.Height);
        var x = (point.X - (picture.Width - image.Width * scale) / 2) / (image.Width * scale);
        var y = (point.Y - (picture.Height - image.Height * scale) / 2) / (image.Height * scale);
        return x is >= 0 and <= 1 && y is >= 0 and <= 1 ? new PointF(x, y) : null;
    }

    private void Touch(PointF a, PointF b, long ms)
    {
        if (control) send(new JsonObject { ["t"] = "screen.touch", ["x1"] = a.X, ["y1"] = a.Y, ["x2"] = b.X, ["y2"] = b.Y, ["ms"] = ms });
    }

    private void Key(string key)
    {
        if (control) send(new JsonObject { ["t"] = "screen.key", ["key"] = key });
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        frames.CompleteAdding();
        base.OnFormClosed(e);
    }
}
