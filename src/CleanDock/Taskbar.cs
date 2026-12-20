using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// Hides the Windows taskbar while CleanDock runs.
/// Hiding the window alone isn't enough: Windows keeps its space reserved. So the taskbar is also switched
/// to "auto-hide", which frees that space, and Restore() puts back the user's own setting.
/// Restore() must run on every way out (it is wired to exit, crashes and log-off in App).
/// </summary>
internal static class Taskbar
{
    private static int? _savedState;
    private static DispatcherTimer? _timer;
    private static IntPtr _showHook;
    private static WinEventProc? _showHookProc; // kept alive while the hook is installed

    public static bool IsHidden => _savedState is not null;

    public static void Hide()
    {
        if (IsHidden) return;
        _leftForLogon = false;
        try { System.IO.File.Delete(KeepFile); } catch (Exception) { }

        var data = NewAppBarData();
        // The user's own setting. If CleanDock didn't get to put it back last time, the taskbar is still on
        // auto-hide: the setting saved then is the real one.
        _savedState = SavedStateOnDisk() ?? (int)SHAppBarMessage(ABM_GETSTATE, ref data);
        SaveStateOnDisk(_savedState.Value);

        data.lParam = (IntPtr)(_savedState.Value | ABS_AUTOHIDE);
        SHAppBarMessage(ABM_SETSTATE, ref data);
        HideNow();

        // Windows shows the taskbar again on its own now and then (touching the bottom edge, since it's on
        // auto-hide; the Start menu; explorer restarts). Hide it again the moment it appears...
        _showHookProc = OnWindowShown;
        _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _showHookProc, 0, 0, WINEVENT_OUTOFCONTEXT);

        // ...and keep checking, in case an event is missed. Normal priority so a busy dock can't starve it.
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            if (!IsStartOrSearchOpen()) HideNow();
        };
        _timer.Start();
    }

    public static void Restore()
    {
        if (_savedState is not { } saved || _leftForLogon) return;

        _timer?.Stop();
        _timer = null;
        if (_showHook != IntPtr.Zero) UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;

        var data = NewAppBarData();
        data.lParam = (IntPtr)saved;
        SHAppBarMessage(ABM_SETSTATE, ref data);
        foreach (var hwnd in TrayWindows()) ShowWindow(hwnd, SW_SHOWNA);
        _savedState = null;
        DeleteStateOnDisk();
    }

    private static bool _leftForLogon;

    /// <summary>A note that the taskbar was left on auto-hide on purpose at shutdown: the watchdog leaves it so.</summary>
    internal static string KeepFile => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(DockConfig.FilePath)!, "taskbar-keep.txt");

    /// <summary>
    /// The PC is shutting down or signing out, and CleanDock opens again at sign-in: the taskbar is left on auto-hide,
    /// so it doesn't show on the next start while CleanDock is still on its way. The user's own setting stays on disk,
    /// and CleanDock puts it back whenever it stops hiding the taskbar (or the user turns the option off).
    /// </summary>
    public static void LeaveForNextLogon()
    {
        if (_savedState is null) return;
        _leftForLogon = true;
        _timer?.Stop();
        if (_showHook != IntPtr.Zero) UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;
        try { System.IO.File.WriteAllText(KeepFile, "1"); } catch (Exception) { }
    }

    /// <summary>
    /// For the watchdog, after CleanDock ended without putting the taskbar back: restores the setting saved on
    /// disk and shows the taskbar. Does nothing if CleanDock already did it.
    /// </summary>
    public static void RestoreFromDisk()
    {
        if (System.IO.File.Exists(KeepFile)) return; // left on auto-hide on purpose for the next sign-in
        if (SavedStateOnDisk() is not { } saved) return;
        var data = NewAppBarData();
        data.lParam = (IntPtr)saved;
        SHAppBarMessage(ABM_SETSTATE, ref data);
        foreach (var hwnd in TrayWindows()) ShowWindow(hwnd, SW_SHOWNA);
        DeleteStateOnDisk();
    }

    // The user's setting, on disk while the taskbar is hidden: it outlives CleanDock if CleanDock is killed.
    internal static string StateFile => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(DockConfig.FilePath)!, "taskbar-state.txt");

    private static int? SavedStateOnDisk()
    {
        try { return System.IO.File.Exists(StateFile) && int.TryParse(System.IO.File.ReadAllText(StateFile).Trim(), out var state) ? state : null; }
        catch (Exception) { return null; }
    }

    private static void SaveStateOnDisk(int state)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StateFile)!);
            System.IO.File.WriteAllText(StateFile, state.ToString());
        }
        catch (Exception) { }
    }

    private static void DeleteStateOnDisk()
    {
        try { System.IO.File.Delete(StateFile); }
        catch (Exception) { }
    }

    private static void OnWindowShown(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;

        var className = new StringBuilder(64);
        GetClassName(hwnd, className, className.Capacity);
        if (className.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" && !IsStartOrSearchOpen())
            ShowWindow(hwnd, SW_HIDE);
    }

    private static void HideNow()
    {
        foreach (var hwnd in TrayWindows())
        {
            if (IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_HIDE);
        }
    }

    private static IEnumerable<IntPtr> TrayWindows()
    {
        var main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;

        var other = IntPtr.Zero;
        while ((other = FindWindowEx(IntPtr.Zero, other, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            yield return other;
    }

    // The Start menu and search briefly need the taskbar; leave it alone while they are open.
    private static bool IsStartOrSearchOpen()
    {
        var className = new StringBuilder(256);
        GetClassName(GetForegroundWindow(), className, className.Capacity);
        return className.ToString() is "Windows.UI.Core.CoreWindow" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    private static APPBARDATA NewAppBarData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = FindWindow("Shell_TrayWnd", null),
    };

    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private const int OBJID_WINDOW = 0;

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;
    private const uint ABM_GETSTATE = 0x4;
    private const uint ABM_SETSTATE = 0xA;
    private const int ABS_AUTOHIDE = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
