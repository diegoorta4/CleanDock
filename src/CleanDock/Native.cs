using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace CleanDock;

internal static class Native
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    /// <summary>Keeps a window out of Alt+Tab and stops it from stealing focus when clicked.</summary>
    public static void MakeToolWindow(IntPtr hwnd, bool clickThrough = false)
    {
        var style = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (clickThrough) style |= WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    /// <summary>Keeps a window out of Alt+Tab but, unlike <see cref="MakeToolWindow"/>, lets it take the keyboard.</summary>
    public static void HideFromAltTab(IntPtr hwnd) =>
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);

    /// <summary>
    /// Brings a window to the front with keyboard focus even when CleanDock isn't the active app
    /// (Windows normally refuses that), by briefly sharing input with the app that is.
    /// </summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        var theirThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var ourThread = GetCurrentThreadId();
        var attached = theirThread != ourThread && AttachThreadInput(ourThread, theirThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(ourThread, theirThread, false);
        }
    }

    /// <summary>
    /// Frosted glass with rounded corners for a normal (non-layered) WPF window.
    /// What works, found by testing on Windows 11:
    /// - The blur is Windows' "blur behind" accent, which keeps blurring though CleanDock's windows never take focus
    ///   (Mica and the system acrylic backdrop turn solid on inactive windows).
    /// - The accent ignores clip regions, so the rounded corners come from Windows 11's own corner rounding,
    ///   which only offers one radius (8 px at 100 % scale) and needs a non-layered window.
    /// </summary>
    public static void MakeFrostedGlass(IntPtr hwnd, bool roundCorners = true) => MakeFrostedGlass(hwnd, roundCorners, Theme.Blur);

    /// <summary>The same, choosing whether what's behind is blurred or shows through clear.</summary>
    public static void MakeFrostedGlass(IntPtr hwnd, bool roundCorners, bool blur)
    {
        // Let the blur show through wherever WPF draws nothing.
        HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;

        // Without blur: a clear "gradient" accent (fully transparent color), so only WPF's tint shows.
        var accent = blur
            ? new AccentPolicy { AccentState = AccentEnableBlurBehind }
            : new AccentPolicy { AccentState = AccentEnableTransparentGradient, AccentFlags = 2, GradientColor = 0 };
        var size = Marshal.SizeOf<AccentPolicy>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData { Attribute = WcaAccentPolicy, Data = ptr, SizeOfData = size };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        var round = roundCorners ? DwmwcpRound : DwmwcpDoNotRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        var noBorder = DwmwaColorNone; // CleanDock draws its own light border instead of Windows' dark one
        DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
    }

    /// <summary>The corner radius Windows 11 gives rounded windows, in DIPs.</summary>
    public const double WindowCornerRadius = 8;

    private const int WcaAccentPolicy = 19;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableTransparentGradient = 2;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
