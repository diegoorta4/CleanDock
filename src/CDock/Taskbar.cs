using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace CDock;

/// <summary>
/// Hides the Windows taskbar while CDock runs.
/// Hiding the window alone isn't enough: Windows keeps its space reserved. So the taskbar is also switched
/// to "auto-hide", which frees that space, and Restore() puts back the user's own setting.
/// Restore() must run on every way out (it is wired to exit, crashes and log-off in App).
/// </summary>
internal static class Taskbar
{
    private static int? _savedState;
    private static DispatcherTimer? _timer;

    public static bool IsHidden => _savedState is not null;

    public static void Hide()
    {
        if (IsHidden) return;

        var data = NewAppBarData();
        _savedState = (int)SHAppBarMessage(ABM_GETSTATE, ref data);

        data.lParam = (IntPtr)(_savedState.Value | ABS_AUTOHIDE);
        SHAppBarMessage(ABM_SETSTATE, ref data);
        HideNow();

        // Windows shows the taskbar again on its own now and then (Start menu, explorer restarts),
        // so keep checking.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            if (!IsStartOrSearchOpen()) HideNow();
        };
        _timer.Start();
    }

    public static void Restore()
    {
        if (_savedState is not { } saved) return;

        _timer?.Stop();
        _timer = null;

        var data = NewAppBarData();
        data.lParam = (IntPtr)saved;
        SHAppBarMessage(ABM_SETSTATE, ref data);
        foreach (var hwnd in TrayWindows()) ShowWindow(hwnd, SW_SHOWNA);
        _savedState = null;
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
