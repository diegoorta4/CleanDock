using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;
using Color = System.Windows.Media.Color;

namespace CleanDock;

/// <summary>
/// The dock's frosted-glass box. It sits behind the icons window, which holds nothing but icons,
/// so icons can grow above the glass without being clipped.
/// </summary>
/// <remarks>
/// Windows' blur accent (<see cref="Native.MakeFrostedGlass"/>) only comes with Windows 11's fixed 8 px corners: it
/// ignores the window's region. So the glass is drawn with Windows.UI.Composition instead: the blurred backdrop
/// (a host backdrop brush), the tint and the thin border, under a rounded clip that's smoothed at any radius. The
/// window itself is see-through (its frame extended over it). If that can't be set up, the old accent is used.
/// </remarks>
internal sealed class GlassWindow : Window
{
    private static Compositor? _compositor;
    private static object? _queue;

    private DesktopWindowTarget? _target;
    private ContainerVisual? _root;
    private SpriteVisual? _blur, _tint;
    private CompositionRoundedRectangleGeometry? _clip, _outline;
    private CompositionSpriteShape? _line;
    private ShapeVisual? _shapes;
    private Vector2 _size;
    private double _roundness = 0.28;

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

        SourceInitialized += (_, _) =>
        {
            var hwnd = Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);
            if (!UseComposition(hwnd))
            {
                Content = _box;
                Native.MakeFrostedGlass(hwnd);
            }
            ApplyTheme();
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        };
        Theme.Changed += ApplyTheme;
    }

    /// <summary>The fallback: WPF's rounded box on Windows' blur accent.</summary>
    private readonly Border _box = new()
    {
        CornerRadius = new CornerRadius(Native.WindowCornerRadius),
        BorderThickness = new Thickness(1),
    };

    /// <summary>How round the corners are: the radius as a share of the box's short side ("small", "medium", "large").</summary>
    public void SetCorners(string corners)
    {
        _roundness = corners switch { "small" => 0.12, "large" => 0.42, _ => 0.28 };
        Resize(_size);
    }

    private bool UseComposition(IntPtr hwnd)
    {
        try
        {
            if (_compositor is null)
            {
                // Composition needs a dispatcher queue on this (WPF's) thread.
                if (CreateDispatcherQueueController(new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2, ApartmentType = 0 }, out var queue) != 0) return false;
                _queue = queue;
                _compositor = new Compositor();
            }
            var c = _compositor;

            HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            int value = 1; // no Windows corners: the clip makes them
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref value, sizeof(int));
            value = DwmwaColorNone;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref value, sizeof(int));
            value = 1; // the backdrop brush is black without this
            DwmSetWindowAttribute(hwnd, DwmwaUseHostBackdropBrush, ref value, sizeof(int));

            var interop = WinRT.CastExtensions.As<ICompositorDesktopInterop>(c);
            interop.CreateDesktopWindowTarget(hwnd, false, out var target);
            _target = DesktopWindowTarget.FromAbi(target);

            _root = c.CreateContainerVisual();
            _clip = c.CreateRoundedRectangleGeometry();
            _root.Clip = c.CreateGeometricClip(_clip);
            _blur = c.CreateSpriteVisual();
            _blur.Brush = c.CreateHostBackdropBrush();
            _tint = c.CreateSpriteVisual();
            _shapes = c.CreateShapeVisual();
            _outline = c.CreateRoundedRectangleGeometry();
            _line = c.CreateSpriteShape(_outline);
            _shapes.Shapes.Add(_line);
            _root.Children.InsertAtTop(_blur);
            _root.Children.InsertAtTop(_tint);
            _root.Children.InsertAtTop(_shapes);
            _target.Root = _root;
            return true;
        }
        catch (Exception)
        {
            _target = null;
            _root = null;
            return false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SIZE)
        {
            var size = (long)lParam;
            Resize(new Vector2(size & 0xFFFF, (size >> 16) & 0xFFFF));
        }
        return IntPtr.Zero;
    }

    /// <summary>Fits the glass to the window's size in pixels.</summary>
    private void Resize(Vector2 size)
    {
        _size = size;
        if (_root is null || _clip is null || _outline is null || _line is null) return;
        var scale = (float)Math.Max(1, VisualTreeHelper.GetDpi(this).DpiScaleX);
        var radius = (float)Math.Min(size.X, size.Y) * (float)_roundness;
        _root.Size = size;
        _blur!.Size = size;
        _tint!.Size = size;
        _shapes!.Size = size;
        _clip.Size = size;
        _clip.CornerRadius = new Vector2(radius, radius);
        // The 1 DIP border, drawn just inside the edge.
        var half = scale / 2;
        _outline.Offset = new Vector2(half, half);
        _outline.Size = new Vector2(Math.Max(0, size.X - scale), Math.Max(0, size.Y - scale));
        _outline.CornerRadius = new Vector2(Math.Max(0, radius - half), Math.Max(0, radius - half));
        _line.StrokeThickness = scale;
    }

    /// <summary>Light or dark glass, as see-through and blurred as the settings say.</summary>
    private void ApplyTheme()
    {
        if (_root is not null && _compositor is not null)
        {
            _tint!.Brush = _compositor.CreateColorBrush(ToWinRT(Theme.DockFill));
            _line!.StrokeBrush = _compositor.CreateColorBrush(ToWinRT(Theme.DockBorder));
            _blur!.IsVisible = Theme.Blur;
            return;
        }
        _box.Background = Theme.Brush(Theme.DockFill);
        _box.BorderBrush = Theme.Brush(Theme.DockBorder);
        if (Handle != IntPtr.Zero) Native.MakeFrostedGlass(Handle);
    }

    private static Windows.UI.Color ToWinRT(Color c) => Windows.UI.Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>The native window, once shown. MainWindow moves and sizes it directly.</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    // ---------------------------------------------------------------- Windows

    private const int WM_SIZE = 0x0005;
    private const int DwmwaUseHostBackdropBrush = 17;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr target);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
