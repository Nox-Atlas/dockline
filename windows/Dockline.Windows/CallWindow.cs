using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dockline;

/// <summary>The incoming call card, above the other windows at the bottom right.</summary>
sealed class CallWindow : Window
{
    private readonly TextBlock kind = new() { FontSize = 12, FontWeight = FontWeights.Bold };
    private readonly TextBlock who = new() { FontSize = 17, FontWeight = FontWeights.ExtraBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button answer = new() { Content = "Décrocher", Width = 126, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button hangUp = new() { Width = 126 };
    private string caller = "";

    public CallWindow(Action onAnswer, Action onHangUp)
    {
        Title = "Appel";
        Width = 300;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SetResourceReference(FontFamilyProperty, "Font");
        SetResourceReference(ForegroundProperty, "Ink");
        kind.SetResourceReference(TextBlock.ForegroundProperty, "Mute");
        answer.SetResourceReference(StyleProperty, "Primary");
        hangUp.SetResourceReference(StyleProperty, "Danger");
        answer.Click += (_, _) => onAnswer();
        hangUp.Click += (_, _) => onHangUp();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(answer);
        buttons.Children.Add(hangUp);
        var column = new StackPanel();
        column.Children.Add(kind);
        column.Children.Add(who);
        column.Children.Add(buttons);
        var card = new Border { Child = column };
        card.SetResourceReference(StyleProperty, "Panel");
        Content = card;
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 16;
            Top = area.Bottom - ActualHeight - 16;
        };
    }

    public void Update(string state, string name)
    {
        if (name.Length > 0) caller = name;
        var ringing = state == "ringing";
        kind.Text = ringing ? "Appel entrant" : "En communication sur le téléphone";
        who.Text = caller.Length > 0 ? caller : "Numéro masqué";
        answer.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
        hangUp.Content = ringing ? "Refuser" : "Raccrocher";
        hangUp.Width = ringing ? 126 : 260;
    }
}
