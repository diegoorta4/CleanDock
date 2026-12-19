using System.Runtime.InteropServices;
using System.Windows;

namespace CleanDock;

/// <summary>One screen: where it is and its work area, in pixels, and in DIPs for WPF windows.</summary>
internal sealed record ScreenInfo(string Device, Int32Rect Bounds, Int32Rect Work, bool IsPrimary)
{
    public Rect BoundsDip => Screens.ToDip(Bounds);
    public Rect WorkDip => Screens.ToDip(Work);

    public bool Contains(int x, int y) => x >= Bounds.X && x < Bounds.X + Bounds.Width && y >= Bounds.Y && y < Bounds.Y + Bounds.Height;
}

/// <summary>The screens connected to the PC (the dock and the menu bar go on each one).</summary>
internal static class Screens
{
    /// <summary>Every screen, the main one first.</summary>
    public static IReadOnlyList<ScreenInfo> All()
    {
        var list = new List<ScreenInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            if (Describe(monitor) is { } screen) list.Add(screen);
            return true;
        }, IntPtr.Zero);
        if (list.Count == 0) list.Add(Fallback());
        return list.OrderByDescending(s => s.IsPrimary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToList();
    }

    public static ScreenInfo Primary => All()[0];

    /// <summary>The screen a point (in pixels) is on, or the nearest one.</summary>
    public static ScreenInfo FromPixel(int x, int y) =>
        Describe(MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST)) ?? Primary;

    /// <summary>The screen a point (in DIPs) is on, or the nearest one.</summary>
    public static ScreenInfo FromDip(Point point) =>
        FromPixel((int)Math.Round(point.X * Scale), (int)Math.Round(point.Y * Scale));

    /// <summary>The screen most of a window is on.</summary>
    public static ScreenInfo FromWindow(IntPtr hwnd) =>
        Describe(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)) ?? Primary;

    /// <summary>The screen the mouse is on.</summary>
    public static ScreenInfo AtCursor()
    {
        GetCursorPos(out var cursor);
        return FromPixel(cursor.X, cursor.Y);
    }

    /// <summary>The work area (the screen minus bars) around a point in DIPs: menus and previews stay inside it.</summary>
    public static Rect WorkAreaAt(Point dip) => FromDip(dip).WorkDip;

    /// <summary>Pixels per DIP. CleanDock follows the system's scale, the same on every screen.</summary>
    public static double Scale
    {
        get
        {
            try { return Math.Max(1, GetDpiForSystem()) / 96.0; }
            catch (EntryPointNotFoundException) { return 1; }
        }
    }

    public static Rect ToDip(Int32Rect r)
    {
        var scale = Scale;
        return new Rect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale);
    }

    private static ScreenInfo? Describe(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return null;
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;
        static Int32Rect Rect(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return new ScreenInfo(info.szDevice, Rect(info.rcMonitor), Rect(info.rcWork), (info.dwFlags & MONITORINFOF_PRIMARY) != 0);
    }

    private static ScreenInfo Fallback()
    {
        var w = (int)Math.Round(SystemParameters.PrimaryScreenWidth * Scale);
        var h = (int)Math.Round(SystemParameters.PrimaryScreenHeight * Scale);
        return new ScreenInfo("primary", new Int32Rect(0, 0, w, h), new Int32Rect(0, 0, w, h), true);
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MONITORINFOF_PRIMARY = 1;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
