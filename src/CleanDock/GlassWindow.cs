using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace CleanDock;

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

        Content = _box;
        ApplyTheme();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);
            Native.MakeFrostedGlass(hwnd);
        };
        Theme.Changed += ApplyTheme;
    }

    private readonly Border _box = new()
    {
        CornerRadius = new CornerRadius(Native.WindowCornerRadius),
        BorderThickness = new Thickness(1),
    };

    /// <summary>Light or dark glass, as see-through and blurred as the settings say.</summary>
    private void ApplyTheme()
    {
        _box.Background = Theme.Brush(Theme.DockFill);
        _box.BorderBrush = Theme.Brush(Theme.DockBorder);
        if (Handle != IntPtr.Zero) Native.MakeFrostedGlass(Handle);
    }

    /// <summary>The native window, once shown. MainWindow moves and sizes it directly.</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
}
