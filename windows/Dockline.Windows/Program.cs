namespace Dockline;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var single = new Mutex(true, "Dockline.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("Dockline est déjà ouvert (icône près de l'horloge).", "Dockline");
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
