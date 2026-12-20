using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// A second, idle copy of CleanDock that only waits for the dock to end. If the dock was killed (Task Manager,
/// a crash too hard to catch) without putting things back, the watchdog does it: the Windows taskbar and its
/// setting, and Windows' minimize animation (CleanDock switches it off for a moment around the genie).
/// It starts as "CleanDock.exe --watchdog &lt;dock's process id&gt;" and opens no window.
/// </summary>
internal static class Watchdog
{
    public const string Argument = "--watchdog";
    private const string DetachedArgument = "--detached";

    /// <summary>Starts the watchdog for this dock.</summary>
    public static void Start()
    {
        try
        {
            if (StorePackage.IsPackaged && StartOutsidePackage()) return;
            if (Environment.ProcessPath is not { } exe) return;
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add(Argument);
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(info);
        }
        catch (Exception)
        {
            // No watchdog: the dock still restores everything itself on a normal exit.
        }
    }

    /// <summary>
    /// In the Store package, every copy of CleanDock.exe belongs to the app (even one started from outside), and
    /// Task Manager's "End task" ends them all, the watchdog with the dock. So there the watchdog is watchdog.ps1,
    /// run by Windows PowerShell, which is not part of the package and survives.
    /// </summary>
    private static bool StartOutsidePackage()
    {
        var script = System.IO.Path.Combine(AppContext.BaseDirectory, "watchdog.ps1");
        var powershell = System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!System.IO.File.Exists(script) || !System.IO.File.Exists(powershell)) return false;

        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", script })
            info.ArgumentList.Add(arg);
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(Taskbar.StateFile);
        Process.Start(info);
        return true;
    }

    /// <summary>The watchdog itself: waits for the dock, then puts back whatever it left behind.</summary>
    public static void Run(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var pid)) return;

        // Task Manager's "End task" also ends the programs the dock started. So this first copy starts a second one
        // and leaves at once: the second no longer hangs from the dock, and it is the one that waits.
        if (!args.Contains(DetachedArgument))
        {
            try
            {
                if (Environment.ProcessPath is { } exe)
                {
                    var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                    info.ArgumentList.Add(Argument);
                    info.ArgumentList.Add(args[1]);
                    info.ArgumentList.Add(DetachedArgument);
                    Process.Start(info);
                    return;
                }
            }
            catch (Exception)
            {
                // Then this copy waits itself.
            }
        }
        try
        {
            using var dock = Process.GetProcessById(pid);
            dock.WaitForExit();
        }
        catch (ArgumentException)
        {
            // Already gone.
        }

        Taskbar.RestoreFromDisk();
        DesktopIcons.Restore(); // only if the desktop stacks had hidden them
        RestoreMinimizeAnimation();
    }

    /// <summary>Switches the minimize animation back on if it's on in the user's settings but off right now.</summary>
    private static void RestoreMinimizeAnimation()
    {
        var saved = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop\WindowMetrics", "MinAnimate", null) as string;
        if (saved != "1") return;
        var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
        if (!SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0) || info.iMinAnimate != 0) return;
        info.iMinAnimate = 1;
        SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, 0);
    }

    private const uint SPI_GETANIMATION = 0x0048, SPI_SETANIMATION = 0x0049;

    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO info, uint winIni);
}
