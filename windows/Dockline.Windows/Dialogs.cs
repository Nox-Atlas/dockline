using QRCoder;

namespace Dockline;

sealed class PairForm : Form
{
    public PairForm(Settings settings)
    {
        Text = "Associer le téléphone";
        ClientSize = new Size(380, 460);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;

        using var data = new QRCodeGenerator().CreateQrCode(settings.PairingCode(), QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = Image.FromStream(new MemoryStream(png)) };
        var help = new Label
        {
            Dock = DockStyle.Bottom, Height = 80, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Sur le téléphone : Dockline > Scanner le QR code du PC.\nNe montre ce code à personne : il donne accès à tes messages."
        };
        Controls.Add(picture);
        Controls.Add(help);
    }
}

sealed class SettingsForm : Form
{
    public SettingsForm(Settings settings)
    {
        Text = "Réglages";
        ClientSize = new Size(420, 210);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;

        var ip = new TextBox { Left = 15, Top = 35, Width = 390, Text = settings.PhoneIp };
        var relay = new TextBox { Left = 15, Top = 95, Width = 390, Text = settings.Relay, PlaceholderText = "https://dockline-relay.….workers.dev" };
        var ok = new Button { Text = "Enregistrer", Left = 295, Top = 165, Width = 110, DialogResult = DialogResult.OK };
        Controls.AddRange(new Control[]
        {
            new Label { Left = 12, Top = 12, AutoSize = true, Text = "Adresse IP du téléphone en Wi-Fi (facultatif)" }, ip,
            new Label { Left = 12, Top = 72, AutoSize = true, Text = "Adresse du relais (pour la 5G)" }, relay,
            new Label { Left = 12, Top = 125, AutoSize = true, Text = "Après avoir changé le relais, rescanne le QR code." }, ok
        });
        AcceptButton = ok;
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            var url = relay.Text.Trim().TrimEnd('/');
            if (url.Length > 0 && !url.StartsWith("https://"))
            {
                MessageBox.Show("L'adresse du relais doit commencer par https://", "Dockline");
                e.Cancel = true;
                return;
            }
            settings.Relay = url;
            settings.PhoneIp = ip.Text.Trim();
        };
    }
}

sealed class CallForm : Form
{
    private readonly Label who = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 13) };
    private readonly Button answer = new() { Text = "Décrocher", Width = 130, Height = 38 };

    public CallForm(Action onAnswer, Action onHangUp)
    {
        Text = "Appel";
        ClientSize = new Size(300, 140);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - 320, area.Bottom - 190);

        var hangUp = new Button { Text = "Raccrocher", Width = 130, Height = 38 };
        answer.Click += (_, _) => onAnswer();
        hangUp.Click += (_, _) => onHangUp();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(12, 4, 0, 0) };
        buttons.Controls.AddRange(new Control[] { answer, hangUp });
        Controls.Add(who);
        Controls.Add(buttons);
    }

    public void Update(string state, string caller)
    {
        if (caller.Length > 0) who.Tag = caller;
        var name = who.Tag as string ?? "Numéro masqué";
        who.Text = (state == "ringing" ? "Appel entrant\n" : "En communication (sur le téléphone)\n") + name;
        answer.Visible = state == "ringing";
    }

    protected override bool ShowWithoutActivation => true;
}
