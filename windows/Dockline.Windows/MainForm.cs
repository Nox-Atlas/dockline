using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Dockline.Core;

namespace Dockline;

sealed class MainForm : Form
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll")]
    private static extern bool AddClipboardFormatListener(IntPtr window);

    private sealed record ThreadItem(long Id, string Address, string Name, string Snippet)
    {
        public override string ToString() => $"{Name}  —  {Snippet.ReplaceLineEndings(" ")}";
    }

    private sealed record NotifItem(string Key, string App, string Title, string Body, bool CanReply)
    {
        public override string ToString() => $"{App} · {Title} : {Body.ReplaceLineEndings(" ")}";
    }

    private readonly Settings settings = Settings.Load();
    private readonly Link link;
    private readonly CancellationTokenSource stop = new();
    private readonly NotifyIcon tray = new() { Icon = SystemIcons.Application, Text = "Dockline", Visible = true };
    private readonly ToolStripStatusLabel status = new("Recherche du téléphone…");
    private readonly ListBox threads = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly ListBox notifications = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly TextBox conversation = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
    private readonly TextBox number = new() { Dock = DockStyle.Top, PlaceholderText = "Numéro du destinataire" };
    private readonly TextBox message = new() { Dock = DockStyle.Fill, PlaceholderText = "Écrire un SMS" };
    private readonly TextBox reply = new() { Dock = DockStyle.Fill, PlaceholderText = "Répondre à la notification sélectionnée" };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private CallForm? call;
    private ScreenForm? screen;
    private string? route;
    private string lastClip = "";
    private bool quitting;
    private bool filling;
    private string? sentTo;
    private readonly Label notifWarning = new()
    {
        Dock = DockStyle.Top, Height = 44, Visible = false, ForeColor = Color.Firebrick, TextAlign = ContentAlignment.MiddleLeft,
        Text = "Le téléphone n'autorise pas Dockline à lire les notifications : bouton « 2. Accès aux notifications » dans l'appli."
    };

    public MainForm()
    {
        Text = "Dockline";
        ClientSize = new Size(820, 540);
        StartPosition = FormStartPosition.CenterScreen;

        var menu = new MenuStrip();
        menu.Items.Add("Associer le téléphone", null, (_, _) => Pair());
        menu.Items.Add("Nouveau SMS", null, (_, _) => NewMessage());
        menu.Items.Add("Écran", null, (_, _) => ShowScreen());
        menu.Items.Add("Actualiser", null, (_, _) => Refetch());
        menu.Items.Add("Réglages", null, (_, _) => EditSettings());
        var clip = new ToolStripMenuItem("Presse-papiers partagé") { CheckOnClick = true, Checked = settings.SyncClipboard };
        clip.CheckedChanged += (_, _) => { settings.SyncClipboard = clip.Checked; settings.Save(); };
        menu.Items.Add(clip);

        var sendBar = SendBar(message, "Envoyer", SendSms);
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        split.Panel1.Controls.Add(threads);
        split.Panel2.Controls.Add(conversation);
        split.Panel2.Controls.Add(number);
        split.Panel2.Controls.Add(sendBar);

        var sms = new TabPage("Messages");
        sms.Controls.Add(split);
        var notifs = new TabPage("Notifications");
        notifs.Controls.Add(notifications);
        notifs.Controls.Add(SendBar(reply, "Répondre", Reply));
        notifs.Controls.Add(notifWarning);
        tabs.TabPages.Add(sms);
        tabs.TabPages.Add(notifs);

        var bar = new StatusStrip();
        bar.Items.Add(status);
        Controls.Add(tabs);
        Controls.Add(bar);
        Controls.Add(menu);
        MainMenuStrip = menu;
        Load += (_, _) => split.SplitterDistance = 280;
        threads.SelectedIndexChanged += (_, _) =>
        {
            if (filling || threads.SelectedItem is not ThreadItem t) return;
            number.Text = t.Address;
            conversation.Clear();
            OpenThread();
        };

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Ouvrir", null, (_, _) => Reveal());
        trayMenu.Items.Add("Quitter", null, (_, _) => { quitting = true; Close(); });
        tray.ContextMenuStrip = trayMenu;
        tray.DoubleClick += (_, _) => Reveal();
        tray.BalloonTipClicked += (_, _) => Reveal();

        link = new Link(() => new LinkSettings(
            Convert.FromBase64String(settings.Secret), settings.Relay,
            new[] { settings.PhoneIp }.Concat(settings.KnownIps).ToList())
        {
            Neighbours = LocalNetwork.Neighbours()
        });
        link.Received += m => OnUi(() => OnMessage(m));
        link.StateChanged += state => OnUi(() => ShowState(state));
        link.Video += frame => screen?.Add(frame);
    }

    private static Panel SendBar(TextBox box, string label, Action send)
    {
        var button = new Button { Text = label, Dock = DockStyle.Right, Width = 100 };
        button.Click += (_, _) => send();
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            send();
        };
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 28 };
        panel.Controls.Add(box);
        panel.Controls.Add(button);
        return panel;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        settings.Save();
        AddClipboardFormatListener(Handle);
        _ = Task.Run(() => link.RunAsync(stop.Token));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(3000, "Dockline", "Toujours actif près de l'horloge.", ToolTipIcon.Info);
            return;
        }
        stop.Cancel();
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmClipboardUpdate) SendClipboard();
        base.WndProc(ref m);
    }

    private void OnUi(Action action)
    {
        if (!IsDisposed && IsHandleCreated) BeginInvoke(action);
    }

    private void Reveal()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ShowState(string? state)
    {
        route = state;
        if (state != null && screen is { IsDisposed: false }) StartScreen();
        var text = state == null ? "Recherche du téléphone…" : $"Connecté ({state})";
        if (status.Text == text) return;
        status.Text = text;
        Settings.Log(text);
        if (state == null) { call?.Close(); call = null; }
        else Refetch();
    }

    private void Send(JsonObject o) => _ = link.SendAsync(o);

    private void ShowScreen()
    {
        if (screen is { IsDisposed: false }) { screen.Activate(); return; }
        if (!link.Connected) { Balloon("Dockline", "Le téléphone n'est pas connecté."); return; }
        screen = new ScreenForm(Send);
        screen.FormClosed += (_, _) => { Send(new JsonObject { ["t"] = "screen.stop" }); screen = null; };
        screen.Show();
        StartScreen();
    }

    private void StartScreen() =>
        Send(new JsonObject { ["t"] = "screen.start", ["bitrate"] = route == "Wi-Fi" ? 6_000_000 : 1_500_000 });

    private void RequestThreads() => Send(new JsonObject { ["t"] = "sms.list.get" });

    private void Refetch()
    {
        RequestThreads();
        Send(new JsonObject { ["t"] = "notif.list.get" });
    }

    // Leaves the phone time to store the message before reading it back.
    private void RefreshSoon() => _ = Task.Delay(1500).ContinueWith(_ => OnUi(RequestThreads));

    private static bool SameNumber(string a, string b)
    {
        static string Tail(string s)
        {
            var digits = new string(s.Where(char.IsDigit).ToArray());
            return digits.Length > 9 ? digits[^9..] : digits;
        }
        return Tail(a).Length > 0 ? Tail(a) == Tail(b) : a == b;
    }

    private static string Get(JsonObject o, string name) => o[name]?.GetValue<string>() ?? "";

    private void OnMessage(JsonObject m)
    {
        try
        {
            switch (Get(m, "t"))
            {
                case "hello": RememberIps(m); break;
                case "sms.threads": FillThreads(m["threads"]!.AsArray()); break;
                case "sms.messages": FillConversation(m); break;
                case "sms.new":
                    Balloon(Get(m, "name"), Get(m, "body"));
                    RefreshSoon();
                    break;
                case "sms.sent":
                    if (m["ok"]!.GetValue<bool>()) { sentTo = Get(m, "address"); RefreshSoon(); }
                    else Balloon("SMS non envoyé", Get(m, "address"));
                    break;
                case "screen.state": screen?.ShowState(Get(m, "state"), m["control"]?.GetValue<bool>() ?? false,
                        m["canDim"]?.GetValue<bool>(), m["dimmed"]?.GetValue<bool>() ?? false); break;
                case "notif.status": notifWarning.Visible = !m["access"]!.GetValue<bool>(); break;
                case "notif": AddNotification(m); break;
                case "notif.removed": RemoveNotification(Get(m, "key")); break;
                case "call": OnCall(Get(m, "state"), Get(m, "name").Length > 0 ? Get(m, "name") : Get(m, "number")); break;
                case "clip": ReceiveClipboard(Get(m, "text")); break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or FormatException)
        {
            Settings.Log($"message ignoré : {e.GetType().Name}");
        }
    }

    private void RememberIps(JsonObject hello)
    {
        var ips = hello["ips"]?.AsArray().Select(n => n!.GetValue<string>()).ToList();
        if (ips is not { Count: > 0 } || ips.SequenceEqual(settings.KnownIps)) return;
        settings.KnownIps = ips;
        settings.Save();
    }

    private void FillThreads(JsonArray list)
    {
        var selected = (threads.SelectedItem as ThreadItem)?.Id;
        filling = true;
        threads.BeginUpdate();
        threads.Items.Clear();
        foreach (var n in list)
        {
            var o = n!.AsObject();
            var item = new ThreadItem(o["id"]!.GetValue<long>(), Get(o, "address"), Get(o, "name"), Get(o, "snippet"));
            threads.Items.Add(item);
            if (item.Id == selected) threads.SelectedItem = item;
        }
        if (sentTo != null)
        {
            var sent = threads.Items.OfType<ThreadItem>().FirstOrDefault(i => SameNumber(i.Address, sentTo));
            if (sent != null)
            {
                threads.SelectedItem = sent;
                number.Text = sent.Address;
                sentTo = null;
            }
        }
        threads.EndUpdate();
        filling = false;
        OpenThread();
    }

    private void OpenThread()
    {
        if (threads.SelectedItem is not ThreadItem t) return;
        Send(new JsonObject { ["t"] = "sms.thread.get", ["id"] = t.Id });
    }

    private void FillConversation(JsonObject m)
    {
        if (threads.SelectedItem is not ThreadItem t || t.Id != m["id"]!.GetValue<long>()) return;
        var lines = m["messages"]!.AsArray().Select(n =>
        {
            var o = n!.AsObject();
            var when = DateTimeOffset.FromUnixTimeMilliseconds(o["date"]!.GetValue<long>()).LocalDateTime;
            var who = o["me"]!.GetValue<bool>() ? "Moi" : t.Name;
            return $"[{when:dd/MM HH:mm}] {who} : {Get(o, "body").ReplaceLineEndings("\r\n")}";
        });
        conversation.Text = string.Join("\r\n", lines);
        conversation.SelectionStart = conversation.TextLength;
        conversation.ScrollToCaret();
    }

    private void NewMessage()
    {
        tabs.SelectedIndex = 0;
        threads.ClearSelected();
        conversation.Clear();
        number.Clear();
        number.Focus();
    }

    private async void SendSms()
    {
        var address = number.Text.Trim();
        var body = message.Text;
        if (address.Length == 0 || body.Length == 0) return;
        if (await link.SendAsync(new JsonObject { ["t"] = "sms.send", ["address"] = address, ["body"] = body })) message.Clear();
        else Balloon("SMS non envoyé", "Le téléphone n'est pas connecté.");
    }

    private void AddNotification(JsonObject m)
    {
        var item = new NotifItem(Get(m, "key"), Get(m, "app"), Get(m, "title"), Get(m, "text"), m["canReply"]?.GetValue<bool>() ?? false);
        RemoveNotification(item.Key);
        notifications.Items.Insert(0, item);
        while (notifications.Items.Count > 100) notifications.Items.RemoveAt(100);
        if (!(m["old"]?.GetValue<bool>() ?? false)) Balloon($"{item.App} · {item.Title}", item.Body);
    }

    private void RemoveNotification(string key)
    {
        foreach (var old in notifications.Items.OfType<NotifItem>().Where(n => n.Key == key).ToList())
            notifications.Items.Remove(old);
    }

    private async void Reply()
    {
        if (reply.Text.Length == 0) return;
        if (notifications.SelectedItem is not NotifItem n || !n.CanReply)
        {
            Balloon("Dockline", "Sélectionne une notification qui accepte une réponse.");
            return;
        }
        if (await link.SendAsync(new JsonObject { ["t"] = "notif.reply", ["key"] = n.Key, ["text"] = reply.Text })) reply.Clear();
    }

    private void OnCall(string state, string caller)
    {
        if (state == "idle")
        {
            call?.Close();
            call = null;
            return;
        }
        if (call == null || call.IsDisposed)
            call = new CallForm(() => Send(new JsonObject { ["t"] = "call.answer" }), () => Send(new JsonObject { ["t"] = "call.hangup" }));
        call.Update(state, caller);
        if (!call.Visible) call.Show();
    }

    private void SendClipboard()
    {
        if (!settings.SyncClipboard || !link.Connected) return;
        try
        {
            var data = Clipboard.GetDataObject();
            // Password managers set this format to keep secrets out of clipboard tools.
            if (data == null || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return;
            if (!Clipboard.ContainsText()) return;
            var text = Clipboard.GetText();
            if (text.Length == 0 || text.Length > 200_000 || text == lastClip) return;
            lastClip = text;
            Send(new JsonObject { ["t"] = "clip", ["text"] = text });
        }
        catch (ExternalException) { }
    }

    private void ReceiveClipboard(string text)
    {
        if (!settings.SyncClipboard || text.Length == 0) return;
        lastClip = text;
        try { Clipboard.SetText(text); }
        catch (ExternalException) { return; }
        Balloon("Presse-papiers", "Texte reçu du téléphone.");
    }

    private void Balloon(string title, string body)
    {
        title = title.Length > 60 ? title[..60] : title;
        body = body.Length > 200 ? body[..200] : body.Length == 0 ? " " : body;
        tray.ShowBalloonTip(5000, title.Length == 0 ? "Dockline" : title, body, ToolTipIcon.None);
    }

    private void Pair()
    {
        using var form = new PairForm(settings);
        form.ShowDialog(this);
    }

    private void EditSettings()
    {
        using var form = new SettingsForm(settings);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        settings.Save();
        link.Reconnect();
    }
}
