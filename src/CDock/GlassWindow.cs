using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace CDock;

/// <summary>
/// The dock's frosted-glass box. It sits behind the icons window, which holds nothing but icons,
/// so icons can grow above the glass without being clipped.
/// </summary>
/// <remarks>
/// What works, found by testing on Windows 11:
/// - The blur is Windows' "blur behind" accent, which keeps blurring though the dock never takes focus
///   (Mica and the system acrylic backdrop turn solid on inactive windows).
/// - The accent ignores clip regions, so the rounded corners come from Windows 11's own corner rounding,
///   which only offers one radius (8 px at 100 % scale). That needs a normal, non-layered window.
/// </remarks>
internal sealed class GlassWindow : Window
{
    /// <summary>Matches Windows 11's rounded window corners.</summary>
    private const double CornerRadiusDip = 8;

    public GlassWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 1;
        Height = 1;

        Content = new Border
        {
            CornerRadius = new CornerRadius(CornerRadiusDip),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);

            // Let the blur show through wherever WPF draws nothing.
            HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            EnableBlur(hwnd);

            var round = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
            var noBorder = DwmwaColorNone; // our own light border replaces Windows' dark one
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
        };
    }

    /// <summary>Moves and sizes the glass, in DIPs.</summary>
    public void Place(Rect rect)
    {
        Left = rect.Left;
        Top = rect.Top;
        Width = rect.Width;
        Height = rect.Height;
    }

    private static void EnableBlur(IntPtr hwnd)
    {
        var accent = new AccentPolicy { AccentState = AccentEnableBlurBehind };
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
    }

    private const int WcaAccentPolicy = 19;
    private const int AccentEnableBlurBehind = 3;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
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

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
