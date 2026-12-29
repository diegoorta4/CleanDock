using System.Windows;

namespace CleanDock;

public partial class App : Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        DockConfig.MoveOldFolder();

        // The watchdog copy: no window, it only waits for the dock to end.
        if (e.Args.Length > 0 && e.Args[0] == Watchdog.Argument)
        {
            Watchdog.Run(e.Args);
            Shutdown();
            return;
        }

        // Just updated: wait for the old copy to quit, then clear away its file.
        Updater.FinishUpdate(e.Args);

        // Only one dock at a time.
        _singleInstance = new Mutex(true, @"Local\CleanDock.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        AutoStart.FollowMove();

        // The Windows taskbar goes away first thing, before the dock is even built, so it shows as little as possible.
        var startConfig = DockConfig.Load();
        if (startConfig.HideTaskbar) Taskbar.Hide();
        else
        {
            try { System.IO.File.Delete(Taskbar.KeepFile); } catch (Exception) { }
            Taskbar.RestoreFromDisk(); // left on auto-hide at the last shutdown, but no longer wanted
        }

        // Whatever happens, never leave the user without the Windows taskbar, or with a window left invisible mid-genie.
        DispatcherUnhandledException += (_, args) =>
        {
            LogError(args.Exception);
            RestoreDesktop();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            LogError(args.ExceptionObject as Exception);
            RestoreDesktop();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreDesktop();
        SessionEnding += (_, _) =>
        {
            // Shutting down with CleanDock set to open at sign-in: the taskbar stays out of sight for the next start.
            if (AutoStart.IsOn) Taskbar.LeaveForNextLogon();
            RestoreDesktop();
        };
#if STORE
        StorePackage.WatchForRemoval(() => Dispatcher.Invoke(RestoreDesktop));
#endif

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();

        // If the dock is ever killed, the watchdog gives back the Windows taskbar.
        Watchdog.Start();

        // Once a day, a new version on GitHub is offered (not in the Store version).
        Updater.Start(() => CleanDock.MainWindow.Config);

        // Read the installed apps and their icons in spare moments, so the Launchpad opens at once.
        AppCatalog.WarmUp(Dispatcher);

        // Memory used by big windows goes back to Windows when they close.
        Memory.Watch();
    }

    /// <summary>Notes what went wrong in %AppData%\CleanDock\error.log, so a crash can be looked into.</summary>
    private static void LogError(Exception? error)
    {
        try
        {
            var folder = System.IO.Path.GetDirectoryName(DockConfig.FilePath)!;
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "error.log"), $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{error}\n\n");
        }
        catch (Exception)
        {
            // Nothing more can be done.
        }
    }

    private static void RestoreDesktop()
    {
        Genie.RevealAll();
        DesktopLayout.Stop(); // what the taskbar pushes from here on isn't the user's layout
        TopBar.Unregister();
        Taskbar.Restore();
        DesktopIcons.Restore();
        ShakeToFind.RestoreCursors();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        WinKey.Uninstall();
        VolumeHud.UninstallKeys();
        Genie.StopWatching();
        RestoreDesktop();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
