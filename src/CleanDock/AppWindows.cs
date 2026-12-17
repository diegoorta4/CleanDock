using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanDock;

/// <summary>A top-level window that would show on the Windows taskbar.</summary>
internal sealed record AppWindow(IntPtr Hwnd, string ExePath, string? AppId);

/// <summary>Finds the open app windows and brings them forward, minimizes or closes them.</summary>
internal static class AppWindows
{
    private static readonly int OwnProcessId = Environment.ProcessId;

    // Process and app id lookups are cached per window: they don't change while a window lives.
    private static Dictionary<IntPtr, AppWindow> _cache = [];

    /// <summary>Open app windows, front-most first.</summary>
    public static List<AppWindow> Enumerate()
    {
        var found = new List<AppWindow>();
        var cache = new Dictionary<IntPtr, AppWindow>();

        EnumWindows((hwnd, _) =>
        {
            if (!IsAppWindow(hwnd)) return true;

            if (!_cache.TryGetValue(hwnd, out var window))
            {
                window = Describe(hwnd);
                if (window is null) return true;
            }

            cache[hwnd] = window;
            found.Add(window);
            return true;
        }, IntPtr.Zero);

        _cache = cache;
        return found;
    }

    /// <summary>The window the user is working in, as the top-level window that owns it.</summary>
    public static IntPtr Foreground() => RootOwner(GetForegroundWindow());

    /// <summary>The top-level window a window belongs to (a dialog's main window).</summary>
    public static IntPtr RootOwner(IntPtr hwnd)
    {
        var root = GetAncestor(hwnd, GA_ROOTOWNER);
        return root != IntPtr.Zero ? root : hwnd;
    }

    public static void Activate(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        // Allowed because the user just clicked the dock: the last input went to this process.
        SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Brings all of an app's windows forward, keeping their order, like clicking an app in the Mac dock.
    /// Minimized windows stay minimized unless all of them are.
    /// </summary>
    public static void BringToFront(IReadOnlyList<IntPtr> windows)
    {
        var shown = windows.Where(w => !IsIconic(w)).ToList();
        if (shown.Count == 0)
        {
            Activate(windows[0]);
            return;
        }

        // From the back-most to the second: raise each without activating, then activate the front one.
        for (var i = shown.Count - 1; i > 0; i--)
            SetWindowPos(shown[i], HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Activate(shown[0]);
    }

    public static string Title(IntPtr hwnd)
    {
        var title = new StringBuilder(GetWindowTextLength(hwnd) + 1);
        GetWindowText(hwnd, title, title.Capacity);
        return title.ToString();
    }

    public static bool IsMinimized(IntPtr hwnd) => IsIconic(hwnd);

    public static bool Exists(IntPtr hwnd) => IsWindow(hwnd);

    public static void Minimize(IntPtr hwnd) => ShowWindow(hwnd, SW_MINIMIZE);


    /// <summary>Restores a minimized window without bringing it to the front.</summary>
    public static void ShowWithoutActivating(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
    }

    /// <summary>True for the desktop itself (the wallpaper window).</summary>
    public static bool IsDesktop(IntPtr hwnd)
    {
        var className = new StringBuilder(64);
        GetClassName(hwnd, className, className.Capacity);
        return className.ToString() is "Progman" or "WorkerW";
    }

    /// <summary>The program file of the process that owns a window, or null.</summary>
    public static string? ExePathOf(IntPtr hwnd) => _cache.TryGetValue(hwnd, out var w) ? w.ExePath : Describe(hwnd)?.ExePath;

    /// <summary>True if the window belongs to CleanDock itself.</summary>
    public static bool IsOwn(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == OwnProcessId;
    }

    public static void Close(IntPtr hwnd) => PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    // Roughly the rules the taskbar and Alt+Tab use.
    private static bool IsAppWindow(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;

        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        var forcedOnTaskbar = (ex & WS_EX_APPWINDOW) != 0;
        if (!forcedOnTaskbar && (ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return false;

        // Hidden by Windows (suspended Store apps, windows on other virtual desktops).
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;

        if (GetWindowTextLength(hwnd) == 0) return false;

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == OwnProcessId) return false;

        var className = new StringBuilder(64);
        GetClassName(hwnd, className, className.Capacity);
        return className.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    private static AppWindow? Describe(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return DescribeByName(hwnd, pid);

        try
        {
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            if (!QueryFullProcessImageName(process, 0, path, ref size)) return DescribeByName(hwnd, pid);
            var exePath = path.ToString();

            // Store apps have an app id on their process. Classic Store apps live inside
            // ApplicationFrameHost, so their id is only on the window.
            var appId = ProcessAppId(process);
            if (appId is null && Path.GetFileName(exePath).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                appId = WindowAppId(hwnd);

            return new AppWindow(hwnd, exePath, appId);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>
    /// For windows of processes CleanDock may not look into, such as the pending administrator prompt
    /// (consent.exe runs as SYSTEM): the process name is still known, and system programs live in System32.
    /// </summary>
    private static AppWindow? DescribeByName(IntPtr hwnd, int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            var file = process.ProcessName + ".exe";
            var system = Path.Combine(Environment.SystemDirectory, file);
            return new AppWindow(hwnd, File.Exists(system) ? system : file, null);
        }
        catch
        {
            return null;
        }
    }

    private static string? ProcessAppId(IntPtr process)
    {
        var length = 512u;
        var id = new StringBuilder((int)length);
        return GetApplicationUserModelId(process, ref length, id) == 0 ? id.ToString() : null;
    }

    private static string? WindowAppId(IntPtr hwnd)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return null;
        try
        {
            var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try { return value.vt == VT_LPWSTR ? Marshal.PtrToStringUni(value.p) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint GW_OWNER = 4;
    private const uint GA_ROOTOWNER = 3;
    private const int DWMWA_CLOAKED = 14;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_CLOSE = 0x0010;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const ushort VT_LPWSTR = 31;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort reserved1, reserved2, reserved3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);


    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder appId);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);
}
