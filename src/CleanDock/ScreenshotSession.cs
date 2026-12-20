using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace CleanDock;

/// <summary>
/// Choosing what a screenshot takes. The screens are frozen the moment it starts (so menus and videos keep
/// still), and each screen gets a window showing that frozen picture, on which you drag a rectangle, pick a
/// window or pick a screen. Windows+Shift+4 takes the picture as soon as the mouse is let go; the bar of
/// Windows+Shift+5 keeps the rectangle, with handles to change it, until Capture or Enter.
/// </summary>
internal sealed class ShotSession
{
    private static ShotSession? _current;
    private static Int32Rect? _lastArea; // the bar's rectangle, offered again next time like the Mac
    private static string? _lastAreaScreen;

    public static bool IsOpen => _current is not null;

    private readonly DockConfig _config;
    private readonly bool _clipboard;
    private readonly List<ShotOverlay> _overlays = [];
    private readonly List<(IntPtr Hwnd, Int32Rect Frame)> _windows = [];
    private readonly IntPtr _returnTo;
    private ShotToolbar? _bar;
    private long _menuClosedAt;

    public bool Toolbar { get; }
    public ShotKind Kind { get; private set; }

    /// <summary>The rectangle chosen, in pixels, and the screen it's on.</summary>
    public Int32Rect? Area { get; private set; }
    public ScreenInfo? AreaScreen { get; private set; }

    public IntPtr HoverWindow { get; private set; }
    public Int32Rect HoverFrame { get; private set; }
    public ScreenInfo? HoverScreen { get; private set; }
    public Point Cursor { get; private set; }

    private enum Drag { None, New, Move, Resize }
    private Drag _drag;
    private Point _from;
    private Int32Rect? _start;
    private int _edges;
    private ScreenInfo? _dragScreen;

    public bool Dragging => _drag != Drag.None;

    private const int Left = 1, Top = 2, Right = 4, Bottom = 8;

    public static void Open(DockConfig config, ShotKind kind, bool toolbar, bool clipboard)
    {
        if (_current is not null) return;
        var session = new ShotSession(config, kind, toolbar, clipboard);
        _current = session;
        if (!session.Start()) _current = null;
    }

    private ShotSession(DockConfig config, ShotKind kind, bool toolbar, bool clipboard)
    {
        _config = config;
        Kind = kind;
        Toolbar = toolbar;
        _clipboard = clipboard;
        var front = AppWindows.Foreground();
        _returnTo = front != IntPtr.Zero && !AppWindows.IsOwn(front) && !AppWindows.IsDesktop(front) ? front : IntPtr.Zero;
    }

    private bool Start()
    {
        // The windows, front-most first, where they are now: the ones a click can pick.
        foreach (var window in AppWindows.Enumerate())
        {
            if (AppWindows.IsMinimized(window.Hwnd)) continue;
            if (Screenshot.FrameOf(window.Hwnd) is { } frame) _windows.Add((window.Hwnd, frame));
        }

        var screens = Screens.All();
        var frozen = new List<(ScreenInfo Screen, BitmapSource Image)>();
        foreach (var screen in screens)
        {
            if (Screenshot.Grab(screen.Bounds) is not { } image) return false;
            frozen.Add((screen, image));
        }

        foreach (var (screen, image) in frozen)
        {
            var overlay = new ShotOverlay(this, screen, image);
            _overlays.Add(overlay);
            overlay.Show();
        }

        GetCursorPos(out var cursor);
        Cursor = new Point(cursor.X, cursor.Y);
        var here = Screens.FromPixel(cursor.X, cursor.Y);
        if (Toolbar && Kind == ShotKind.Area) OfferArea(here);
        Hover(Cursor, here);

        var focus = _overlays.FirstOrDefault(o => o.Screen.Device == here.Device) ?? _overlays[0];
        Native.ForceForeground(new WindowInteropHelper(focus).Handle);
        focus.Activate();
        focus.Focus();

        if (Toolbar)
        {
            _bar = new ShotToolbar(this, here, _config);
            _bar.Show();
        }
        DockMenu.AllClosed += MenuClosed;
        Redraw();
        return true;
    }

    private void MenuClosed() => _menuClosedAt = Environment.TickCount64;

    /// <summary>The bar's rectangle: last time's, or half the screen in its middle.</summary>
    private void OfferArea(ScreenInfo here)
    {
        if (_lastArea is { } last && Screens.All().FirstOrDefault(s => s.Device == _lastAreaScreen) is { } screen
            && screen.Contains(last.X, last.Y) && screen.Contains(last.X + last.Width - 1, last.Y + last.Height - 1))
        {
            Area = last;
            AreaScreen = screen;
            return;
        }
        var b = here.Bounds;
        Area = new Int32Rect(b.X + b.Width / 4, b.Y + b.Height / 4, b.Width / 2, b.Height / 2);
        AreaScreen = here;
    }

    // ---------------------------------------------------------------- Mouse and keys, from the overlays

    public void Down(ScreenInfo screen, Point p, int clicks)
    {
        _bar?.KeepOnTop();
        Cursor = p;
        switch (Kind)
        {
            case ShotKind.Window:
                Hover(p, screen);
                if (HoverWindow != IntPtr.Zero) Shoot();
                return;
            case ShotKind.Screen:
                HoverScreen = screen;
                Shoot();
                return;
        }

        if (Toolbar && Area is { } area && AreaScreen?.Device == screen.Device)
        {
            if (clicks >= 2 && Inside(area, p))
            {
                Shoot();
                return;
            }
            _edges = EdgesAt(area, p);
            _drag = _edges != 0 ? Drag.Resize : Inside(area, p) ? Drag.Move : Drag.New;
        }
        else _drag = Drag.New;

        _from = p;
        _start = Area;
        _dragScreen = screen;
        if (_drag == Drag.New)
        {
            Area = new Int32Rect((int)p.X, (int)p.Y, 0, 0);
            AreaScreen = screen;
        }
        Redraw();
    }

    public void Move(ScreenInfo screen, Point p)
    {
        Cursor = p;
        if (_drag == Drag.None)
        {
            Hover(p, screen);
            Redraw();
            return;
        }

        var b = _dragScreen!.Bounds;
        double minX = b.X, minY = b.Y, maxX = b.X + b.Width, maxY = b.Y + b.Height;
        var x = Math.Clamp(p.X, minX, maxX);
        var y = Math.Clamp(p.Y, minY, maxY);
        switch (_drag)
        {
            case Drag.New:
                Area = Span(_from.X, _from.Y, x, y);
                break;
            case Drag.Move when _start is { } s:
                var nx = Math.Clamp(s.X + (int)Math.Round(p.X - _from.X), b.X, b.X + b.Width - s.Width);
                var ny = Math.Clamp(s.Y + (int)Math.Round(p.Y - _from.Y), b.Y, b.Y + b.Height - s.Height);
                Area = new Int32Rect(nx, ny, s.Width, s.Height);
                break;
            case Drag.Resize when _start is { } s:
                double l = s.X, t = s.Y, r = s.X + s.Width, bottom = s.Y + s.Height;
                if ((_edges & Left) != 0) l = x;
                if ((_edges & Right) != 0) r = x;
                if ((_edges & Top) != 0) t = y;
                if ((_edges & Bottom) != 0) bottom = y;
                Area = Span(l, t, r, bottom);
                break;
        }
        Redraw();
    }

    public void Up(Point p)
    {
        if (_drag == Drag.None) return;
        var was = _drag;
        _drag = Drag.None;
        var big = Area is { Width: >= 3, Height: >= 3 };

        if (!Toolbar)
        {
            // Windows+Shift+4: let go and it's taken. A click without dragging does nothing, like the Mac.
            if (big) Shoot();
            else
            {
                Area = null;
                Redraw();
            }
            return;
        }

        if (!big && was == Drag.New && _start is { } before) Area = before; // a click outside keeps the rectangle
        if (Area is { } area && AreaScreen is { } screen)
        {
            _lastArea = area;
            _lastAreaScreen = screen.Device;
        }
        Redraw();
    }

    public void Press(Key key)
    {
        switch (key)
        {
            case System.Windows.Input.Key.Escape:
                // The Esc that closes the bar's Options menu isn't for the screenshot.
                if (DockMenu.IsOpen || Environment.TickCount64 - _menuClosedAt < 250) return;
                Cancel();
                break;
            case System.Windows.Input.Key.Space when !Toolbar && !Dragging:
                // As on the Mac, Space switches between dragging a rectangle and picking a window.
                Kind = Kind == ShotKind.Area ? ShotKind.Window : ShotKind.Area;
                Area = null;
                Hover(Cursor, Screens.FromPixel((int)Cursor.X, (int)Cursor.Y));
                Redraw();
                break;
            case System.Windows.Input.Key.Enter when Toolbar && !Dragging:
                if (Kind == ShotKind.Screen) HoverScreen ??= Screens.FromPixel((int)Cursor.X, (int)Cursor.Y);
                Shoot();
                break;
        }
    }

    /// <summary>From the bar: what to take.</summary>
    public void SetKind(ShotKind kind)
    {
        if (kind == Kind) return;
        Kind = kind;
        _config.ScreenshotMode = kind switch { ShotKind.Screen => "screen", ShotKind.Window => "window", _ => "area" };
        _config.Save();
        GetCursorPos(out var cursor);
        Cursor = new Point(cursor.X, cursor.Y);
        var here = Screens.FromPixel(cursor.X, cursor.Y);
        if (kind == ShotKind.Area && Area is null) OfferArea(here);
        Hover(Cursor, here);
        Redraw();
    }

    private void Hover(Point p, ScreenInfo screen)
    {
        HoverScreen = screen;
        HoverWindow = IntPtr.Zero;
        if (Kind != ShotKind.Window) return;
        foreach (var (hwnd, frame) in _windows)
        {
            if (p.X >= frame.X && p.X < frame.X + frame.Width && p.Y >= frame.Y && p.Y < frame.Y + frame.Height)
            {
                HoverWindow = hwnd;
                HoverFrame = frame;
                return;
            }
        }
    }

    private static Int32Rect Span(double x1, double y1, double x2, double y2)
    {
        var left = (int)Math.Round(Math.Min(x1, x2));
        var top = (int)Math.Round(Math.Min(y1, y2));
        return new Int32Rect(left, top, (int)Math.Round(Math.Max(x1, x2)) - left, (int)Math.Round(Math.Max(y1, y2)) - top);
    }

    private static bool Inside(Int32Rect r, Point p) => p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height;

    /// <summary>Which edges of the rectangle a point grabs (its corners grab two).</summary>
    private static int EdgesAt(Int32Rect r, Point p)
    {
        var grip = 9 * Screens.Scale;
        if (p.X < r.X - grip || p.X > r.X + r.Width + grip || p.Y < r.Y - grip || p.Y > r.Y + r.Height + grip) return 0;
        var edges = 0;
        if (Math.Abs(p.X - r.X) <= grip) edges |= Left;
        else if (Math.Abs(p.X - (r.X + r.Width)) <= grip) edges |= Right;
        if (Math.Abs(p.Y - r.Y) <= grip) edges |= Top;
        else if (Math.Abs(p.Y - (r.Y + r.Height)) <= grip) edges |= Bottom;
        return edges;
    }

    /// <summary>The pointer's look at a point: a crosshair to drag, arrows on the handles, a camera to pick.</summary>
    public System.Windows.Input.Cursor CursorAt(Point p)
    {
        if (Kind != ShotKind.Area) return ShotOverlay.Camera;
        var edges = _drag switch
        {
            Drag.Resize => _edges,
            Drag.None when Toolbar && Area is { } a => EdgesAt(a, p),
            _ => 0,
        };
        if (_drag == Drag.Move || (_drag == Drag.None && edges == 0 && Toolbar && Area is { } r && Inside(r, p))) return Cursors.SizeAll;
        return edges switch
        {
            Left or Right => Cursors.SizeWE,
            Top or Bottom => Cursors.SizeNS,
            Left | Top or Right | Bottom => Cursors.SizeNWSE,
            Left | Bottom or Right | Top => Cursors.SizeNESW,
            _ => Cursors.Cross,
        };
    }

    private void Redraw()
    {
        foreach (var overlay in _overlays) overlay.Redraw();
        _bar?.Refresh();
    }

    // ---------------------------------------------------------------- Taking it

    /// <summary>Takes the picture of what's chosen (now, or after the bar's timer).</summary>
    public void Shoot()
    {
        var clipboard = _clipboard || (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var timer = Toolbar ? _config.ScreenshotTimer : 0;
        BitmapSource? now = null;
        Func<BitmapSource?> later;
        ScreenInfo screen;
        var hwnd = IntPtr.Zero;

        switch (Kind)
        {
            case ShotKind.Area:
                if (Area is not { Width: >= 2, Height: >= 2 } area || AreaScreen is null) return;
                screen = AreaScreen;
                if (timer == 0) now = Screenshot.Crop(FrozenOf(screen), Local(area, screen));
                later = () => Screenshot.Grab(area);
                break;
            case ShotKind.Screen:
                screen = HoverScreen ?? Screens.FromPixel((int)Cursor.X, (int)Cursor.Y);
                var bounds = screen.Bounds;
                if (timer == 0) now = FrozenOf(screen);
                later = () => Screenshot.Grab(bounds);
                break;
            default:
                if (HoverWindow == IntPtr.Zero) return;
                hwnd = HoverWindow;
                var frame = HoverFrame;
                screen = Screens.FromWindow(hwnd);
                var target = hwnd;
                var frozenCrop = Screenshot.Crop(FrozenOf(screen), Local(frame, screen));
                if (timer == 0) now = Screenshot.GrabWindow(target) ?? frozenCrop;
                later = () => Screenshot.GrabWindow(target) ?? (Screenshot.FrameOf(target) is { } f ? Screenshot.Grab(f) : null);
                break;
        }

        var window = Kind == ShotKind.Window;
        Close();
        if (timer > 0)
        {
            ShotCountdown.Run(timer, screen, () =>
            {
                if (later() is { } picture) Screenshot.Deliver(picture, screen, clipboard, window, hwnd);
            });
        }
        else if (now is not null) Screenshot.Deliver(now, screen, clipboard, window, hwnd);
    }

    public void Cancel() => Close();

    private BitmapSource FrozenOf(ScreenInfo screen) =>
        (_overlays.FirstOrDefault(o => o.Screen.Device == screen.Device) ?? _overlays[0]).Frozen;

    private static Int32Rect Local(Int32Rect r, ScreenInfo screen) =>
        new(r.X - screen.Bounds.X, r.Y - screen.Bounds.Y, r.Width, r.Height);

    private void Close()
    {
        if (_current != this) return;
        _current = null;
        DockMenu.AllClosed -= MenuClosed;
        DockMenu.CloseAll();
        // While CleanDock still has the focus, Windows lets it hand the focus back.
        if (_returnTo != IntPtr.Zero && AppWindows.Exists(_returnTo)) AppWindows.Activate(_returnTo);
        _bar?.Close();
        foreach (var overlay in _overlays) overlay.Close();
        _overlays.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);
}

/// <summary>One screen's frozen picture during a screenshot, with the rectangle or the window being chosen drawn on it.</summary>
internal sealed class ShotOverlay : Window
{
    private static readonly Lazy<System.Windows.Input.Cursor> CameraCursor = new(MakeCamera);
    public static System.Windows.Input.Cursor Camera => CameraCursor.Value;

    public ScreenInfo Screen { get; }
    public BitmapSource Frozen { get; }

    private readonly ShotSession _session;
    private readonly double _scale = Screens.Scale;
    private readonly Canvas _canvas = new();
    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _box = new() { IsHitTestVisible = false };
    private readonly Rectangle _hover = new() { IsHitTestVisible = false, Fill = new SolidColorBrush(Color.FromArgb(0x55, 0x2E, 0x86, 0xF0)) };
    private readonly Ellipse[] _handles = new Ellipse[8];
    private readonly TextBlock _sizeText = new() { Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 12 };
    private readonly Border _size;

    public ShotOverlay(ShotSession session, ScreenInfo screen, BitmapSource frozen)
    {
        _session = session;
        Screen = screen;
        Frozen = frozen;
        Title = "CleanDock screenshot";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Black;
        UseLayoutRounding = true;
        var bounds = screen.BoundsDip;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;

        var image = new Image { Source = frozen, Width = bounds.Width, Height = bounds.Height, Stretch = Stretch.Fill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        _canvas.Background = Brushes.Transparent; // takes the mouse everywhere
        _canvas.Children.Add(image);
        _canvas.Children.Add(_dim);
        _canvas.Children.Add(_hover);
        _canvas.Children.Add(_box);
        for (var i = 0; i < _handles.Length; i++)
        {
            _handles[i] = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            };
            _canvas.Children.Add(_handles[i]);
        }
        _size = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x20, 0x20, 0x24)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 3),
            Child = _sizeText,
            IsHitTestVisible = false,
        };
        TextOptions.SetTextFormattingMode(_size, TextFormattingMode.Display);
        _canvas.Children.Add(_size);
        Content = _canvas;

        SourceInitialized += (_, _) => Native.HideFromAltTab(new WindowInteropHelper(this).Handle);
        MouseLeftButtonDown += (_, e) =>
        {
            CaptureMouse();
            _session.Down(Screen, ToPixel(e.GetPosition(this)), e.ClickCount);
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            var p = ToPixel(e.GetPosition(this));
            var screen = Screens.FromPixel((int)p.X, (int)p.Y);
            _session.Move(screen.Device == Screen.Device || _session.Dragging ? Screen : screen, p);
            Cursor = _session.CursorAt(p);
        };
        MouseLeftButtonUp += (_, e) =>
        {
            ReleaseMouseCapture();
            _session.Up(ToPixel(e.GetPosition(this)));
        };
        MouseRightButtonDown += (_, _) =>
        {
            if (!_session.Toolbar && !_session.Dragging) _session.Cancel();
        };
        KeyDown += (_, e) =>
        {
            _session.Press(e.Key == Key.System ? e.SystemKey : e.Key);
            e.Handled = true;
        };
    }

    private Point ToPixel(Point dip) => new(Screen.Bounds.X + dip.X * _scale, Screen.Bounds.Y + dip.Y * _scale);

    private Rect ToLocal(Int32Rect px) =>
        new((px.X - Screen.Bounds.X) / _scale, (px.Y - Screen.Bounds.Y) / _scale, px.Width / _scale, px.Height / _scale);

    public void Redraw()
    {
        var whole = new Rect(0, 0, Width, Height);
        var area = _session.Kind == ShotKind.Area && _session.Area is { } a && _session.AreaScreen?.Device == Screen.Device ? ToLocal(a) : (Rect?)null;

        // The bar dims what's outside its rectangle, on every screen.
        var dimmed = _session.Toolbar && _session.Kind == ShotKind.Area && _session.Area is not null;
        _dim.Visibility = dimmed ? Visibility.Visible : Visibility.Collapsed;
        if (dimmed)
            _dim.Data = area is { } inside
                ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(whole), new RectangleGeometry(inside))
                : new RectangleGeometry(whole);

        if (area is { } r && r.Width > 0 && r.Height > 0)
        {
            _box.Visibility = Visibility.Visible;
            Canvas.SetLeft(_box, r.X);
            Canvas.SetTop(_box, r.Y);
            _box.Width = r.Width;
            _box.Height = r.Height;
            if (_session.Toolbar)
            {
                _box.Fill = Brushes.Transparent;
                _box.Stroke = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));
                _box.StrokeThickness = 1;
                _box.StrokeDashArray = [4, 3];
            }
            else
            {
                // The Mac's: a light grey film over what's being chosen.
                _box.Fill = new SolidColorBrush(Color.FromArgb(0x48, 0xA8, 0xA8, 0xAE));
                _box.Stroke = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
                _box.StrokeThickness = 1;
                _box.StrokeDashArray = null;
            }
        }
        else _box.Visibility = Visibility.Collapsed;

        var handles = _session.Toolbar && area is { Width: > 0, Height: > 0 };
        for (var i = 0; i < _handles.Length; i++)
        {
            _handles[i].Visibility = handles ? Visibility.Visible : Visibility.Collapsed;
            if (!handles) continue;
            var r2 = area!.Value;
            double[] xs = [r2.Left, r2.Left + r2.Width / 2, r2.Right];
            double[] ys = [r2.Top, r2.Top + r2.Height / 2, r2.Bottom];
            (int X, int Y)[] spots = [(0, 0), (1, 0), (2, 0), (2, 1), (2, 2), (1, 2), (0, 2), (0, 1)];
            Canvas.SetLeft(_handles[i], xs[spots[i].X] - 4.5);
            Canvas.SetTop(_handles[i], ys[spots[i].Y] - 4.5);
        }

        // The size in pixels: next to the pointer while dragging, under the bar's rectangle.
        var showSize = area is { Width: > 0, Height: > 0 } && (_session.Toolbar || _session.Dragging);
        _size.Visibility = showSize ? Visibility.Visible : Visibility.Collapsed;
        if (showSize && _session.Area is { } px)
        {
            _sizeText.Text = $"{px.Width} × {px.Height}";
            _size.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var s = _size.DesiredSize;
            double x, y;
            if (_session.Toolbar && !_session.Dragging)
            {
                var r3 = area!.Value;
                x = r3.Left + (r3.Width - s.Width) / 2;
                y = r3.Bottom + 8 + s.Height < Height ? r3.Bottom + 8 : r3.Bottom - s.Height - 8;
            }
            else
            {
                var c = ToLocal(new Int32Rect((int)_session.Cursor.X, (int)_session.Cursor.Y, 0, 0));
                x = c.X + 14;
                y = c.Y + 14;
            }
            Canvas.SetLeft(_size, Math.Clamp(x, 4, Math.Max(4, Width - s.Width - 4)));
            Canvas.SetTop(_size, Math.Clamp(y, 4, Math.Max(4, Height - s.Height - 4)));
        }

        // The window or screen a click would take, tinted blue.
        Rect? tint = null;
        if (_session.Kind == ShotKind.Window && _session.HoverWindow != IntPtr.Zero) tint = Rect.Intersect(ToLocal(_session.HoverFrame), whole);
        else if (_session.Kind == ShotKind.Screen && _session.HoverScreen?.Device == Screen.Device) tint = whole;
        if (tint is { IsEmpty: false } t)
        {
            _hover.Visibility = Visibility.Visible;
            Canvas.SetLeft(_hover, t.X);
            Canvas.SetTop(_hover, t.Y);
            _hover.Width = t.Width;
            _hover.Height = t.Height;
            _hover.Fill = new SolidColorBrush(_session.Kind == ShotKind.Screen ? Color.FromArgb(0x30, 0x2E, 0x86, 0xF0) : Color.FromArgb(0x55, 0x2E, 0x86, 0xF0));
        }
        else _hover.Visibility = Visibility.Collapsed;

        if (IsMouseOver || IsMouseCaptured) Cursor = _session.CursorAt(_session.Cursor);
    }

    /// <summary>A camera for the pointer, drawn here (a .cur made in memory), for picking a window or a screen.</summary>
    private static System.Windows.Input.Cursor MakeCamera()
    {
        try
        {
            var size = (int)Math.Clamp(Math.Round(32 * Screens.Scale), 32, 64);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var text = new FormattedText("\uE722", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), size * 0.72, Brushes.White, 1.0);
                var origin = new Point((size - text.Width) / 2, (size - text.Height) / 2);
                var shape = text.BuildGeometry(origin);
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), size / 12.0) { LineJoin = PenLineJoin.Round }, shape);
                dc.DrawGeometry(Brushes.White, null, shape);
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var straight = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[size * size * 4];
            straight.CopyPixels(pixels, size * 4, 0);

            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            var imageBytes = 40 + pixels.Length + size * size / 8;
            w.Write((short)0); w.Write((short)2); w.Write((short)1);                 // a cursor file with one image
            w.Write((byte)(size % 256)); w.Write((byte)(size % 256)); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)(size / 2)); w.Write((short)(size / 2));                  // the hot spot: its middle
            w.Write(imageBytes); w.Write(22);
            w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (var row = size - 1; row >= 0; row--) w.Write(pixels, row * size * 4, size * 4); // bottom-up
            w.Write(new byte[size * size / 8]);                                       // the mask: all drawn by alpha
            w.Flush();
            stream.Position = 0;
            return new System.Windows.Input.Cursor(stream);
        }
        catch
        {
            return Cursors.Hand;
        }
    }
}

/// <summary>The Windows+Shift+5 bar: close, the three kinds of picture, Options and Capture.</summary>
internal sealed class ShotToolbar : Window
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    private readonly ShotSession _session;
    private readonly DockConfig _config;
    private readonly List<(Border Button, ShotKind Kind)> _modes = [];
    private readonly Border _options;

    public ShotToolbar(ShotSession session, ScreenInfo screen, DockConfig config)
    {
        _session = session;
        _config = config;
        Title = "CleanDock screenshot bar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;

        var ink = Theme.Brush(Theme.TextColor);
        var row = new StackPanel { Orientation = Orientation.Horizontal };

        var close = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = Theme.Brush(Theme.PressedFill),
            Margin = new Thickness(4, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 9, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        close.MouseLeftButtonUp += (_, _) => _session.Cancel();
        row.Children.Add(close);
        row.Children.Add(Divider());

        foreach (var kind in new[] { ShotKind.Screen, ShotKind.Window, ShotKind.Area })
        {
            var button = new Border
            {
                Width = 46,
                Height = 36,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent,
                Child = Picture(kind, ink),
            };
            button.MouseLeftButtonUp += (_, _) => _session.SetKind(kind);
            button.MouseEnter += (_, _) => { if (_session.Kind != kind) button.Background = Theme.Brush(Theme.HoverFill); };
            button.MouseLeave += (_, _) => Refresh();
            button.ToolTip = kind switch
            {
                ShotKind.Screen => Lang.T("Capturar la pantalla entera", "Capture the entire screen"),
                ShotKind.Window => Lang.T("Capturar una ventana", "Capture a window"),
                _ => Lang.T("Capturar una parte", "Capture a portion"),
            };
            _modes.Add((button, kind));
            row.Children.Add(button);
        }
        row.Children.Add(Divider());

        var optionsRow = new StackPanel { Orientation = Orientation.Horizontal };
        optionsRow.Children.Add(new TextBlock { Text = Lang.T("Opciones", "Options"), FontFamily = TextFont, FontSize = 13, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
        optionsRow.Children.Add(new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 9, Foreground = ink, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2, 0, 0) });
        _options = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(2, 0, 2, 0), Background = Brushes.Transparent, Child = optionsRow };
        _options.MouseEnter += (_, _) => _options.Background = Theme.Brush(Theme.HoverFill);
        _options.MouseLeave += (_, _) => _options.Background = Brushes.Transparent;
        _options.MouseLeftButtonUp += (_, _) => ShowOptions();
        row.Children.Add(_options);

        var capture = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 7, 14, 8),
            Margin = new Thickness(4, 0, 4, 0),
            Background = Theme.Brush(Theme.Accent),
            Child = new TextBlock { Text = Lang.T("Capturar", "Capture"), FontFamily = TextFont, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
        capture.MouseLeftButtonUp += (_, _) =>
        {
            if (_session.Kind == ShotKind.Screen && _session.HoverScreen is null) return;
            _session.Shoot();
        };
        row.Children.Add(capture);

        var content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = row,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Ceiling(content.DesiredSize.Width);
        Height = Math.Ceiling(content.DesiredSize.Height);
        Content = content;

        // Low in the middle of the screen, above a dock at the bottom.
        var bounds = screen.BoundsDip;
        Left = bounds.Left + (bounds.Width - Width) / 2;
        Top = bounds.Bottom - Height - (config.Edge == DockEdge.Bottom ? 112 : 48);

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        Refresh();
    }

    private FrameworkElement Divider() => new Border
    {
        Width = 1,
        Height = 26,
        Margin = new Thickness(6, 0, 6, 0),
        Background = Theme.Brush(Theme.Separator),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The three pictures: a screen on its stand, a window with its title bar, a dashed rectangle.</summary>
    private static FrameworkElement Picture(ShotKind kind, Brush ink)
    {
        var canvas = new Canvas { Width = 28, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void Add(UIElement e, double x, double y)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            canvas.Children.Add(e);
        }
        switch (kind)
        {
            case ShotKind.Screen:
                Add(new Rectangle { Width = 26, Height = 17, RadiusX = 2, RadiusY = 2, Stroke = ink, StrokeThickness = 1.5 }, 1, 0);
                Add(new Rectangle { Width = 20, Height = 11, Fill = ink, Opacity = 0.85 }, 4, 3);
                Add(new Rectangle { Width = 10, Height = 1.5, Fill = ink }, 9, 20);
                break;
            case ShotKind.Window:
                Add(new Rectangle { Width = 26, Height = 20, RadiusX = 2, RadiusY = 2, Stroke = ink, StrokeThickness = 1.2, StrokeDashArray = [2, 2] }, 1, 1);
                Add(new Rectangle { Width = 18, Height = 13, RadiusX = 1.5, RadiusY = 1.5, Fill = ink, Opacity = 0.85 }, 5, 5);
                break;
            default:
                Add(new Rectangle { Width = 26, Height = 20, Stroke = ink, StrokeThickness = 1.2, StrokeDashArray = [2, 2] }, 1, 1);
                Add(new Rectangle { Width = 12, Height = 9, Fill = ink, Opacity = 0.85 }, 8, 6.5);
                break;
        }
        return canvas;
    }

    public void Refresh()
    {
        foreach (var (button, kind) in _modes)
            button.Background = kind == _session.Kind ? Theme.Brush(Theme.PressedFill) : button.IsMouseOver ? Theme.Brush(Theme.HoverFill) : Brushes.Transparent;
    }

    public void KeepOnTop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>The Options menu: where to save, the timer, and what happens after.</summary>
    private void ShowOptions()
    {
        void Change(Action change)
        {
            change();
            _config.Save();
        }

        var entries = new List<MenuEntry> { new(Lang.T("Guardar en", "Save to")) };
        string[] places = ["desktop", "documents", "pictures", "clipboard"];
        foreach (var place in places)
            entries.Add(new MenuEntry(Screenshot.FolderName(place), () => Change(() => _config.ScreenshotSaveTo = place)) { IsChecked = _config.ScreenshotSaveTo == place });
        if (!places.Contains(_config.ScreenshotSaveTo))
            entries.Add(new MenuEntry(Screenshot.FolderName(_config.ScreenshotSaveTo), () => { }) { IsChecked = true });

        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry(Lang.T("Temporizador", "Timer")));
        foreach (var (seconds, name) in new[] { (0, Lang.T("Ninguno", "None")), (5, Lang.T("5 segundos", "5 Seconds")), (10, Lang.T("10 segundos", "10 Seconds")) })
            entries.Add(new MenuEntry(name, () => Change(() => _config.ScreenshotTimer = seconds)) { IsChecked = _config.ScreenshotTimer == seconds });

        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry(Lang.T("Opciones", "Options")));
        entries.Add(new MenuEntry(Lang.T("Mostrar miniatura flotante", "Show Floating Thumbnail"), () => Change(() => _config.ScreenshotThumbnail = !_config.ScreenshotThumbnail)) { IsChecked = _config.ScreenshotThumbnail });
        entries.Add(new MenuEntry(Lang.T("Sombra en las ventanas", "Shadow on Windows"), () => Change(() => _config.ScreenshotShadow = !_config.ScreenshotShadow)) { IsChecked = _config.ScreenshotShadow });
        entries.Add(new MenuEntry(Lang.T("Sonido", "Sound"), () => Change(() => _config.ScreenshotSound = !_config.ScreenshotSound)) { IsChecked = _config.ScreenshotSound });

        var origin = _options.PointToScreen(new Point(0, 0));
        var scale = Screens.Scale;
        DockMenu.Show(entries, new Rect(origin.X / scale, origin.Y / scale, _options.ActualWidth, _options.ActualHeight));
    }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>The bar's timer: a big number counting down in the middle of the screen, then the picture.</summary>
internal sealed class ShotCountdown : Window
{
    private static ShotCountdown? _running;
    public static bool IsRunning => _running is not null;

    private readonly DispatcherTimer _tick = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock _number;
    private int _left;

    public static void Run(int seconds, ScreenInfo screen, Action shoot)
    {
        _running?.Close();
        _running = new ShotCountdown(seconds, screen, shoot);
        _running.Show();
    }

    private ShotCountdown(int seconds, ScreenInfo screen, Action shoot)
    {
        _left = seconds;
        const double Side = 120;
        Width = Side;
        Height = Side;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        var bounds = screen.BoundsDip;
        Left = bounds.Left + (bounds.Width - Side) / 2;
        Top = bounds.Top + (bounds.Height - Side) / 2;

        _number = new TextBlock
        {
            Text = seconds.ToString(),
            FontFamily = new FontFamily("Segoe UI Variable Display Light, Segoe UI Light, Segoe UI"),
            FontSize = 64,
            Foreground = Theme.Brush(Theme.TextColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -6, 0, 0),
        };
        Content = new Border { Background = Theme.Brush(Theme.PanelFill), Child = _number };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);
            Native.MakeFrostedGlass(hwnd);
        };
        _tick.Tick += (_, _) =>
        {
            _left--;
            if (_left > 0)
            {
                _number.Text = _left.ToString();
                return;
            }
            _tick.Stop();
            Hide();
            // A moment for the countdown to leave the screen before the picture.
            var wait = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(180) };
            wait.Tick += (_, _) =>
            {
                wait.Stop();
                _running = null;
                Close();
                shoot();
            };
            wait.Start();
        };
        _tick.Start();
    }
}
