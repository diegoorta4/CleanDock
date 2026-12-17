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

        // Whatever happens, never leave the user without the Windows taskbar.
        DispatcherUnhandledException += (_, _) => Taskbar.Restore();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Taskbar.Restore();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Taskbar.Restore();
        SessionEnding += (_, _) => Taskbar.Restore();

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();

        // Read the installed apps and their icons in spare moments, so the Launchpad opens at once.
        AppCatalog.WarmUp(Dispatcher);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        WinKey.Uninstall();
        Taskbar.Restore();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
