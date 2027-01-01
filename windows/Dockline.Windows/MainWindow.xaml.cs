using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dockline.Core;
using Microsoft.Win32;
using QRCoder;
using Forms = System.Windows.Forms;

namespace Dockline;

sealed record ThreadItem(long Id, string Address, string Name, string Snippet, long Date, bool Unread)
{
    public string Initials
    {
        get
        {
            var words = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetter(w[0])).ToList();
            if (words.Count == 0) return "#";
            var first = words.Count > 1 ? $"{words[0][0]}{words[1][0]}" : words[0][..Math.Min(2, words[0].Length)];
            return first.ToUpper(CultureInfo.CurrentCulture);
        }
    }
    public string Preview => Snippet.ReplaceLineEndings(" ");
    public string When => Date <= 0 ? "" : Short(DateTimeOffset.FromUnixTimeMilliseconds(Date).LocalDateTime);
    public Visibility Dot => Unread ? Visibility.Visible : Visibility.Collapsed;

    public static string Short(DateTime when) =>
        when.Date == DateTime.Today ? when.ToString("HH:mm")
        : when.Date == DateTime.Today.AddDays(-1) ? "Hier"
        : when.ToString(when.Year == DateTime.Today.Year ? "dd/MM" : "dd/MM/yy");
}

sealed record Bubble(string Body, string When, bool Me);

/// <summary>A message written on this PC, shown until the phone's own list contains it.</summary>
sealed record Outgoing(long Ref, string Address, string Body, long Date, string State);

sealed record CallItem(string Number, string Name, string Kind, long Date, long Seconds)
{
    public string Who => Name.Length > 0 ? Name : Number.Length > 0 ? Number : "Numéro masqué";
    public string Detail => (Kind switch { "out" => "Sortant", "missed" => "Manqué", "rejected" => "Refusé", _ => "Entrant" })
        + (Seconds > 0 ? $" · {Seconds / 60} min {Seconds % 60:00} s" : "");
    public string When => ThreadItem.Short(DateTimeOffset.FromUnixTimeMilliseconds(Date).LocalDateTime);
}

sealed record AppItem(string Id, string Label, BitmapImage? Icon);

sealed record NotifItem(string Key, string App, string Title, string Body, bool CanReply);

partial class MainWindow : Window
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll")]
    private static extern bool AddClipboardFormatListener(IntPtr window);

    private readonly Settings settings;
    private readonly Link link;
    private readonly CancellationTokenSource stop = new();
    private readonly Forms.NotifyIcon tray = new() { Text = "Dockline" };
    private readonly ScreenView screen;
    private readonly FileOutbox outbox;
    private readonly FileInbox inbox;
    private readonly List<ThreadItem> allThreads = [];
    private readonly ObservableCollection<NotifItem> notifications = [];
    private readonly Dictionary<long, long> seen = [];
    private readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(3) };
    private CallWindow? call;
    private ThreadItem? current;
    private string lastClip = "";
    private string? sentTo;
    private string? route;
    private bool quitting;
    private bool filling;
    private string lastTrace = "";
    private readonly List<Outgoing> outgoing = [];
    private readonly List<AppItem> apps = [];
    private List<Bubble> history = [];

    public MainWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        Theme.TitleBar(this);
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Dockline;component/Assets/dockline.ico"));

        screen = new ScreenView(Send, () => route == "Wi-Fi" ? 6_000_000 : 1_500_000, () => link!.Connected);
        ScreenHost.Content = screen;
        Notifications.ItemsSource = notifications;

        NavMessages.Checked += (_, _) => Page(MessagesPage);
        NavNotifications.Checked += (_, _) => Page(NotificationsPage);
        NavScreen.Checked += (_, _) => Page(ScreenHost);
        NavCalls.Checked += (_, _) => { Page(CallsPage); Send(new JsonObject { ["t"] = "calls.list.get" }); };
        NavApps.Checked += (_, _) => { Page(AppsPage); if (apps.Count == 0) Send(new JsonObject { ["t"] = "apps.list.get" }); };
        CallButton.Click += (_, _) => Dial();
        PhoneLinkButton.Click += (_, _) => DialWithPhoneLink();
        DialNumber.KeyDown += (_, e) => { if (e.Key == Key.Enter) Dial(); };
        Calls.SelectionChanged += (_, _) => { if (Calls.SelectedItem is CallItem c) DialNumber.Text = c.Number; };
        AppSearch.TextChanged += (_, _) => ShowApps();
        Apps.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { DataContext: AppItem app }) Send(new JsonObject { ["t"] = "app.open", ["id"] = app.Id });
        }));
        NavSettings.Checked += (_, _) => Page(SettingsPage);
        ClipButton.Click += (_, _) => { settings.SyncClipboard = !settings.SyncClipboard; settings.Save(); ShowClipState(); };
        NewButton.Click += (_, _) => NewMessage();
        SendButton.Click += (_, _) => SendSms();
        Message.KeyDown += (_, e) => { if (e.Key == Key.Enter) SendSms(); };
        ReplyButton.Click += (_, _) => SendReply();
        Reply.KeyDown += (_, e) => { if (e.Key == Key.Enter) SendReply(); };
        Search.TextChanged += (_, _) => ShowThreads();
        Threads.SelectionChanged += (_, _) =>
        {
            if (filling || Threads.SelectedItem is not ThreadItem t) return;
            Select(t);
        };
        PairButton.Click += (_, _) => ShowPairing(QrBox.Visibility != Visibility.Visible);
        SaveButton.Click += (_, _) => SaveSettings();
        Relay.Text = settings.Relay;
        PhoneIp.Text = settings.PhoneIp;
        ShowClipState();
        toast.Tick += (_, _) => { toast.Stop(); Toast.Visibility = Visibility.Collapsed; };

        using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Dockline;component/Assets/dockline.ico")).Stream)
            tray.Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Ouvrir", null, (_, _) => Reveal());
        menu.Items.Add("Quitter", null, (_, _) => { quitting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Reveal();
        tray.BalloonTipClicked += (_, _) => Reveal();

        link = new Link(() => new LinkSettings(
            Convert.FromBase64String(settings.Secret), settings.Relay,
            new[] { settings.PhoneIp }.Concat(settings.KnownIps).ToList())
        {
            Neighbours = LocalNetwork.Neighbours()
        });
        outbox = new FileOutbox(link.SendAsync);
        inbox = new FileInbox(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Dockline"),
            m => _ = link.SendAsync(m));
        inbox.Saved += path => OnUi(() => Balloon("Fichier reçu", $"{Path.GetFileName(path)} est dans Téléchargements\\Dockline."));
        inbox.Failed += () => OnUi(() => Note("Fichier du téléphone non reçu."));
        FileButton.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Envoyer au téléphone" };
            if (pick.ShowDialog(this) == true) SendFiles(pick.FileNames);
        };
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            SendFiles(paths);
        };
        ClearButton.Click += (_, _) => Dismiss(notifications.Select(n => n.Key).ToList());
        Notifications.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { Tag: string key }) Dismiss([key]);
        }));
        // Files are written as they come, away from the window's thread.
        link.Received += m =>
        {
            var type = m["t"]?.GetValue<string>() ?? "";
            if (type is "file.ack" or "file.done") outbox.Handle(m);
            else if (type.StartsWith("file.")) inbox.Handle(m);
            else OnUi(() => OnMessage(m));
        };
        link.StateChanged += state =>
        {
            if (state == null) inbox.Abort();
            OnUi(() => ShowState(state));
        };
        link.Video += screen.Add;
        link.Trace += line => OnUi(() =>
        {
            // The same failure repeats every few seconds: log it once.
            if (line == lastTrace) return;
            lastTrace = line;
            Settings.Log(line);
        });
        // Do not wait for a dead connection to time out after a sleep or a change of network.
        SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == PowerModes.Resume) link.Reconnect(); };
        NetworkChange.NetworkAddressChanged += (_, _) => { if (!link.Connected) link.Reconnect(); };
        ShowCompose();
    }

    public void Start()
    {
        settings.Save();
        Settings.Log($"Démarrage {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}");
        var handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle)!.AddHook((IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (message == WmClipboardUpdate) SendClipboard();
            return IntPtr.Zero;
        });
        AddClipboardFormatListener(handle);
        tray.Visible = true;
        Show();
        _ = Task.Run(() => link.RunAsync(stop.Token));
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!quitting)
        {
            e.Cancel = true;
            screen.Stop();
            ShowPairing(false);
            Hide();
            tray.ShowBalloonTip(3000, "Dockline", "Toujours actif près de l'horloge.", Forms.ToolTipIcon.Info);
            return;
        }
        screen.Stop();
        stop.Cancel();
        tray.Visible = false;
        base.OnClosing(e);
        Application.Current.Shutdown();
    }

    private void OnUi(Action action) => Dispatcher.BeginInvoke(action);

    private void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void Page(UIElement page)
    {
        foreach (var each in new UIElement[] { MessagesPage, NotificationsPage, CallsPage, AppsPage, ScreenHost, SettingsPage })
            each.Visibility = each == page ? Visibility.Visible : Visibility.Collapsed;
        if (page != SettingsPage) ShowPairing(false);
        if (page == ScreenHost) screen.Focus();
    }

    private void ShowState(string? state)
    {
        route = state;
        var text = state == null ? "Recherche du téléphone…" : state == "Wi-Fi" ? "Connecté par le Wi-Fi" : "Connecté par le relais chiffré";
        LinkLine.Opacity = state == null ? 0.3 : 1;
        screen.Connection(state != null);
        if (Status.Text == text) return;
        Status.Text = text;
        Settings.Log(text);
        if (state == null) CloseCall();
        else Refetch();
    }

    private void ShowClipState()
    {
        ClipState.Text = settings.SyncClipboard ? "Partagé" : "Coupé";
        ClipState.Opacity = settings.SyncClipboard ? 1 : 0.6;
    }

    private void Note(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        toast.Stop();
        toast.Start();
    }

    private void Send(JsonObject o) => _ = link.SendAsync(o);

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

    private static bool Flag(JsonObject o, string name) => o[name]?.GetValue<bool>() ?? false;

    private void OnMessage(JsonObject m)
    {
        try
        {
            switch (Get(m, "t"))
            {
                case "hello": OnHello(m); break;
                case "sms.threads":
                    var threads = m["threads"]!.AsArray();
                    Settings.Log($"SMS : {threads.Count} conversations reçues");
                    if (threads.Count == 0) Note("Aucun SMS reçu : sur le téléphone, autorise « SMS, contacts, appels » dans Dockline.");
                    FillThreads(threads);
                    break;
                case "sms.messages": FillConversation(m); break;
                case "sms.new":
                    Balloon(Get(m, "name"), Get(m, "body"));
                    RefreshSoon();
                    break;
                case "sms.sent": OnSent(m); break;
                case "sms.changed": RequestThreads(); break;
                case "calls.list": FillCalls(m["calls"]!.AsArray()); break;
                case "calls.changed": if (CallsPage.IsVisible) Send(new JsonObject { ["t"] = "calls.list.get" }); break;
                case "call.dialed":
                    Note(Flag(m, "ok") ? "Appel lancé sur le téléphone" : "Appel refusé : vérifie l'autorisation « appels » dans l'appli du téléphone.");
                    break;
                case "apps.list": FillApps(m); break;
                case "app.opened": OnOpened(Get(m, "state")); break;
                case "screen.state": screen.ShowState(Get(m, "state"), m["control"]?.GetValue<bool>(), m["canDim"]?.GetValue<bool>(), Flag(m, "dimmed")); break;
                case "notif.status": Settings.Log($"Accès aux notifications : {Flag(m, "access")}"); AccessWarning.Visibility = Flag(m, "access") ? Visibility.Collapsed : Visibility.Visible; break;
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

    private void OnHello(JsonObject hello)
    {
        if (Get(hello, "name").Length > 0) PhoneName.Text = Get(hello, "name").StartsWith("SM-S93") ? "Galaxy S25" : Get(hello, "name");
        var ips = hello["ips"]?.AsArray().Select(n => n!.GetValue<string>()).ToList();
        if (ips is not { Count: > 0 } || ips.SequenceEqual(settings.KnownIps)) return;
        settings.KnownIps = ips;
        settings.Save();
    }

    private void FillThreads(JsonArray list)
    {
        allThreads.Clear();
        foreach (var n in list)
        {
            var o = n!.AsObject();
            var id = o["id"]!.GetValue<long>();
            var date = o["date"]?.GetValue<long>() ?? 0;
            // The phone cannot be told that a message was read, so the PC remembers what was opened here.
            var unread = Flag(o, "unread") && seen.GetValueOrDefault(id) < date;
            allThreads.Add(new ThreadItem(id, Get(o, "address"), Get(o, "name"), Get(o, "snippet"), date, unread));
        }
        if (sentTo != null)
        {
            var sent = allThreads.FirstOrDefault(i => SameNumber(i.Address, sentTo));
            if (sent != null)
            {
                sentTo = null;
                Select(sent);
            }
        }
        if (current != null) current = allThreads.FirstOrDefault(i => i.Id == current.Id) ?? current;
        ShowThreads();
        OpenThread();
    }

    private void ShowThreads()
    {
        var query = Search.Text.Trim();
        var shown = allThreads.Where(t => query.Length == 0
            || t.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || t.Address.Contains(query)
            || t.Snippet.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        filling = true;
        Threads.ItemsSource = shown;
        Threads.SelectedItem = shown.FirstOrDefault(t => t.Id == current?.Id);
        filling = false;
        var count = allThreads.Count(t => t.Unread);
        MessagesCount.Text = count.ToString();
        MessagesBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Select(ThreadItem t)
    {
        if (current?.Id != t.Id) { Bubbles.ItemsSource = null; history = []; }
        current = t;
        Header.Visibility = Visibility.Visible;
        Number.Visibility = Visibility.Collapsed;
        Number.Text = t.Address;
        HeaderName.Text = t.Name;
        HeaderNumber.Text = t.Name == t.Address ? "" : t.Address;
        if (t.Unread)
        {
            seen[t.Id] = t.Date;
            var at = allThreads.FindIndex(i => i.Id == t.Id);
            if (at >= 0) allThreads[at] = current = t with { Unread = false };
            Dispatcher.BeginInvoke(ShowThreads);
        }
        ShowCompose();
        OpenThread();
    }

    private void OpenThread()
    {
        if (current != null) Send(new JsonObject { ["t"] = "sms.thread.get", ["id"] = current.Id });
    }

    private void FillConversation(JsonObject m)
    {
        if (current == null || current.Id != m["id"]!.GetValue<long>()) return;
        history = m["messages"]!.AsArray().Select(n =>
        {
            var o = n!.AsObject();
            var when = DateTimeOffset.FromUnixTimeMilliseconds(o["date"]!.GetValue<long>()).LocalDateTime;
            return new Bubble(Get(o, "body"), when.Date == DateTime.Today ? when.ToString("HH:mm") : when.ToString("dd/MM HH:mm"), Flag(o, "me"));
        }).ToList();
        // The phone's list is the reference: forget what it already contains.
        foreach (var n in m["messages"]!.AsArray())
        {
            var o = n!.AsObject();
            if (!Flag(o, "me")) continue;
            var same = outgoing.FindIndex(s => SameNumber(s.Address, current.Address) && s.Body == Get(o, "body")
                && Math.Abs(o["date"]!.GetValue<long>() - s.Date) < 600_000);
            if (same >= 0) outgoing.RemoveAt(same);
        }
        ShowConversation();
    }

    private void ShowConversation()
    {
        var lines = history.Concat(outgoing.Where(s => current != null && SameNumber(s.Address, current.Address))
            .Select(s => new Bubble(s.Body, s.State, true))).ToList();
        if (Bubbles.ItemsSource is List<Bubble> old && old.SequenceEqual(lines)) return;
        Bubbles.ItemsSource = lines;
        Scroller.UpdateLayout();
        Scroller.ScrollToEnd();
    }

    private void SetState(long reference, string state, bool onlyPending = false)
    {
        var at = outgoing.FindIndex(s => s.Ref == reference);
        if (at < 0 || onlyPending && outgoing[at].State != "Envoi…") return;
        outgoing[at] = outgoing[at] with { State = state };
        ShowConversation();
    }

    private void OnSent(JsonObject m)
    {
        var ok = Flag(m, "ok");
        var reference = m["ref"]?.GetValue<long>() ?? 0;
        var error = m["error"]?.GetValue<int>() ?? 0;
        Settings.Log(ok ? "SMS accepté par le réseau" : $"SMS refusé par le téléphone (code {error})");
        SetState(reference, ok ? "Envoyé" : $"Non envoyé (code {error})");
        if (ok) { sentTo = Get(m, "address"); RefreshSoon(); }
        else Note("SMS non envoyé : " + Get(m, "address"));
    }

    private void Dial()
    {
        var number = DialNumber.Text.Trim();
        if (number.Length == 0) return;
        if (!link.Connected) Note("Le téléphone n'est pas connecté.");
        else Send(new JsonObject { ["t"] = "call.dial", ["number"] = number });
    }

    // Dockline cannot carry call audio, so the number is handed to Windows' own phone app.
    private void DialWithPhoneLink()
    {
        var installed = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", "Microsoft.YourPhone_8wekyb3d8bbwe"));
        var number = new string(DialNumber.Text.Where(c => char.IsDigit(c) || c == '+').ToArray());
        var target = !installed ? "ms-windows-store://search/?query=Phone%20Link" : number.Length > 0 ? "tel:" + number : "ms-phone:";
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception)
        {
            Note("Windows n'a pas pu ouvrir Mobile connecté.");
            return;
        }
        if (!installed) Note("Mobile connecté n'est pas installé : installe-le, associe ton téléphone, puis réessaie.");
    }

    private void FillCalls(JsonArray list)
    {
        Calls.ItemsSource = list.Select(n =>
        {
            var o = n!.AsObject();
            return new CallItem(Get(o, "number"), Get(o, "name"), Get(o, "kind"), o["date"]!.GetValue<long>(), o["seconds"]!.GetValue<long>());
        }).ToList();
    }

    private void FillApps(JsonObject m)
    {
        if (Flag(m, "first")) apps.Clear();
        foreach (var n in m["apps"]!.AsArray())
        {
            var o = n!.AsObject();
            BitmapImage? icon = null;
            if (Get(o, "icon").Length > 0)
            {
                icon = new BitmapImage();
                icon.BeginInit();
                icon.CacheOption = BitmapCacheOption.OnLoad;
                icon.StreamSource = new MemoryStream(Convert.FromBase64String(Get(o, "icon")));
                icon.EndInit();
            }
            apps.Add(new AppItem(Get(o, "id"), Get(o, "label"), icon));
        }
        ShowApps();
    }

    private void ShowApps()
    {
        var query = AppSearch.Text.Trim();
        Apps.ItemsSource = apps.Where(a => a.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void OnOpened(string state)
    {
        switch (state)
        {
            case "opened":
                NavScreen.IsChecked = true;
                screen.Start();
                break;
            case "asked": Note("Touche la notification sur le téléphone pour ouvrir l'application."); break;
            case "locked": Note("Déverrouille le téléphone, puis recommence."); break;
            default: Note("Application introuvable sur le téléphone."); break;
        }
    }

    private void NewMessage()
    {
        current = null;
        Threads.SelectedItem = null;
        Bubbles.ItemsSource = null;
        history = [];
        Header.Visibility = Visibility.Collapsed;
        Number.Visibility = Visibility.Visible;
        Number.Clear();
        ShowCompose();
        Number.Focus();
    }

    // Nothing can be typed until there is someone to send it to.
    private void ShowCompose()
    {
        var ready = current != null || Number.Visibility == Visibility.Visible;
        Message.IsEnabled = SendButton.IsEnabled = ready;
        Message.Opacity = SendButton.Opacity = ready ? 1 : 0.4;
    }

    private async void SendSms()
    {
        var address = Number.Text.Trim();
        var body = Message.Text;
        if (address.Length == 0 || body.Length == 0) return;
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        outgoing.Add(new Outgoing(now, address, body, now, "Envoi…"));
        ShowConversation();
        if (await link.SendAsync(new JsonObject { ["t"] = "sms.send", ["address"] = address, ["body"] = body, ["ref"] = now }))
        {
            Message.Clear();
            await Task.Delay(30_000);
            SetState(now, "Pas de confirmation du téléphone", true);
        }
        else
        {
            SetState(now, "Non envoyé");
            Note("SMS non envoyé : le téléphone n'est pas connecté.");
        }
    }

    private void AddNotification(JsonObject m)
    {
        var item = new NotifItem(Get(m, "key"), Get(m, "app"), Get(m, "title"), Get(m, "text"), Flag(m, "canReply"));
        RemoveNotification(item.Key);
        notifications.Insert(0, item);
        while (notifications.Count > 100) notifications.RemoveAt(100);
        CountNotifications();
        if (!Flag(m, "old")) Balloon($"{item.App} · {item.Title}", item.Body);
    }

    private void RemoveNotification(string key)
    {
        foreach (var old in notifications.Where(n => n.Key == key).ToList()) notifications.Remove(old);
        CountNotifications();
    }

    private void CountNotifications()
    {
        NotificationsCount.Text = notifications.Count.ToString();
        NotificationsBadge.Visibility = notifications.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoNotification.Visibility = notifications.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Dismiss(List<string> keys)
    {
        if (keys.Count == 0) return;
        var message = new JsonObject { ["t"] = "notif.dismiss", ["keys"] = new JsonArray(keys.Select(k => (JsonNode)k).ToArray()) };
        if (!await link.SendAsync(message))
        {
            Note("Le téléphone n'est pas connecté.");
            return;
        }
        foreach (var key in keys) RemoveNotification(key);
    }

    private async void SendFiles(string[] paths)
    {
        if (!link.Connected)
        {
            Note("Le téléphone n'est pas connecté.");
            return;
        }
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                Note($"Les dossiers ne sont pas envoyés : {name}");
                continue;
            }
            var sent = false;
            try
            {
                await using var source = File.OpenRead(path);
                var size = source.Length;
                FileState.Text = $"Envoi de {name}…";
                FileState.Visibility = Visibility.Visible;
                sent = await outbox.SendAsync(source, name, size,
                    done => FileState.Text = $"Envoi de {name} : {(size == 0 ? 100 : done * 100 / size)} %");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Settings.Log($"fichier : {e.GetType().Name}"); }
            Note(sent ? $"Envoyé au téléphone : {name}" : $"Envoi interrompu : {name}. L'appli du téléphone est-elle en 0.6.0 ?");
        }
        FileState.Visibility = Visibility.Collapsed;
    }

    private async void SendReply()
    {
        if (Reply.Text.Length == 0) return;
        if (Notifications.SelectedItem is not NotifItem n || !n.CanReply)
        {
            Note("Sélectionne une notification qui accepte une réponse.");
            return;
        }
        if (await link.SendAsync(new JsonObject { ["t"] = "notif.reply", ["key"] = n.Key, ["text"] = Reply.Text })) Reply.Clear();
    }

    private void OnCall(string state, string caller)
    {
        if (state == "idle")
        {
            CloseCall();
            return;
        }
        call ??= new CallWindow(() => Send(new JsonObject { ["t"] = "call.answer" }), () => Send(new JsonObject { ["t"] = "call.hangup" }));
        call.Update(state, caller);
        if (!call.IsVisible) call.Show();
    }

    private void CloseCall()
    {
        call?.Close();
        call = null;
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
        tray.ShowBalloonTip(5000, title.Length == 0 ? "Dockline" : title, body, Forms.ToolTipIcon.None);
    }

    private void ShowPairing(bool show)
    {
        if (show)
        {
            using var data = new QRCodeGenerator().CreateQrCode(settings.PairingCode(), QRCodeGenerator.ECCLevel.M);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(8));
            image.EndInit();
            Qr.Source = image;
        }
        QrBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PairButton.Content = show ? "Masquer le QR code" : "Afficher le QR code";
    }

    private void SaveSettings()
    {
        var url = Relay.Text.Trim().TrimEnd('/');
        if (url.Length > 0 && !url.StartsWith("https://"))
        {
            Note("L'adresse du relais doit commencer par https://");
            return;
        }
        settings.Relay = url;
        settings.PhoneIp = PhoneIp.Text.Trim();
        settings.Save();
        ShowPairing(false);
        link.Reconnect();
        Note("Réglages enregistrés");
    }

#if PREVIEW
    public void Demo(string page)
    {
        ShowState("Wi-Fi");
        PhoneName.Text = "Galaxy S25";
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        JsonObject Row(long id, string name, string snippet, long date, bool unread) => new()
        { ["id"] = id, ["address"] = "+212 6 00 00 00 0" + id, ["name"] = name, ["snippet"] = snippet, ["date"] = date, ["unread"] = unread };
        FillThreads(new JsonArray(Row(1, "Salma", "Parfait, à ce soir !", now, false), Row(2, "Yassine", "Tu peux m'envoyer le fichier ?", now - 5_000_000, true),
            Row(3, "Livraison", "Votre colis arrive demain.", now - 90_000_000, true), Row(4, "Maman", "Appelle-moi quand tu peux", now - 200_000_000, false)));
        Select(allThreads[0]);
        JsonObject Line(string body, long date, bool me) => new() { ["body"] = body, ["date"] = date, ["me"] = me };
        FillConversation(new JsonObject { ["id"] = 1L, ["messages"] = new JsonArray(Line("On se retrouve à quelle heure ?", now - 600_000, false),
            Line("19h devant le cinéma, ça te va ?", now - 300_000, true), Line("Parfait, à ce soir !", now, false)) });
        AddNotification(new JsonObject { ["key"] = "a", ["app"] = "WhatsApp", ["title"] = "Karim", ["text"] = "On confirme pour samedi ?", ["canReply"] = true, ["old"] = true });
        AddNotification(new JsonObject { ["key"] = "b", ["app"] = "Agenda", ["title"] = "Réunion", ["text"] = "Dans 10 minutes", ["old"] = true });
        if (page == "notifications") NavNotifications.IsChecked = true;
        if (page == "calls")
        {
            NavCalls.IsChecked = true;
            JsonObject Entry(string number, string name, string kind, long date, long seconds) => new()
            { ["number"] = number, ["name"] = name, ["kind"] = kind, ["date"] = date, ["seconds"] = seconds };
            FillCalls(new JsonArray(Entry("+212 6 00 00 00 01", "Salma", "in", now, 185), Entry("+212 6 00 00 00 02", "Yassine", "missed", now - 5_000_000, 0),
                Entry("+212 5 00 00 00 03", "", "out", now - 90_000_000, 42)));
        }
        if (page == "apps")
        {
            NavApps.IsChecked = true;
            FillApps(new JsonObject { ["first"] = true, ["apps"] = new JsonArray(new[] { "Agenda", "Appareil photo", "Messages", "WhatsApp", "YouTube", "Paramètres" }
                .Select(n => (JsonNode)new JsonObject { ["id"] = n, ["label"] = n }).ToArray()) });
        }
        if (page == "screen") { NavScreen.IsChecked = true; screen.Demo(); }
        if (page == "settings") { NavSettings.IsChecked = true; ShowPairing(true); }
    }
#endif
}
