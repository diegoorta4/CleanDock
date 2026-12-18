using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanDock;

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
/// CleanDock started, and always ends exactly where the window is.
/// </summary>
internal static class Genie
{
    private const int Strips = 160;
    private const double MinimizeMs = 480;
    private const double RestoreMs = 420;
    private const double MaxStepMs = 40;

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

    /// <summary>The screen edge the dock is on: windows pour down into a dock at the bottom, sideways into one at a side.</summary>
    public static DockEdge Edge { get; set; } = DockEdge.Bottom;

    /// <summary>
    /// Also takes a picture of windows minimized from their own title bar (when Windows starts minimizing them),
    /// as a fallback for restoring them later.
    /// </summary>
    public static void WatchMinimizes()
    {
        if (_hook != IntPtr.Zero) return;
        _hookProc = (_, _, hwnd, idObject, _, _, _) =>
        {
            if (idObject != 0 || hwnd == IntPtr.Zero || Busy.Contains(hwnd)) return;

            // Minimized from its own button, which we saw being pressed: pour it into its icon.
            if (_armed == hwnd && Snapshots.TryGetValue(hwnd, out var shot) && IconFor?.Invoke(hwnd) is { Width: > 0 } icon)
            {
                Disarm();
                Busy.Add(hwnd);
                Start(new Effect(shot.Image, shot.Frame, icon, Reverse: false, MinimizeMs) { OnDone = () => Busy.Remove(hwnd) });
                return;
            }

            // Otherwise just keep a picture for restoring it later. Never once it's already minimized: the
            // picture would be a tiny title bar far off screen.
            if (!IsIconic(hwnd)) Snapshot(hwnd);
        };
        _hook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        WatchMinimizeButtons();
    }

    /// <summary>Where a window's dock icon is (screen pixels), or null if it has none.</summary>
    public static Func<IntPtr, Int32Rect?>? IconFor { get; set; }

    // ---------------------------------------------------------------- Minimize buttons of the windows themselves

    // When the mouse goes down on a window's own minimize button, a picture of the window is taken and Windows'
    // animation is switched off, before the button is released and the window minimizes. Then the minimize hook
    // above plays the genie instead. If it doesn't minimize after all, everything goes back after a moment.
    private static IntPtr _armed;
    private static bool _animationOff;
    private static readonly System.Windows.Threading.DispatcherTimer DisarmTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private static LowLevelMouseProc? _mouseProc; // kept alive: the hook calls it from native code

    private static void WatchMinimizeButtons()
    {
        DisarmTimer.Tick += (_, _) => Disarm();
        var dispatcher = Application.Current.Dispatcher;
        // Its own thread: the mouse never waits for the dock to be free.
        var thread = new Thread(() =>
        {
            _mouseProc = (code, message, data) =>
            {
                if (code >= 0 && message == WM_LBUTTONDOWN)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data);
                    dispatcher.BeginInvoke(() => OnMouseDown(info.X, info.Y));
                }
                return CallNextHookEx(IntPtr.Zero, code, message, data);
            };
            if (SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0) == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        }) { IsBackground = true, Name = "CleanDock minimize buttons" };
        thread.Start();
    }

    private static void OnMouseDown(int x, int y)
    {
        var hwnd = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), GA_ROOT);
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || Busy.Contains(hwnd) || !OnMinimizeButton(hwnd, x, y)) return;
        if (IconFor?.Invoke(hwnd) is not { Width: > 0 }) return;

        // Animation off first: the button may be released any moment.
        if (!_animationOff) _animationOff = SetSystemAnimation(false);
        _armed = hwnd;
        DisarmTimer.Stop();
        DisarmTimer.Start();
        Snapshot(hwnd);
    }

    private static void Disarm()
    {
        DisarmTimer.Stop();
        _armed = IntPtr.Zero;
        if (_animationOff) SetSystemAnimation(true);
        _animationOff = false;
    }

    /// <summary>Whether the point is on the window's minimize button.</summary>
    private static bool OnMinimizeButton(IntPtr hwnd, int x, int y)
    {
        // Asked to the window itself first (most apps answer, even those drawing their own buttons).
        var point = (IntPtr)((y & 0xFFFF) << 16 | (x & 0xFFFF));
        if (SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, point, SMTO_ABORTIFHUNG, 50, out var hit) != IntPtr.Zero)
        {
            if (hit == HTMINBUTTON) return true;
            if (hit == HTCLOSE || hit == HTMAXBUTTON) return false;
        }

        // Otherwise by where it is: the first of the three buttons at the top right.
        if (!GetWindowRect(hwnd, out var outer)) return false;
        RECT buttons;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out buttons, Marshal.SizeOf<RECT>()) != 0 || buttons.Right <= buttons.Left)
        {
            var frame = FrameOf(hwnd) ?? new Int32Rect(outer.Left, outer.Top, outer.Right - outer.Left, outer.Bottom - outer.Top);
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var width = (int)(138 * scale);
            buttons = new RECT { Left = frame.X + frame.Width - width - outer.Left, Top = frame.Y - outer.Top, Right = frame.X + frame.Width - outer.Left, Bottom = frame.Y - outer.Top + (int)(30 * scale) };
        }
        var third = (buttons.Right - buttons.Left) / 3;
        return x >= outer.Left + buttons.Left && x < outer.Left + buttons.Left + third
            && y >= outer.Top + buttons.Top && y < outer.Top + buttons.Bottom;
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
        if (_animationOff) SetSystemAnimation(true);
        _animationOff = false;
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

    /// <summary>Restores a minimized window out of the icon (screen pixels) and brings it forward.</summary>
    public static void Restore(IntPtr hwnd, Int32Rect icon)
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
            // Play the effect with another picture of it and restore it as it lands.
            RestoreAfterEffect(hwnd, icon);
            return;
        }

        Busy.Add(hwnd);
        Hidden[hwnd] = hidden;
        WithoutSystemAnimation(() => ShowWindow(hwnd, SW_RESTORE));
        Native.ForceForeground(hwnd);

        // A fresh picture at its real place; the one from when it minimized if the app can't draw one now.
        // A window minimized for a long time may not have drawn itself yet (browsers and Chromium apps drop their
        // picture): an empty snapshot would make the effect invisible. Then the one from when it minimized, or
        // another try once it's been told to draw.
        var shot = Snapshot(hwnd, keep: false);
        if (shot is null && Snapshots.TryGetValue(hwnd, out var old) && FrameOf(hwnd) is { } frame)
            shot = (old.Image, frame);
        if (shot is null)
        {
            RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_FRAME | RDW_UPDATENOW);
            shot = Snapshot(hwnd, keep: false);
        }
        if (shot is null) Log($"restore: no picture of {hwnd}, plain restore");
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

    private static void RestoreAfterEffect(IntPtr hwnd, Int32Rect icon)
    {
        // Best: the picture taken when it minimized; it comes back where (and as big as) it was.
        if (Snapshots.Remove(hwnd, out var shot))
        {
            var target = RestoredFrame(hwnd) is { } t && t.Width == shot.Frame.Width && t.Height == shot.Frame.Height ? t : shot.Frame;
            Busy.Add(hwnd);
            Start(new Effect(shot.Image, target, icon, Reverse: true, RestoreMs)
            {
                OnDone = () =>
                {
                    WithoutSystemAnimation(() => ShowWindow(hwnd, SW_RESTORE));
                    Native.ForceForeground(hwnd);
                    Busy.Remove(hwnd);
                },
            });
            return;
        }

        // No picture (minimized before CleanDock started): bring it back behind every other window, take one there,
        // and bring it forward when the effect lands.
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        WithoutSystemAnimation(() => ShowWindow(hwnd, SW_SHOWNOACTIVATE));
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        var fresh = Snapshot(hwnd, keep: false);
        if (fresh is null)
        {
            Log($"restore after effect: no picture of {hwnd}, plain restore");
            RestorePlain(hwnd);
            return;
        }

        Busy.Add(hwnd);
        Start(new Effect(fresh.Value.Image, fresh.Value.Frame, icon, Reverse: true, RestoreMs)
        {
            OnDone = () =>
            {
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
            if (IsBlank(image))
            {
                // Not drawn yet (browsers and Chromium apps drop their picture while minimized for long):
                // an empty picture would make the effect invisible.
                Log($"blank snapshot of {hwnd}");
                return null;
            }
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

    /// <summary>
    /// Whether a snapshot came out empty: every sampled pixel see-through or pure black, or all one flat color
    /// (a browser that restored but hasn't painted its page yet shows only its background color).
    /// </summary>
    private static bool IsBlank(BitmapSource image)
    {
        try
        {
            var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            const int Steps = 24;
            var dark = true;
            int[] min = [255, 255, 255], max = [0, 0, 0];
            for (var i = 0; i < Steps; i++)
            for (var j = 0; j < Steps; j++)
            {
                var x = (int)((i + 0.5) * bgra.PixelWidth / Steps);
                var y = (int)((j + 0.5) * bgra.PixelHeight / Steps);
                bgra.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                if (pixel[3] != 0 && pixel[0] + pixel[1] + pixel[2] > 6) dark = false;
                for (var c = 0; c < 3; c++)
                {
                    min[c] = Math.Min(min[c], pixel[c]);
                    max[c] = Math.Max(max[c], pixel[c]);
                }
            }
            var flat = max[0] - min[0] < 10 && max[1] - min[1] < 10 && max[2] - min[2] < 10;
            return dark || flat;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Notes why an effect didn't play, in %AppData%\CleanDock\genie.log (kept small).</summary>
    private static void Log(string text)
    {
        try
        {
            var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDock", "genie.log");
            if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 64 * 1024) System.IO.File.Delete(path);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch
        {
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
        var wasOn = !_animationOff && SetSystemAnimation(false);
        try
        {
            action();
        }
        finally
        {
            if (wasOn) SetSystemAnimation(true);
        }
    }

    /// <summary>
    /// Switches Windows' minimize/restore animation (not saved: only for this moment). Switching it off returns
    /// whether it was on, so it's only switched back on if it was on before.
    /// </summary>
    private static bool SetSystemAnimation(bool on)
    {
        var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
        if (!on && !(SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0) && info.iMinAnimate != 0)) return false;
        info.iMinAnimate = on ? 1 : 0;
        SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, 0);
        return true;
    }

    // ---------------------------------------------------------------- The effect

    private sealed record Effect(ImageSource Image, Int32Rect Frame, Int32Rect Icon, bool Reverse, double Milliseconds)
    {
        public Action? OnShown { get; init; }
        public Action? OnDone { get; init; }
        public int Frames { get; set; }
        public long LastFrame { get; set; }
        public double Elapsed { get; set; }
        public double Progress { get; set; }

        /// <summary>Which way it pours (the dock's edge when it started).</summary>
        public DockEdge Edge { get; } = Genie.Edge;

        /// <summary>
        /// One brush per strip, each showing its own slice of the picture. Made once: every frame only moves
        /// rectangles, and the graphics card keeps the one picture.
        /// </summary>
        public ImageBrush[] Slices => _slices ??= MakeSlices(Image, Edge);
        private ImageBrush[]? _slices;

        /// <summary>
        /// The picture cut into strips across the way it pours, the first being the side farthest from the
        /// dock: rows from the top for a dock at the bottom, columns from the far side for a side dock.
        /// </summary>
        private static ImageBrush[] MakeSlices(ImageSource image, DockEdge edge)
        {
            var slices = new ImageBrush[Strips];
            for (var i = 0; i < Strips; i++)
            {
                var slice = new ImageBrush(image)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewbox = edge switch
                    {
                        DockEdge.Left => new Rect(1 - (double)(i + 1) / Strips, 0, 1.0 / Strips, 1),
                        DockEdge.Right => new Rect((double)i / Strips, 0, 1.0 / Strips, 1),
                        _ => new Rect(0, (double)i / Strips, 1, 1.0 / Strips),
                    },
                };
                // Mipmapped: a big window shrunk to an icon stays smooth instead of grainy.
                RenderOptions.SetBitmapScalingMode(slice, BitmapScalingMode.HighQuality);
                RenderOptions.SetCachingHint(slice, CachingHint.Cache);
                slice.Freeze();
                slices[i] = slice;
            }
            return slices;
        }
    }

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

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
        var now = Clock.ElapsedMilliseconds;
        foreach (var effect in Effects.ToList())
        {
            effect.Frames++;
            if (effect.Frames == 1) continue; // first frame: drawn at its start, not yet on screen
            if (effect.Frames == 2)
            {
                // The picture is on screen now: the real window can change underneath it.
                effect.OnShown?.Invoke();
                effect.LastFrame = now;
                continue;
            }

            // Time moves on at most a few frames' worth per frame: after a while idle the first frames can take
            // long (the graphics card waking up, the picture going to it), and a plain clock would then have
            // finished the effect before it was ever seen.
            if (now - effect.LastFrame > 250) Log($"slow frame: {now - effect.LastFrame} ms");
            effect.Elapsed += Math.Min(now - effect.LastFrame, MaxStepMs);
            effect.LastFrame = now;
            var t = Math.Min(1, effect.Elapsed / effect.Milliseconds);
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
        // Worked out as if the dock were at the bottom: "down" (u) runs toward the dock, "across" (v) along it.
        // For a side dock the same shape is turned on its side.
        var window = new Rect((effect.Frame.X - origin.X) / scale, (effect.Frame.Y - origin.Y) / scale, effect.Frame.Width / scale, effect.Frame.Height / scale);
        var iconRect = new Rect((effect.Icon.X - origin.X) / scale, (effect.Icon.Y - origin.Y) / scale, effect.Icon.Width / scale, effect.Icon.Height / scale);
        var edge = effect.Edge;
        (double Across0, double Across1, double Down0, double Down1) Turn(Rect r) => edge switch
        {
            DockEdge.Left => (r.Top, r.Bottom, -r.Right, -r.Left),
            DockEdge.Right => (r.Top, r.Bottom, r.Left, r.Right),
            _ => (r.Left, r.Right, r.Top, r.Bottom),
        };
        Point OnScreen(double across, double down) => edge switch
        {
            DockEdge.Left => new Point(-down, across),
            DockEdge.Right => new Point(down, across),
            _ => new Point(across, down),
        };
        var (wl, wr, wt, wb) = Turn(window);
        var (il, ir, it, ib) = Turn(iconRect);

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

        // The sides at a given height: they curve in toward the icon.
        (double Left, double Right) Sides(double y)
        {
            var squeeze = Math.Max(pinch * SmoothStep(Clamp((y - wt) / span)), topSlide);
            return (Lerp(wl, il, squeeze), Lerp(wr, ir, squeeze));
        }

        if (fade < 1) dc.PushOpacity(fade);
        var top = Sides(topY);
        for (var i = 0; i < Strips; i++)
        {
            // Each strip is a slanted band, its sides joining the next strip's: the edge is one smooth curve
            // instead of a staircase of little rectangles.
            var y0 = topY + height * i / Strips;
            var y1 = topY + height * (i + 1) / Strips;
            var bottom = Sides(y1);
            var overlap = i < Strips - 1 ? 0.6 : 0; // a hair of overlap hides the seams between strips
            if (Math.Max(top.Right - top.Left, bottom.Right - bottom.Left) >= 0.1)
            {
                var band = new StreamGeometry();
                using (var g = band.Open())
                {
                    g.BeginFigure(OnScreen(top.Left, y0), isFilled: true, isClosed: true);
                    g.LineTo(OnScreen(top.Right, y0), isStroked: false, isSmoothJoin: false);
                    g.LineTo(OnScreen(bottom.Right, y1 + overlap), isStroked: false, isSmoothJoin: false);
                    g.LineTo(OnScreen(bottom.Left, y1 + overlap), isStroked: false, isSmoothJoin: false);
                }
                band.Freeze();
                dc.DrawGeometry(effect.Slices[i], null, band);
            }
            top = bottom;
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
            Title = "CleanDock genie";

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
            Hide();
        }

        public Point Origin => new(_bounds.X, _bounds.Y);

        public void Appear()
        {
            // The whole desktop (all monitors), in pixels, but one pixel short at the top: a window exactly the
            // size of the screen counts as a full-screen app for Windows, and the menu bar would step aside.
            // Just under the dock.
            var bounds = new Int32Rect(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN) + 1,
                GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN) - 1);
            _bounds = bounds;
            if (!IsVisible) Show();
            SetWindowPos(_hwnd, Below != IntPtr.Zero ? Below : HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE);
            InvalidateDrawing();
        }

        public void Disappear() => Hide();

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
    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_BOTTOM = new(1);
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
    private const uint RDW_UPDATENOW = 0x100;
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

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const uint WM_NCHITTEST = 0x0084;
    private const int HTMINBUTTON = 8, HTMAXBUTTON = 9, HTCLOSE = 20;
    private const uint SMTO_ABORTIFHUNG = 0x2;
    private const uint GA_ROOT = 2;
    private const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public int X, Y;
        public uint mouseData, flags, time;
        public IntPtr extraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT pt;
    }

    private delegate IntPtr LowLevelMouseProc(int code, int message, IntPtr data);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, int message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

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
