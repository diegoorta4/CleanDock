using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace CDock;

/// <summary>
/// The dock's frosted-glass box. It sits behind the icons window, which holds nothing but icons,
/// so icons can grow above the glass without being clipped. See <see cref="Native.MakeFrostedGlass"/>.
/// </summary>
internal sealed class GlassWindow : Window
{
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
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);
            Native.MakeFrostedGlass(hwnd);
        };
    }

    /// <summary>The native window, once shown. MainWindow moves and sizes it directly.</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
}
