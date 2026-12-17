using System.Windows;

namespace CDock;

public partial class App : Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Only one dock at a time.
        _singleInstance = new Mutex(true, @"Local\CDock.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        // Whatever happens, never leave the user without the Windows taskbar, or with a window left invisible mid-genie.
        DispatcherUnhandledException += (_, _) => RestoreDesktop();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => RestoreDesktop();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreDesktop();
        SessionEnding += (_, _) => RestoreDesktop();

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();

        // Read the installed apps and their icons in spare moments, so the Launchpad opens at once.
        AppCatalog.WarmUp(Dispatcher);
    }

    private static void RestoreDesktop()
    {
        Genie.RevealAll();
        TopBar.Unregister();
        Taskbar.Restore();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        WinKey.Uninstall();
        Genie.StopWatching();
        RestoreDesktop();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
