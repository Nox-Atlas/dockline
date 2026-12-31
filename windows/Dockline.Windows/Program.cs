using System.Windows;

namespace Dockline;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
#if PREVIEW
        Preview.Run(args.Length > 0 ? args[0] : ".");
#else
        using var single = new Mutex(true, "Dockline.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("Dockline est déjà ouvert (icône près de l'horloge).", "Dockline");
            return;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Apply(app, Theme.SystemIsDark);
        var window = new MainWindow(Settings.Load());
        window.Start();
        app.Run();
#endif
    }
}
