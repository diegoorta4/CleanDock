using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CDock;

/// <summary>
/// The Mac's "genie" effect: a window pours into its dock icon when minimized and pours back out when restored.
///
/// A picture of the window is drawn in thin horizontal strips that narrow toward the icon (the bottom first)
/// and slide down into it. Everything is drawn on one overlay that is made once and only shown while an effect
/// plays. It's a normal (not "layered") window made see-through by DWM, so the graphics card draws it and the
/// effect stays smooth even full screen. Windows' own minimize/restore animation is switched off just for our
/// call, so the two don't play together.
///
/// Restoring: the real window is restored at once but made fully transparent, a fresh picture of it is taken,
/// and it becomes visible again when the effect lands. So it always plays, even for windows minimized before
/// CDock started, and always ends exactly where the window is.
/// </summary>
internal static class Genie
{
    private const int Strips = 160;
    private const double MinimizeMs = 480;
    private const double RestoreMs = 420;

    /// <summary>A picture of each window taken just before it minimized (used if a fresh one can't be taken).</summary>
    private static readonly Dictionary<IntPtr, (BitmapSource Image, Int32Rect Frame)> Snapshots = [];
    /// <summary>Windows made invisible while they pour out, with how to put them back.</summary>
    private static readonly Dictionary<IntPtr, HiddenWindow> Hidden = [];
    /// <summary>Windows in the middle of an effect: the minimize hook leaves them alone.</summary>
    private static readonly HashSet<IntPtr> Busy = [];

    private static readonly List<Effect> Effects = [];
    private static Overlay? _overlay;
    private static bool _running;
    private static int _emptyFrames;

    private static IntPtr _hook;
    private static WinEventDelegate? _hookProc; // kept alive: the hook calls it from native code

    /// <summary>Makes the overlay ahead of time, so the first effect starts at once.</summary>
    public static void Prepare() => _overlay ??= new Overlay();

    /// <summary>The window under which the effect is drawn, so the dock stays on top of it.</summary>
    public static IntPtr Below { get; set; }

    /// <summary>
    /// Also takes a picture of windows minimized from their own title bar (when Windows starts minimizing them),
    /// as a fallback for restoring them later.
    /// </summary>
    public static void WatchMinimizes()
    {
        if (_hook != IntPtr.Zero) return;
        _hookProc = (_, _, hwnd, idObject, _, _, _) =>
        {
            // Not while we minimize it ourselves (we already have a picture), and never once it's already
            // minimized: the picture would be a tiny title bar far off screen.
            if (idObject == 0 && hwnd != IntPtr.Zero && !Busy.Contains(hwnd) && !IsIconic(hwnd)) Snapshot(hwnd);
        };
        _hook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    public static void StopWatching()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    /// <summary>Makes every window we made invisible visible again (on exit or a crash).</summary>
    public static void RevealAll()
    {
        foreach (var (hwnd, hidden) in Hidden.ToList()) Reveal(hwnd, hidden);
        Hidden.Clear();
    }

    // ---------------------------------------------------------------- Minimize and restore

    /// <summary>Minimizes the window into the icon (screen pixels).</summary>
    public static void Minimize(IntPtr hwnd, Int32Rect icon)
    {
        if (IsIconic(hwnd) || Busy.Contains(hwnd)) return;

        Busy.Add(hwnd);
        var shot = Snapshot(hwnd);
        if (shot is null || icon.Width == 0)
        {
            ShowWindow(hwnd, SW_MINIMIZE);
            Busy.Remove(hwnd);
            return;
        }

        // The picture goes on screen first; then the real window goes away underneath it.
        Start(new Effect(shot.Value.Image, shot.Value.Frame, icon, Reverse: false, MinimizeMs)
        {
            OnShown = () => WithoutSystemAnimation(() => ShowWindow(hwnd, SW_MINIMIZE)),
            OnDone = () => Busy.Remove(hwnd),
        });
    }

    /// <summary>
    /// Restores a minimized window out of the icon (screen pixels) and brings it forward.
    /// <paramref name="appIcon"/> stands in for the window if there is no picture of it at all.
    /// </summary>
    public static void Restore(IntPtr hwnd, Int32Rect icon, ImageSource? appIcon = null)
    {
        if (!IsIconic(hwnd) || Busy.Contains(hwnd) || icon.Width == 0)
        {
            if (!Busy.Contains(hwnd)) RestorePlain(hwnd);
            return;
        }

        var hidden = Hide(hwnd);
        if (hidden is null)
        {
            // Some apps (WPF ones, or apps running as administrator) can't be made see-through from outside.
            // Play the effect with the picture from when it minimized (or its icon) and restore it as it lands.
            RestoreAfterEffect(hwnd, icon, appIcon);
            return;
        }

        Busy.Add(hwnd);
        Hidden[hwnd] = hidden;
        WithoutSystemAnimation(() => ShowWindow(hwnd, SW_RESTORE));
        Native.ForceForeground(hwnd);

        // A fresh picture at its real place; the one from when it minimized if the app can't draw one now.
        var shot = Snapshot(hwnd, keep: false);
        if (shot is null && Snapshots.TryGetValue(hwnd, out var old) && FrameOf(hwnd) is { } frame)
            shot = (old.Image, frame);
        if (shot is null)
        {
            Reveal(hwnd, hidden);
            Hidden.Remove(hwnd);
            Busy.Remove(hwnd);
            return;
        }

        Snapshots.Remove(hwnd);
        Start(new Effect(shot.Value.Image, shot.Value.Frame, icon, Reverse: true, RestoreMs)
        {
            OnDone = () =>
            {
                if (Hidden.Remove(hwnd, out var h)) Reveal(hwnd, h);
                Busy.Remove(hwnd);
            },
        });
    }

    private static void RestoreAfterEffect(IntPtr hwnd, Int32Rect icon, ImageSource? appIcon)
    {
        var target = RestoredFrame(hwnd);
        ImageSource? image = null;
        if (Snapshots.Remove(hwnd, out var shot))
        {
            image = shot.Image;
            // Where it was when it minimized is where it comes back (same size), unless Windows says otherwise.
            target ??= shot.Frame;
            if (target is { } t && (t.Width != shot.Frame.Width || t.Height != shot.Frame.Height)) target = shot.Frame;
        }
        image ??= appIcon;

        if (image is null || target is null)
        {
            RestorePlain(hwnd);
            return;
        }

        Busy.Add(hwnd);
        Start(new Effect(image, target.Value, icon, Reverse: true, RestoreMs)
        {
            OnDone = () =>
            {
                WithoutSystemAnimation(() => ShowWindow(hwnd, SW_RESTORE));
                Native.ForceForeground(hwnd);
                Busy.Remove(hwnd);
            },
        });
    }

    /// <summary>Where a minimized window will be once restored, in screen pixels.</summary>
    private static Int32Rect? RestoredFrame(IntPtr hwnd)
    {
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return null;
        var r = placement.rcNormalPosition;

        // It comes back maximized: it fills its screen's work area.
        if ((placement.flags & WPF_RESTORETOMAXIMIZED) != 0)
        {
            var monitor = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info)) r = info.rcWork;
        }
        return r.Right > r.Left && r.Bottom > r.Top ? new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;
    }

    private static void RestorePlain(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        Native.ForceForeground(hwnd);
    }

    // ---------------------------------------------------------------- Pictures of windows

    private static Int32Rect? FrameOf(IntPtr hwnd)
    {
        // The visible frame, without the invisible resize borders Windows 10/11 add around windows.
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<RECT>()) != 0
            && !GetWindowRect(hwnd, out r)) return null;
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static (BitmapSource Image, Int32Rect Frame)? Snapshot(IntPtr hwnd, bool keep = true)
    {
        foreach (var gone in Snapshots.Keys.Where(k => !IsWindow(k)).ToList()) Snapshots.Remove(gone);

        // PrintWindow waits for the app to draw: never ask a frozen one, or the dock would freeze too.
        if (IsIconic(hwnd) || IsHungAppWindow(hwnd) || !GetWindowRect(hwnd, out var outer) || FrameOf(hwnd) is not { } frame)
            return null;

        var width = outer.Right - outer.Left;
        var height = outer.Bottom - outer.Top;
        if (width < 40 || height < 40 || width > 16000 || height > 16000) return null;

        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT)) return null;
            SelectObject(memory, old);

            var crop = new Int32Rect(Math.Max(0, frame.X - outer.Left), Math.Max(0, frame.Y - outer.Top), frame.Width, frame.Height);
            crop.Width = Math.Min(crop.Width, width - crop.X);
            crop.Height = Math.Min(crop.Height, height - crop.Y);
            if (crop.Width <= 0 || crop.Height <= 0) return null;

            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, crop, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            var result = ((BitmapSource)image, new Int32Rect(frame.X, frame.Y, crop.Width, crop.Height));
            if (keep) Snapshots[hwnd] = result;
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---------------------------------------------------------------- Making a window see-through

    private sealed record HiddenWindow(bool WasLayered, byte Alpha, uint Flags);

    private static HiddenWindow? Hide(IntPtr hwnd)
    {
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        var wasLayered = (ex & WS_EX_LAYERED) != 0;
        byte alpha = 255;
        uint flags = 0;
        if (wasLayered && !GetLayeredWindowAttributes(hwnd, out _, out alpha, out flags)) return null; // drawn its own way: leave it

        if (!wasLayered) SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);
        if (!SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA))
        {
            if (!wasLayered) SetWindowLong(hwnd, GWL_EXSTYLE, ex);
            return null;
        }
        return new HiddenWindow(wasLayered, alpha, flags);
    }

    private static void Reveal(IntPtr hwnd, HiddenWindow hidden)
    {
        if (!IsWindow(hwnd)) return;
        if (hidden.WasLayered)
        {
            SetLayeredWindowAttributes(hwnd, 0, hidden.Alpha, hidden.Flags == 0 ? LWA_ALPHA : hidden.Flags);
        }
        else
        {
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) & ~WS_EX_LAYERED);
            // Some apps only repaint once told to.
            RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_FRAME);
        }
    }

    /// <summary>Runs a ShowWindow call with Windows' minimize/restore animation off, then puts the setting back.</summary>
    private static void WithoutSystemAnimation(Action action)
    {
        var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
        var wasOn = SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0) && info.iMinAnimate != 0;
        if (wasOn)
        {
            info.iMinAnimate = 0;
            SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, 0); // not saved: only for this moment
        }
        try
        {
            action();
        }
        finally
        {
            if (wasOn)
            {
                info.iMinAnimate = 1;
                SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, 0);
            }
        }
    }

    // ---------------------------------------------------------------- The effect

    private sealed record Effect(ImageSource Image, Int32Rect Frame, Int32Rect Icon, bool Reverse, double Milliseconds)
    {
        public Action? OnShown { get; init; }
        public Action? OnDone { get; init; }
        public int Frames { get; set; }
        public DateTime Started { get; set; }
        public double Progress { get; set; }
    }

    private static void Start(Effect effect)
    {
        _overlay ??= new Overlay();
        effect.Progress = effect.Reverse ? 1 : 0;
        Effects.Add(effect);
        _emptyFrames = 0;
        _overlay.Appear();

        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        foreach (var effect in Effects.ToList())
        {
            effect.Frames++;
            if (effect.Frames == 1) continue; // first frame: drawn at its start, not yet on screen
            if (effect.Frames == 2)
            {
                // The picture is on screen now: the real window can change underneath it.
                effect.OnShown?.Invoke();
                effect.Started = now;
                continue;
            }

            var t = Math.Min(1, (now - effect.Started).TotalMilliseconds / effect.Milliseconds);
            effect.Progress = effect.Reverse ? 1 - t : t;
            if (t < 1) continue;

            Effects.Remove(effect);
            effect.OnDone?.Invoke();
        }

        _overlay?.InvalidateDrawing();

        // When nothing is left, draw one empty frame before hiding, so it never shows a stale picture next time.
        if (Effects.Count > 0) return;
        if (++_emptyFrames < 2) return;
        _overlay?.Disappear();
        CompositionTarget.Rendering -= OnFrame;
        _running = false;
    }

    /// <summary>
    /// Draws an effect at its current moment (0 = the window, 1 = inside the icon), in overlay DIPs.
    /// The sides curve in (the bottom first) while the bottom, then the top, slide into the icon.
    /// </summary>
    private static void DrawEffect(DrawingContext dc, Effect effect, Point origin, double scale)
    {
        double wl = (effect.Frame.X - origin.X) / scale, wt = (effect.Frame.Y - origin.Y) / scale;
        double wr = wl + effect.Frame.Width / scale, wb = wt + effect.Frame.Height / scale;
        double il = (effect.Icon.X - origin.X) / scale, it = (effect.Icon.Y - origin.Y) / scale;
        double ir = il + effect.Icon.Width / scale, ib = it + effect.Icon.Height / scale;

        var t = effect.Progress;
        var pinch = Ease(Clamp(t / 0.45));
        var bottomSlide = Ease(Clamp((t - 0.12) / 0.6));
        var topSlide = Ease(Clamp((t - 0.3) / 0.7));
        var bottomY = Lerp(wb, ib, bottomSlide);
        var topY = Lerp(wt, it, topSlide);
        var height = bottomY - topY;
        var span = Math.Max(1, ib - wt);
        var fade = t > 0.92 ? (1 - t) / 0.08 : 1;
        if (height < 0.2) return;

        if (fade < 1) dc.PushOpacity(fade);
        for (var i = 0; i < Strips; i++)
        {
            var y0 = topY + height * i / Strips;
            var y1 = topY + height * (i + 1) / Strips + 0.5; // a hair of overlap hides the seams
            var near = Clamp(((y0 + y1) / 2 - wt) / span);
            var squeeze = Math.Max(pinch * SmoothStep(near), topSlide);
            var x0 = Lerp(wl, il, squeeze);
            var x1 = Lerp(wr, ir, squeeze);
            if (x1 - x0 < 0.1) continue;

            // The whole picture, stretched to this strip's width, clipped to the strip: one picture on the
            // graphics card instead of a cut-out per strip.
            dc.PushClip(new RectangleGeometry(new Rect(x0, y0, x1 - x0, y1 - y0)));
            dc.DrawImage(effect.Image, new Rect(x0, topY, x1 - x0, height));
            dc.Pop();
        }
        if (fade < 1) dc.Pop();
    }

    private static double Clamp(double v) => Math.Max(0, Math.Min(1, v));
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double SmoothStep(double x) => x * x * (3 - 2 * x);
    private static double Ease(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>The see-through window the effect is drawn on: the whole desktop, made once, hidden when idle.</summary>
    private sealed class Overlay : Window
    {
        private readonly Surface _surface = new();
        private IntPtr _hwnd;
        private Int32Rect _bounds;

        public Overlay()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = false; // see-through via DWM instead: the graphics card draws it
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Content = _surface;
            Title = "CDock genie";

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, clickThrough: true);
                if (HwndSource.FromHwnd(_hwnd) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                var none = DWMWCP_DONOTROUND;
                DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref none, sizeof(int));
                var noBorder = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
            };

            // Made off screen and tiny, then hidden: ready for the first effect without a flash.
            Left = -10000;
            Top = -10000;
            Width = 1;
            Height = 1;
            Show();
            ShowWindow(_hwnd, SW_HIDE);
        }

        public Point Origin => new(_bounds.X, _bounds.Y);

        public void Appear()
        {
            // The whole desktop (all monitors), in pixels; just under the dock.
            var bounds = new Int32Rect(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
            var flags = SWP_NOACTIVATE | SWP_SHOWWINDOW;
            if (bounds == _bounds) flags |= SWP_NOMOVE | SWP_NOSIZE;
            _bounds = bounds;
            SetWindowPos(_hwnd, Below != IntPtr.Zero ? Below : HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
            InvalidateDrawing();
        }

        public void Disappear() => ShowWindow(_hwnd, SW_HIDE);

        public void InvalidateDrawing() => _surface.InvalidateVisual();

        private sealed class Surface : FrameworkElement
        {
            protected override void OnRender(DrawingContext dc)
            {
                if (Parent is not Overlay window) return;
                var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                foreach (var effect in Effects) DrawEffect(dc, effect, window.Origin, scale);
            }
        }
    }

    // ---------------------------------------------------------------- Win32

    private const int SW_HIDE = 0;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const uint SPI_GETANIMATION = 0x0048;
    private const uint SPI_SETANIMATION = 0x0049;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x2;
    private const uint RDW_INVALIDATE = 0x1;
    private const uint RDW_ALLCHILDREN = 0x80;
    private const uint RDW_FRAME = 0x400;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private const uint WPF_RESTORETOMAXIMIZED = 0x2;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public uint length, flags, showCmd;
        public int minX, minY, maxX, maxY;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO info, uint winIni);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, uint flags);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);
}
