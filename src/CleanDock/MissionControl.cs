using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CleanDock;

/// <summary>
/// Mac-style Mission Control: every open window on each screen, shrunk and spread out over the blurred desktop,
/// to pick one with a click. The windows fly from where they are into place, and back when it closes.
/// Opened with Windows+Tab (instead of Task View) or from the Dock menu; Esc, a click on empty space or
/// Windows+Tab again close it. Minimized windows aren't shown, as on the Mac: they're in the dock.
/// </summary>
internal sealed class MissionControl : Window
{
    private const double OpenMs = 300;
    private const double CloseMs = 260;

    private static readonly List<MissionControl> Overlays = [];
    private static IntPtr _returnTo;
    private static bool _closing;
    private static IntPtr _chosen;
    private static bool _giveFocusBack;

    /// <summary>Whether Mission Control is showing.</summary>
    public static bool IsOpen => Overlays.Count > 0;

    private readonly ScreenInfo _screen;
    private readonly List<AppWindow> _windows;
    private readonly Func<AppWindow, ImageSource?> _iconFor;
    private readonly List<Tile> _tiles = [];
    private readonly Canvas _canvas = new();
    private readonly Grid _content;
    private readonly Stopwatch _clock = new();
    private bool _animating;
    private bool _leaving;
    private bool _done;

    private sealed class Tile(AppWindow window)
    {
        public AppWindow Window { get; } = window;
        public Rect From; // where the window is, in pixels from the screen's corner
        public Rect To;   // its place in Mission Control
        public RECT Source; // the visible part of the window (without its invisible resize borders)
        public IntPtr Thumb;
        public Border Frame = new();
        public FrameworkElement Title = new TextBlock();
        public FrameworkElement Label = new StackPanel();
    }

    /// <summary>Opens Mission Control on every screen, or closes it if it's open.</summary>
    /// <param name="iconFor">The app icon shown under each window.</param>
    /// <param name="keepDocksAbove">Raises the docks over Mission Control, as on the Mac.</param>
    public static void Toggle(Func<AppWindow, ImageSource?> iconFor, Action keepDocksAbove)
    {
        if (IsOpen)
        {
            CloseAll();
            return;
        }

        // Without a pick, the window in front now gets the focus back (otherwise Windows chooses one).
        var front = AppWindows.Foreground();
        _returnTo = front != IntPtr.Zero && !AppWindows.IsOwn(front) && !AppWindows.IsDesktop(front) ? front : IntPtr.Zero;

        var windows = AppWindows.Enumerate().Where(w => !AppWindows.IsMinimized(w.Hwnd)).ToList();
        foreach (var screen in Screens.All())
        {
            var mine = windows.Where(w => Screens.FromWindow(w.Hwnd).Device == screen.Device).ToList();
            var overlay = new MissionControl(screen, mine, iconFor);
            Overlays.Add(overlay);
            overlay.Show();
        }

        // The keyboard goes to the overlay on the mouse's screen, for Esc.
        var cursor = Screens.AtCursor().Device;
        var focus = Overlays.FirstOrDefault(o => o._screen.Device == cursor) ?? Overlays[0];
        Native.ForceForeground(new WindowInteropHelper(focus).Handle);
        focus.Activate();
        keepDocksAbove();
    }

    /// <summary>
    /// Closes Mission Control, the windows flying back to their places. With a window picked, that one comes to
    /// the front; otherwise, with <paramref name="giveFocusBack"/>, the one that was in front before.
    /// </summary>
    public static void CloseAll(bool giveFocusBack = true) => Close(IntPtr.Zero, giveFocusBack);

    private static void Close(IntPtr chosen, bool giveFocusBack)
    {
        if (!IsOpen || _closing) return;
        _closing = true;
        _chosen = chosen;
        _giveFocusBack = giveFocusBack;
        foreach (var overlay in Overlays) overlay.Leave();
    }

    /// <summary>Called by each overlay as its closing animation ends; the last one finishes the job.</summary>
    private static void OverlayDone()
    {
        if (Overlays.Any(o => !o._done)) return;
        // While Mission Control still has the focus, Windows lets it hand the focus on.
        if (_chosen != IntPtr.Zero && AppWindows.Exists(_chosen)) AppWindows.Activate(_chosen);
        else if (_giveFocusBack && _returnTo != IntPtr.Zero && AppWindows.Exists(_returnTo)) AppWindows.Activate(_returnTo);
        foreach (var overlay in Overlays.ToList()) overlay.Close();
        Overlays.Clear();
        _closing = false;
        _chosen = IntPtr.Zero;
    }

    private MissionControl(ScreenInfo screen, List<AppWindow> windows, Func<AppWindow, ImageSource?> iconFor)
    {
        _screen = screen;
        _windows = windows;
        _iconFor = iconFor;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        UseLayoutRounding = true;
        var bounds = screen.BoundsDip;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;

        _content = new Grid
        {
            // Darker than the Launchpad: the windows stand out against it.
            Background = new SolidColorBrush(Color.FromArgb(0x80, 0x10, 0x10, 0x14)),
            Opacity = 0,
        };
        _canvas.Background = Brushes.Transparent;
        _content.Children.Add(_canvas);
        Content = _content;

        // A click on empty space closes it, the way it came.
        _canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource == _canvas) CloseAll();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseAll();
                e.Handled = true;
            }
        };
        Deactivated += (_, _) =>
        {
            // Another app took over (Alt+Tab, a click elsewhere): get out of the way, unless it was another
            // screen's Mission Control or a menu of ours.
            if (_closing) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_closing || !IsOpen || DockMenu.IsOpen) return;
                var front = GetForegroundWindow();
                if (Overlays.Any(o => new WindowInteropHelper(o).Handle == front)) return;
                CloseAll(giveFocusBack: false);
            });
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.HideFromAltTab(hwnd);
            Native.MakeFrostedGlass(hwnd, roundCorners: false);
            // Exactly on its screen, in pixels.
            SetWindowPos(hwnd, IntPtr.Zero, screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        };
        Loaded += (_, _) =>
        {
            Build();
            _clock.Restart();
            StartAnimating();
        };
        Closed += (_, _) =>
        {
            StopAnimating();
            foreach (var tile in _tiles)
                if (tile.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(tile.Thumb);
        };
    }

    // ---------------------------------------------------------------- Layout

    private double Scale => Screens.Scale;

    /// <summary>Works out where each window goes, and makes its live picture, frame and label.</summary>
    private void Build()
    {
        var self = new WindowInteropHelper(this).Handle;
        var origin = new Point(_screen.Bounds.X, _screen.Bounds.Y);

        foreach (var window in _windows)
        {
            if (!GetWindowRect(window.Hwnd, out var outer)) continue;
            if (DwmGetWindowAttribute(window.Hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<RECT>()) != 0) frame = outer;
            if (frame.Right - frame.Left < 20 || frame.Bottom - frame.Top < 20) continue;
            _tiles.Add(new Tile(window)
            {
                From = new Rect(frame.Left - origin.X, frame.Top - origin.Y, frame.Right - frame.Left, frame.Bottom - frame.Top),
                Source = new RECT { Left = frame.Left - outer.Left, Top = frame.Top - outer.Top, Right = frame.Right - outer.Left, Bottom = frame.Bottom - outer.Top },
            });
        }
        if (_tiles.Count == 0) return;

        Arrange();

        // Back-most first: Windows draws later pictures on top, so the front window stays on top as it flies.
        for (var i = _tiles.Count - 1; i >= 0; i--)
        {
            var tile = _tiles[i];
            if (DwmRegisterThumbnail(self, tile.Window.Hwnd, out var thumb) == 0) tile.Thumb = thumb;
        }
        foreach (var tile in _tiles) AddChrome(tile);
        Draw(0);
    }

    /// <summary>
    /// A grid with as many columns as gives the windows the most room, each window as big as its cell allows
    /// (never bigger than it really is). Rows go top to bottom and left to right by where the windows are.
    /// </summary>
    private void Arrange()
    {
        var w = _screen.Bounds.Width;
        var h = _screen.Bounds.Height;
        var area = new Rect(w * 0.05, h * 0.07, w * 0.90, h * 0.75); // clear of the menu bar and the dock
        var label = 40 * Scale; // room under each window for its icon and title
        var gap = 36 * Scale;
        var n = _tiles.Count;

        var bestCols = 1;
        var bestScore = -1.0;
        for (var cols = 1; cols <= n; cols++)
        {
            var rows = (int)Math.Ceiling(n / (double)cols);
            var cellW = area.Width / cols;
            var cellH = area.Height / rows;
            var score = _tiles.Sum(t =>
            {
                var s = Fit(t.From, cellW - gap, cellH - gap - label);
                return s * s * t.From.Width * t.From.Height;
            });
            if (score > bestScore)
            {
                bestScore = score;
                bestCols = cols;
            }
        }

        var columns = bestCols;
        var rowCount = (int)Math.Ceiling(n / (double)columns);
        var cellWidth = area.Width / columns;
        var cellHeight = area.Height / rowCount;
        var byHeight = _tiles.OrderBy(t => t.From.Top + t.From.Height / 2).ToList();
        for (var r = 0; r < rowCount; r++)
        {
            var row = byHeight.Skip(r * columns).Take(columns).OrderBy(t => t.From.Left + t.From.Width / 2).ToList();
            var left = area.Left + (columns - row.Count) * cellWidth / 2; // a short last row sits in the middle
            for (var c = 0; c < row.Count; c++)
            {
                var tile = row[c];
                var s = Fit(tile.From, cellWidth - gap, cellHeight - gap - label);
                var tw = tile.From.Width * s;
                var th = tile.From.Height * s;
                var cx = left + cellWidth * (c + 0.5);
                var cy = area.Top + cellHeight * (r + 0.5) - label / 2;
                tile.To = new Rect(Math.Round(cx - tw / 2), Math.Round(cy - th / 2), Math.Round(tw), Math.Round(th));
            }
        }
    }

    private static double Fit(Rect r, double width, double height) =>
        Math.Max(0.05, Math.Min(1, Math.Min(width / r.Width, height / r.Height)));

    /// <summary>The hover frame, the click target, and the icon with the title under the window.</summary>
    private void AddChrome(Tile tile)
    {
        var to = Dip(tile.To);
        tile.Frame = new Border
        {
            Width = to.Width + 10,
            Height = to.Height + 10,
            CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0xA8, 0xFF)),
            BorderThickness = new Thickness(3),
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(tile.Frame, to.Left - 5);
        Canvas.SetTop(tile.Frame, to.Top - 5);
        _canvas.Children.Add(tile.Frame);

        var title = AppWindows.Title(tile.Window.Hwnd);
        var shadow = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.6, Color = Colors.Black };
        tile.Title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? DockItems.NameFor(tile.Window.ExePath) : title,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(120, to.Width - 40),
            Margin = new Thickness(8, 0, 0, 0),
            Effect = shadow,
            Visibility = Visibility.Collapsed,
        };
        var icon = new Image { Source = _iconFor(tile.Window), Width = 30, Height = 30 };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var label = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false, Opacity = 0 };
        label.Children.Add(icon);
        label.Children.Add(tile.Title);
        tile.Label = label;
        _canvas.Children.Add(label);
        PlaceLabel(tile);

        // The click target over the live picture (Windows draws the picture; the mouse still reaches WPF).
        var target = new Border { Width = to.Width, Height = to.Height, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        Canvas.SetLeft(target, to.Left);
        Canvas.SetTop(target, to.Top);
        target.MouseEnter += (_, _) =>
        {
            if (_leaving || _animating) return;
            tile.Frame.Visibility = Visibility.Visible;
            tile.Title.Visibility = Visibility.Visible;
            PlaceLabel(tile);
        };
        target.MouseLeave += (_, _) =>
        {
            tile.Frame.Visibility = Visibility.Hidden;
            tile.Title.Visibility = Visibility.Collapsed;
            PlaceLabel(tile);
        };
        target.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Close(tile.Window.Hwnd, giveFocusBack: false);
        };
        _canvas.Children.Add(target);
    }

    /// <summary>The icon and title, centered just under the window.</summary>
    private void PlaceLabel(Tile tile)
    {
        var to = Dip(tile.To);
        tile.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tile.Label, to.Left + (to.Width - tile.Label.DesiredSize.Width) / 2);
        Canvas.SetTop(tile.Label, to.Bottom + 8);
    }

    private Rect Dip(Rect px) => new(px.X / Scale, px.Y / Scale, px.Width / Scale, px.Height / Scale);

    // ---------------------------------------------------------------- Animation

    /// <summary>Starts flying the windows back; the picked one goes on top.</summary>
    private void Leave()
    {
        _leaving = true;
        foreach (var tile in _tiles)
        {
            tile.Frame.Visibility = Visibility.Hidden;
            tile.Label.Opacity = 0;
        }
        // The picked window is drawn last, so it lands on top of the others, where it's about to be.
        if (_tiles.FirstOrDefault(t => t.Window.Hwnd == _chosen) is { Thumb: not 0 } picked)
        {
            DwmUnregisterThumbnail(picked.Thumb);
            picked.Thumb = DwmRegisterThumbnail(new WindowInteropHelper(this).Handle, picked.Window.Hwnd, out var thumb) == 0 ? thumb : IntPtr.Zero;
        }
        _clock.Restart();
        StartAnimating();
    }

    private void StartAnimating()
    {
        if (_animating) return;
        _animating = true;
        CompositionTarget.Rendering += Frame;
    }

    private void StopAnimating()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        var ms = _clock.Elapsed.TotalMilliseconds;
        if (!_leaving)
        {
            var t = Math.Min(1, ms / OpenMs);
            var eased = 1 - Math.Pow(1 - t, 3); // quick out, gentle landing
            Draw(eased);
            if (t >= 1)
            {
                StopAnimating();
                foreach (var tile in _tiles) tile.Label.Opacity = 1;
                ShowHoveredFrame();
            }
        }
        else
        {
            var t = Math.Min(1, ms / CloseMs);
            var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            Draw(1 - eased);
            if (t >= 1)
            {
                StopAnimating();
                _done = true;
                OverlayDone();
            }
        }
    }

    /// <summary>A tile already under the mouse when the windows land gets its frame without moving the mouse.</summary>
    private void ShowHoveredFrame()
    {
        foreach (var child in _canvas.Children.OfType<Border>().Where(b => b.IsMouseOver && b.Cursor == Cursors.Hand))
            child.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = MouseEnterEvent });
    }

    /// <summary>Every window between where it is (0) and its place in Mission Control (1).</summary>
    private void Draw(double progress)
    {
        _content.Opacity = progress;
        foreach (var tile in _tiles)
        {
            if (tile.Thumb == IntPtr.Zero) continue;
            var r = new Rect(
                tile.From.X + (tile.To.X - tile.From.X) * progress,
                tile.From.Y + (tile.To.Y - tile.From.Y) * progress,
                tile.From.Width + (tile.To.Width - tile.From.Width) * progress,
                tile.From.Height + (tile.To.Height - tile.From.Height) * progress);
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                rcDestination = new RECT { Left = (int)Math.Round(r.Left), Top = (int)Math.Round(r.Top), Right = (int)Math.Round(r.Right), Bottom = (int)Math.Round(r.Bottom) },
                rcSource = tile.Source,
                opacity = 255,
                fVisible = 1,
            };
            DwmUpdateThumbnailProperties(tile.Thumb, ref props);
        }
    }

    // ---------------------------------------------------------------- Native

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWM_TNP_RECTDESTINATION = 0x1;
    private const int DWM_TNP_RECTSOURCE = 0x2;
    private const int DWM_TNP_OPACITY = 0x4;
    private const int DWM_TNP_VISIBLE = 0x8;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
