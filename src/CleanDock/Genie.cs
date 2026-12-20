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
    /// <summary>Rows of the genie's mesh: each row of the window is stretched exactly to its width there.</summary>
    private const int Rows = 240;
    private const double MinimizeMs = 480;
    private const double RestoreMs = 420;
    private const double MaxStepMs = 40;
    /// <summary>After a restore lands, its picture stays over the window this long, then fades: many apps show
    /// nothing for a few frames once restored, and without it there'd be a blink of desktop.</summary>
    private const double HoldMs = 100;
    private const double FadeMs = 120;

    /// <summary>
    /// The animation: "genie" (the window pours into its icon), "scale" (it shrinks into the icon and fades, like
    /// Windows 11), "pop" (it sinks back a little and fades), "glide" (it slides toward the dock and fades), or
    /// "none" (no animation at all, not even Windows' own).
    /// </summary>
    public static string Style { get; set; } = "genie";

    /// <summary>How long the animations last: 1 is normal, less is faster.</summary>
    public static double Speed { get; set; } = 1;

    /// <summary>How long the current style lasts, minimizing or restoring.</summary>
    private static double Ms(bool restoring) => Speed * (Style switch
    {
        "scale" => restoring ? 333 : 250,
        "pop" => restoring ? 360 : 300,
        "glide" => restoring ? 380 : 320,
        _ => restoring ? RestoreMs : MinimizeMs,
    });

    /// <summary>The speed setting as a factor of the normal length.</summary>
    public static double SpeedOf(string speed) => speed switch
    {
        "fast" => 0.74,
        "slow" => 1.32,
        _ => 1,
    };

    /// <summary>A picture of each window taken just before it minimized (used if a fresh one can't be taken).</summary>
    private static readonly Dictionary<IntPtr, (BitmapSource Image, Int32Rect Frame)> Snapshots = [];
    /// <summary>The order they were taken in: only the last few are kept (each is a whole window, megabytes).</summary>
    private static readonly List<IntPtr> SnapshotOrder = [];
    private const int SnapshotsKept = 6;

    private static void Keep(IntPtr hwnd, (BitmapSource Image, Int32Rect Frame) shot)
    {
        Snapshots[hwnd] = shot;
        SnapshotOrder.Remove(hwnd);
        SnapshotOrder.Add(hwnd);
        while (SnapshotOrder.Count > SnapshotsKept)
        {
            Snapshots.Remove(SnapshotOrder[0]);
            SnapshotOrder.RemoveAt(0);
        }
    }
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

            // Minimized from its own button, which we saw being pressed: pour it into its icon (with the picture
            // taken on the press or, if the app wouldn't give one, its live thumbnail).
            if (_armed == hwnd && Style != "none" && IconFor?.Invoke(hwnd) is { Width: > 0 } icon)
            {
                var effect = Snapshots.TryGetValue(hwnd, out var shot)
                    ? new Effect(shot.Image, shot.Frame, icon, Reverse: false, Ms(false))
                    : _armedLive is { } live ? live with { Icon = icon, Milliseconds = Ms(false) } : null;
                if (effect is not null)
                {
                    Disarm();
                    Busy.Add(hwnd);
                    NoTransitionsFor(hwnd, effect.Milliseconds + 500);
                    effect.OnDone = () => Busy.Remove(hwnd);
                    Start(effect);
                    return;
                }
            }
            if (_armed == hwnd && Style == "none") Disarm(); // Windows' animation stays off for it a moment longer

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
    private static Effect? _armedLive;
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

        // Windows' animation off first, for this window only (all windows if it won't take it): the button may be
        // released any moment.
        if (!NoTransitionsFor(hwnd, 1500) && !_animationOff) _animationOff = SetSystemAnimation(false);
        _armed = hwnd;
        _armedLive = null;
        DisarmTimer.Stop();
        DisarmTimer.Start();
        if (Style == "none") return;
        Snapshots.Remove(hwnd);
        if (Snapshot(hwnd) is null) _armedLive = Live(hwnd, default, Ms(false));
    }

    private static void Disarm()
    {
        DisarmTimer.Stop();
        _armed = IntPtr.Zero;
        _armedLive = null;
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
        foreach (var hwnd in NoTransitions.Keys.ToList()) SetTransitions(hwnd, true);
        NoTransitions.Clear();
        if (_animationOff) SetSystemAnimation(true);
        _animationOff = false;
    }

    // ---------------------------------------------------------------- Minimize and restore

    /// <summary>Minimizes the window into the icon (screen pixels).</summary>
    public static void Minimize(IntPtr hwnd, Int32Rect icon)
    {
        if (IsIconic(hwnd) || Busy.Contains(hwnd)) return;
        if (Style == "none")
        {
            WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_MINIMIZE));
            return;
        }

        Busy.Add(hwnd);
        // The picture taken when the icon was pressed, if it's still that window; else a new one; else, if the app
        // won't give one, its live thumbnail (drawn by DWM, never blank).
        var shot = Prepared(hwnd) ?? Snapshot(hwnd);
        var effect = icon.Width == 0 ? null
            : shot is { } s ? new Effect(s.Image, s.Frame, icon, Reverse: false, Ms(false))
            : Live(hwnd, icon, Ms(false));
        if (effect is null)
        {
            ShowWindow(hwnd, SW_MINIMIZE);
            Busy.Remove(hwnd);
            return;
        }

        // The picture goes on screen first; then the real window goes away underneath it.
        effect.OnShown = () => WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_MINIMIZE), effect.Milliseconds + 500);
        effect.OnDone = () => Busy.Remove(hwnd);
        Start(effect);
    }

    /// <summary>
    /// Takes the pictures of the windows about to be minimized when the dock icon is pressed (not released), so
    /// the click finds them ready and the animation starts at once.
    /// </summary>
    public static void PrepareMinimize(IEnumerable<IntPtr> windows)
    {
        if (Style == "none") return;
        foreach (var hwnd in windows)
        {
            if (IsIconic(hwnd) || Busy.Contains(hwnd)) continue;
            Snapshots.Remove(hwnd);
            if (Snapshot(hwnd) is not null) PreparedAt[hwnd] = Clock.ElapsedMilliseconds;
        }
    }

    private static readonly Dictionary<IntPtr, long> PreparedAt = [];

    /// <summary>The picture taken on the press, if recent and the window hasn't moved or changed size since.</summary>
    private static (BitmapSource Image, Int32Rect Frame)? Prepared(IntPtr hwnd)
    {
        if (!PreparedAt.Remove(hwnd, out var at) || Clock.ElapsedMilliseconds - at > 2000) return null;
        if (!Snapshots.TryGetValue(hwnd, out var shot) || FrameOf(hwnd) is not { } frame) return null;
        return frame.X == shot.Frame.X && frame.Y == shot.Frame.Y && Math.Abs(frame.Width - shot.Frame.Width) <= 2 && Math.Abs(frame.Height - shot.Frame.Height) <= 2
            ? shot : null;
    }

    /// <summary>An effect drawn from the window's live DWM thumbnail instead of a picture (null if it has no frame).</summary>
    private static Effect? Live(IntPtr hwnd, Int32Rect icon, double ms)
    {
        if (IsIconic(hwnd) || !GetWindowRect(hwnd, out var outer) || FrameOf(hwnd) is not { Width: >= 40, Height: >= 40 } frame) return null;
        Log($"live thumbnail for {hwnd}");
        return new Effect(null, frame, icon, Reverse: false, ms)
        {
            Source = hwnd,
            SourceArea = new Int32Rect(frame.X - outer.Left, frame.Y - outer.Top, frame.Width, frame.Height),
        };
    }

    /// <summary>Restores a minimized window out of the icon (screen pixels) and brings it forward.</summary>
    public static void Restore(IntPtr hwnd, Int32Rect icon)
    {
        if (!IsIconic(hwnd) || Busy.Contains(hwnd) || icon.Width == 0 || Style == "none")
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
        WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_RESTORE));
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
        Start(new Effect(shot.Value.Image, shot.Value.Frame, icon, Reverse: true, Ms(true))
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
            Start(new Effect(shot.Image, target, icon, Reverse: true, Ms(true))
            {
                OnDone = () =>
                {
                    WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_RESTORE));
                    Native.ForceForeground(hwnd);
                    Busy.Remove(hwnd);
                },
            });
            return;
        }

        // No picture (minimized before CleanDock started): bring it back behind every other window, take one there,
        // and bring it forward when the effect lands.
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_SHOWNOACTIVATE));
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        var fresh = Snapshot(hwnd, keep: false);
        if (fresh is null)
        {
            Log($"restore after effect: no picture of {hwnd}, plain restore");
            RestorePlain(hwnd);
            return;
        }

        Busy.Add(hwnd);
        Start(new Effect(fresh.Value.Image, fresh.Value.Frame, icon, Reverse: true, Ms(true))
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
        if (IsIconic(hwnd))
        {
            if (Style == "none") WithoutAnimation(hwnd, () => ShowWindow(hwnd, SW_RESTORE));
            else ShowWindow(hwnd, SW_RESTORE);
        }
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
        foreach (var gone in Snapshots.Keys.Where(k => !IsWindow(k)).ToList())
        {
            Snapshots.Remove(gone);
            SnapshotOrder.Remove(gone);
        }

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
            if (!PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT)) return keep ? FromScreen(hwnd, frame) : null;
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
                return keep ? FromScreen(hwnd, frame) : null;
            }
            var result = ((BitmapSource)image, new Int32Rect(frame.X, frame.Y, crop.Width, crop.Height));
            if (keep) Keep(hwnd, result);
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
    /// When a window won't draw itself for PrintWindow (an app just opened, a Chromium window that let its picture
    /// go), but it's right there in front about to be minimized: the picture is taken from the screen instead.
    /// Only if nothing else covers it (checked at a few points), so the picture is really that window.
    /// </summary>
    private static (BitmapSource Image, Int32Rect Frame)? FromScreen(IntPtr hwnd, Int32Rect frame)
    {
        if (IsIconic(hwnd) || !IsWindowVisible(hwnd)) return null;
        for (var i = 1; i <= 3; i++)
        for (var j = 1; j <= 3; j++)
        {
            var point = new POINT { X = frame.X + frame.Width * i / 4, Y = frame.Y + frame.Height * j / 4 };
            var under = GetAncestor(WindowFromPoint(point), GA_ROOT);
            if (under != hwnd && !AppWindows.IsOwn(under)) return null; // covered (the dock may sit over it: that's fine)
        }
        if (Screenshot.Grab(frame) is not { } image || IsBlank(image)) return null;
        Log($"snapshot of {hwnd} taken from the screen");
        var result = (image, frame);
        Keep(hwnd, result);
        return result;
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

    // Windows' own minimize/restore animation is switched off for just the window being animated
    // (DWMWA_TRANSITIONS_FORCEDISABLED), and back on a moment later. Only if a window won't take it (apps running
    // as administrator) is it switched off for all windows, for the length of the call.
    private static readonly Dictionary<IntPtr, long> NoTransitions = [];
    private static System.Windows.Threading.DispatcherTimer? _transitionsTimer;

    private static bool SetTransitions(IntPtr hwnd, bool on)
    {
        var disabled = on ? 0 : 1;
        return IsWindow(hwnd) && DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int)) == 0;
    }

    /// <summary>Switches Windows' animation off for one window for a while. False if the window won't have it.</summary>
    private static bool NoTransitionsFor(IntPtr hwnd, double ms)
    {
        if (!NoTransitions.ContainsKey(hwnd) && !SetTransitions(hwnd, false)) return false;
        var until = Clock.ElapsedMilliseconds + (long)ms;
        NoTransitions[hwnd] = NoTransitions.TryGetValue(hwnd, out var old) ? Math.Max(old, until) : until;
        if (_transitionsTimer is null)
        {
            _transitionsTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
            _transitionsTimer.Tick += (_, _) =>
            {
                var now = Clock.ElapsedMilliseconds;
                foreach (var (window, end) in NoTransitions.ToList())
                {
                    if (end > now || Busy.Contains(window)) continue;
                    SetTransitions(window, true);
                    NoTransitions.Remove(window);
                }
                if (NoTransitions.Count == 0) _transitionsTimer!.Stop();
            };
        }
        _transitionsTimer.Start();
        return true;
    }

    /// <summary>Runs a ShowWindow call with Windows' animation off for that window.</summary>
    private static void WithoutAnimation(IntPtr hwnd, Action action, double ms = 800)
    {
        if (NoTransitionsFor(hwnd, ms)) action();
        else WithoutSystemAnimation(action);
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

    private sealed record Effect(ImageSource? Image, Int32Rect Frame, Int32Rect Icon, bool Reverse, double Milliseconds)
    {
        public Action? OnShown { get; set; }
        public Action? OnDone { get; set; }
        public int Frames { get; set; }
        public double LastFrame { get; set; }
        public double Elapsed { get; set; }
        public double Progress { get; set; }
        /// <summary>Landed: OnDone has run; a restore's picture may still be held over the window, then fade.</summary>
        public bool Landed { get; set; }
        public double TailOpacity { get; set; } = 1;

        /// <summary>Which way it pours (the dock's edge when it started).</summary>
        public DockEdge Edge { get; init; } = Genie.Edge;

        /// <summary>The animation style when it started.</summary>
        public string Style { get; init; } = Genie.Style;

        /// <summary>
        /// Without a picture (Image null): the window whose live DWM thumbnail is drawn instead, and where its frame
        /// is inside its own window rectangle (thumbnails count from there).
        /// </summary>
        public IntPtr Source { get; init; }
        public Int32Rect SourceArea { get; init; }
        public List<IntPtr> Thumbs { get; } = [];

        /// <summary>The genie's mesh: the picture laid on a strip of rows that the graphics card draws.</summary>
        public System.Windows.Media.Media3D.GeometryModel3D? Model { get; set; }
        public ImageBrush? Brush { get; set; }
    }

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double _lastRenderingTime = -1;

    private static void Start(Effect effect)
    {
        _overlay ??= new Overlay();
        effect.Progress = effect.Reverse ? 1 : 0;
        Effects.Add(effect);
        _emptyFrames = 0;
        _overlay.Appear();
        if (effect.Source != IntPtr.Zero) RegisterThumbs(effect, _overlay.Handle);

        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        // The time of the frame being drawn (when it will be on screen), not when this happens to run: steadier.
        // WPF may call this more than once for the same frame; only the first counts.
        var now = e is RenderingEventArgs r ? r.RenderingTime.TotalMilliseconds : Clock.Elapsed.TotalMilliseconds;
        if (now == _lastRenderingTime) return;
        _lastRenderingTime = now;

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
            if (now - effect.LastFrame > 250) Log($"slow frame: {now - effect.LastFrame:0} ms");
            effect.Elapsed += Math.Max(0, Math.Min(now - effect.LastFrame, MaxStepMs));
            effect.LastFrame = now;
            var t = Math.Min(1, effect.Elapsed / effect.Milliseconds);
            // "Scale" copies Windows 11: fast out, soft landing (its motion guidance's cubic-bezier(0, 0, 0, 1)).
            var eased = effect.Style == "scale" ? Bezier(0, 0, 0, 1, t) : t;
            effect.Progress = effect.Reverse ? 1 - eased : eased;
            if (t < 1) continue;

            if (!effect.Landed)
            {
                effect.Landed = true;
                effect.OnDone?.Invoke();
                if (effect.Reverse && effect.Image is not null) continue; // held over the window a moment
            }
            else
            {
                var tail = effect.Elapsed - effect.Milliseconds;
                effect.TailOpacity = tail < HoldMs ? 1 : Math.Max(0, 1 - (tail - HoldMs) / FadeMs);
                if (tail < HoldMs + FadeMs) continue;
            }
            Remove(effect);
        }

        if (_overlay is not null)
            foreach (var effect in Effects)
                if (effect.Thumbs.Count > 0) UpdateThumbs(effect, _overlay.Bounds);
        _overlay?.InvalidateDrawing();

        // When nothing is left, draw one empty frame before hiding, so it never shows a stale picture next time.
        if (Effects.Count > 0) return;
        if (++_emptyFrames < 2) return;
        _overlay?.Disappear();
        CompositionTarget.Rendering -= OnFrame;
        _running = false;
    }

    private static void Remove(Effect effect)
    {
        Effects.Remove(effect);
        if (effect.Model is not null) _overlay?.Models.Children.Remove(effect.Model);
        foreach (var thumb in effect.Thumbs) DwmUnregisterThumbnail(thumb);
        effect.Thumbs.Clear();
    }

    // ---- The shapes, worked out as if the dock were at the bottom: "down" runs toward the dock, "across" along it.
    // For a side dock the same shape is turned on its side.

    private static (double Across0, double Across1, double Down0, double Down1) Turn(Rect r, DockEdge edge) => edge switch
    {
        DockEdge.Left => (r.Top, r.Bottom, -r.Right, -r.Left),
        DockEdge.Right => (r.Top, r.Bottom, r.Left, r.Right),
        _ => (r.Left, r.Right, r.Top, r.Bottom),
    };

    private static Point OnScreen(double across, double down, DockEdge edge) => edge switch
    {
        DockEdge.Left => new Point(-down, across),
        DockEdge.Right => new Point(down, across),
        _ => new Point(across, down),
    };

    /// <summary>
    /// The genie at moment t (0 = the window, 1 = inside the icon): the sides curve in (the side nearest the dock
    /// first) while the near edge, then the far one, slide into the icon. Returns where the far edge is, how long
    /// the shape is, its opacity and its sides at any "down" position; null once there's nothing to see.
    /// </summary>
    private static (double Top, double Height, double Fade, Func<double, (double Left, double Right)> Sides)? GenieShape(double t, Rect window, Rect icon, DockEdge edge)
    {
        var (wl, wr, wt, wb) = Turn(window, edge);
        var (il, ir, it, ib) = Turn(icon, edge);
        var pinch = Ease(Clamp(t / 0.45));
        var bottomSlide = Ease(Clamp((t - 0.12) / 0.6));
        var topSlide = Ease(Clamp((t - 0.3) / 0.7));
        var bottomY = Lerp(wb, ib, bottomSlide);
        var topY = Lerp(wt, it, topSlide);
        var height = bottomY - topY;
        var span = Math.Max(1, ib - wt);
        var fade = t > 0.92 ? (1 - t) / 0.08 : 1;
        if (height < 0.2) return null;
        return (topY, height, fade, y =>
        {
            // Smootherstep: the curve of the sides has no kink where it starts or ends.
            var squeeze = Math.Max(pinch * SmootherStep(Clamp((y - wt) / span)), topSlide);
            return (Lerp(wl, il, squeeze), Lerp(wr, ir, squeeze));
        });
    }

    /// <summary>The other styles: where the whole window is drawn, and how opaque, at moment p.</summary>
    private static (Rect Dest, double Opacity) Simple(string style, Rect w, Rect icon, double p, DockEdge edge)
    {
        var q = p * p;
        var cx = w.X + w.Width / 2;
        var cy = w.Y + w.Height / 2;
        switch (style)
        {
            case "scale":
            {
                // Shrinks to 30 % while its centre travels to the icon, and fades (Windows 11's own minimize).
                var s = Lerp(1, 0.3, p);
                var x = Lerp(cx, icon.X + icon.Width / 2, p);
                var y = Lerp(cy, icon.Y + icon.Height / 2, p);
                return (new Rect(x - w.Width * s / 2, y - w.Height * s / 2, w.Width * s, w.Height * s), 1 - p);
            }
            case "pop":
            {
                // Sinks back a little about its centre while it fades.
                var s = 1 - 0.08 * q;
                return (new Rect(cx - w.Width * s / 2, cy - w.Height * s / 2, w.Width * s, w.Height * s), 1 - q);
            }
            default:
            {
                // Glide: slides a little toward the dock while it fades.
                var d = 0.18 * q;
                var dx = edge == DockEdge.Left ? -w.Width * d : edge == DockEdge.Right ? w.Width * d : 0;
                var dy = edge == DockEdge.Bottom ? w.Height * d : 0;
                return (new Rect(w.X + dx, w.Y + dy, w.Width, w.Height), 1 - q);
            }
        }
    }

    /// <summary>Draws an effect with a picture at its current moment, in overlay DIPs.</summary>
    private static void DrawEffect(DrawingContext dc, Effect effect, Point origin, double scale)
    {
        if (effect.Image is null) return; // drawn by DWM (live thumbnail)
        var window = new Rect((effect.Frame.X - origin.X) / scale, (effect.Frame.Y - origin.Y) / scale, effect.Frame.Width / scale, effect.Frame.Height / scale);
        var iconRect = new Rect((effect.Icon.X - origin.X) / scale, (effect.Icon.Y - origin.Y) / scale, effect.Icon.Width / scale, effect.Icon.Height / scale);
        var edge = effect.Edge;

        if (effect.Style != "genie")
        {
            var (dest, opacity) = Simple(effect.Style, window, iconRect, effect.Progress, edge);
            opacity *= effect.TailOpacity;
            if (opacity <= 0.003 || dest.Width < 0.5 || dest.Height < 0.5) return;
            dc.PushOpacity(opacity);
            dc.DrawImage(effect.Image, dest);
            dc.Pop();
            return;
        }

        // The genie is the mesh (UpdateMesh), drawn by the graphics card over this.
    }

    /// <summary>
    /// The genie as a mesh of rows, like Lucent's funnel: every row of the picture is stretched to exactly the
    /// width the shape has there, so the sides are true curves (the graphics card smooths their edges) and the
    /// picture follows them. Rows crowd where the sides bend most. In overlay DIPs, like DrawEffect.
    /// </summary>
    private static void UpdateMesh(Effect effect, Overlay overlay, double scale)
    {
        if (effect.Image is null || effect.Style != "genie") return;
        if (effect.Model is null)
        {
            var brush = new ImageBrush(effect.Image)
            {
                Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.Absolute, // texture 0..1 is the whole picture, whatever the mesh
                Viewport = new Rect(0, 0, 1, 1),
            };
            // Mipmapped: a big window squeezed into the neck stays smooth instead of shimmering.
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            RenderOptions.SetCachingHint(brush, CachingHint.Cache);
            var material = new System.Windows.Media.Media3D.DiffuseMaterial(brush);
            var indices = new System.Windows.Media.Int32Collection(Rows * 6);
            for (var k = 0; k < Rows; k++)
            {
                indices.Add(2 * k); indices.Add(2 * k + 1); indices.Add(2 * k + 2);
                indices.Add(2 * k + 1); indices.Add(2 * k + 3); indices.Add(2 * k + 2);
            }
            indices.Freeze();
            effect.Brush = brush;
            effect.Model = new System.Windows.Media.Media3D.GeometryModel3D
            {
                Geometry = new System.Windows.Media.Media3D.MeshGeometry3D { TriangleIndices = indices },
                Material = material,
                BackMaterial = material,
            };
            overlay.Models.Children.Add(effect.Model);
        }

        var origin = overlay.Origin;
        var window = new Rect((effect.Frame.X - origin.X) / scale, (effect.Frame.Y - origin.Y) / scale, effect.Frame.Width / scale, effect.Frame.Height / scale);
        var iconRect = new Rect((effect.Icon.X - origin.X) / scale, (effect.Icon.Y - origin.Y) / scale, effect.Icon.Width / scale, effect.Icon.Height / scale);
        var edge = effect.Edge;
        var mesh = (System.Windows.Media.Media3D.MeshGeometry3D)effect.Model.Geometry;
        if (GenieShape(effect.Progress, window, iconRect, edge) is not { } shape)
        {
            effect.Brush!.Opacity = 0;
            return;
        }
        effect.Brush!.Opacity = shape.Fade * effect.TailOpacity;

        var (a0, a1, _, _) = Turn(window, edge);
        var full = Math.Max(1, a1 - a0);
        var cuts = StripBounds(Rows, a =>
        {
            var (l, r) = shape.Sides(shape.Top + shape.Height * a);
            return 1 - (r - l) / full;
        });
        var positions = new System.Windows.Media.Media3D.Point3DCollection(2 * (Rows + 1));
        var texture = new PointCollection(2 * (Rows + 1));
        foreach (var a in cuts)
        {
            var y = shape.Top + shape.Height * a;
            var (l, r) = shape.Sides(y);
            var p0 = OnScreen(l, y, edge);
            var p1 = OnScreen(r, y, edge);
            positions.Add(new System.Windows.Media.Media3D.Point3D(p0.X, -p0.Y, 0));
            positions.Add(new System.Windows.Media.Media3D.Point3D(p1.X, -p1.Y, 0));
            // Row a of the picture counts from the side farthest from the dock.
            switch (edge)
            {
                case DockEdge.Left:
                    texture.Add(new Point(1 - a, 0));
                    texture.Add(new Point(1 - a, 1));
                    break;
                case DockEdge.Right:
                    texture.Add(new Point(a, 0));
                    texture.Add(new Point(a, 1));
                    break;
                default:
                    texture.Add(new Point(0, a));
                    texture.Add(new Point(1, a));
                    break;
            }
        }
        positions.Freeze();
        texture.Freeze();
        mesh.Positions = positions;
        mesh.TextureCoordinates = texture;
    }

    // ---- Live thumbnails: when an app won't give a picture of itself, DWM draws the window itself, stretched,
    // in strips (each a flat rectangle). The strips crowd where the sides curve most, so the curve stays smooth.

    private static void RegisterThumbs(Effect effect, IntPtr overlay)
    {
        var down = effect.Edge == DockEdge.Bottom ? effect.Frame.Height : effect.Frame.Width;
        var count = effect.Style == "genie" ? Math.Clamp(down / 8, 24, 64) : 1;
        for (var i = 0; i < count; i++)
        {
            if (DwmRegisterThumbnail(overlay, effect.Source, out var thumb) != 0) break;
            effect.Thumbs.Add(thumb);
        }
        if (_overlay is not null) UpdateThumbs(effect, _overlay.Bounds);
    }

    private static void UpdateThumbs(Effect effect, Int32Rect bounds)
    {
        var edge = effect.Edge;
        var window = new Rect(effect.Frame.X, effect.Frame.Y, effect.Frame.Width, effect.Frame.Height);
        var icon = new Rect(effect.Icon.X, effect.Icon.Y, effect.Icon.Width, effect.Icon.Height);
        var strips = new List<(double A, double B, Rect Dest)>();
        double opacity = 0;
        if (effect.Style != "genie")
        {
            var (dest, o) = Simple(effect.Style, window, icon, effect.Progress, edge);
            strips.Add((0, 1, dest));
            opacity = o;
        }
        else if (GenieShape(effect.Progress, window, icon, edge) is { } shape)
        {
            var (a0, a1, _, _) = Turn(window, edge);
            var full = Math.Max(1, a1 - a0);
            var n = effect.Thumbs.Count;
            var cuts = StripBounds(n, a =>
            {
                var (l, r) = shape.Sides(shape.Top + shape.Height * a);
                return 1 - (r - l) / full;
            });
            for (var k = 0; k < n; k++)
            {
                var (a, b) = (cuts[k], cuts[k + 1]);
                var y0 = shape.Top + shape.Height * a;
                var y1 = shape.Top + shape.Height * b;
                var (l, r) = shape.Sides((y0 + y1) / 2);
                strips.Add((a, b, new Rect(OnScreen(l, y0, edge), OnScreen(r, y1, edge))));
            }
            opacity = shape.Fade;
        }

        var area = effect.SourceArea;
        for (var i = 0; i < effect.Thumbs.Count; i++)
        {
            var props = new DWM_THUMBNAIL_PROPERTIES { dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY };
            if (i >= strips.Count || opacity <= 0.003 || strips[i].Dest.Width < 0.5 || strips[i].Dest.Height < 0.5)
            {
                props.dwFlags = DWM_TNP_VISIBLE;
                props.fVisible = false;
                DwmUpdateThumbnailProperties(effect.Thumbs[i], ref props);
                continue;
            }
            var (a, b, dest) = strips[i];
            // DWM draws each stretched thumbnail with a soft edge: every strip but the last runs 1 px into the next
            // one, so no hairline of desktop shows between them.
            var seam = b < 1 ? 1 : 0;
            var d = new RECT
            {
                Left = (int)Math.Round(dest.Left - bounds.X),
                Top = (int)Math.Round(dest.Top - bounds.Y),
                Right = (int)Math.Round(dest.Right - bounds.X),
                Bottom = (int)Math.Round(dest.Bottom - bounds.Y),
            };
            RECT s;
            switch (edge)
            {
                case DockEdge.Left: // columns from the right (the side farthest from the dock)
                    s = new RECT { Left = area.X + (int)Math.Round((1 - b) * area.Width) - seam, Top = area.Y, Right = area.X + (int)Math.Round((1 - a) * area.Width), Bottom = area.Y + area.Height };
                    s.Left = Math.Max(area.X, s.Left);
                    d.Left -= seam;
                    break;
                case DockEdge.Right:
                    s = new RECT { Left = area.X + (int)Math.Round(a * area.Width), Top = area.Y, Right = Math.Min(area.X + area.Width, area.X + (int)Math.Round(b * area.Width) + seam), Bottom = area.Y + area.Height };
                    d.Right += seam;
                    break;
                default:
                    s = new RECT { Left = area.X, Top = area.Y + (int)Math.Round(a * area.Height), Right = area.X + area.Width, Bottom = Math.Min(area.Y + area.Height, area.Y + (int)Math.Round(b * area.Height) + seam) };
                    d.Bottom += seam;
                    break;
            }
            props.rcDestination = d;
            props.rcSource = s;
            props.opacity = (byte)Math.Round(255 * Clamp(opacity));
            props.fVisible = true;
            props.fSourceClientAreaOnly = false;
            DwmUpdateThumbnailProperties(effect.Thumbs[i], ref props);
        }
    }

    /// <summary>
    /// Where to cut n strips (n + 1 fractions from 0 to 1): an even share each, plus more where the width changes
    /// fastest (the waist). pinchAt(a) is how far in the sides are at fraction a (0 = window width).
    /// </summary>
    private static double[] StripBounds(int n, Func<double, double> pinchAt)
    {
        const int Grid = 256;
        var cum = new double[Grid + 1];
        var prev = pinchAt(0);
        for (var j = 1; j <= Grid; j++)
        {
            var next = pinchAt((double)j / Grid);
            cum[j] = cum[j - 1] + 1.0 / Grid + 2 * Math.Abs(next - prev);
            prev = next;
        }
        var total = cum[Grid];
        var cuts = new double[n + 1];
        var g = 0;
        for (var k = 0; k <= n; k++)
        {
            var target = total * k / n;
            while (g < Grid - 1 && cum[g + 1] < target) g++;
            var f = Clamp((target - cum[g]) / Math.Max(1e-9, cum[g + 1] - cum[g]));
            cuts[k] = (g + f) / Grid;
        }
        cuts[0] = 0;
        cuts[n] = 1;
        return cuts;
    }

    private static double Clamp(double v) => Math.Max(0, Math.Min(1, v));
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double SmootherStep(double x) => x * x * x * (x * (6 * x - 15) + 10);
    private static double Ease(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>CSS cubic-bezier(x1, y1, x2, y2) at x, solved by halving.</summary>
    private static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0 || x >= 1) return Clamp(x);
        static double At(double t, double a, double b)
        {
            var u = 1 - t;
            return 3 * u * u * t * a + 3 * u * t * t * b + t * t * t;
        }
        double lo = 0, hi = 1;
        for (var i = 0; i < 24; i++)
        {
            var mid = (lo + hi) / 2;
            if (At(mid, x1, x2) < x) lo = mid; else hi = mid;
        }
        return At((lo + hi) / 2, y1, y2);
    }

    /// <summary>The see-through window the effect is drawn on: the whole desktop, made once, hidden when idle.</summary>
    private sealed class Overlay : Window
    {
        private readonly Surface _surface = new();
        private readonly System.Windows.Controls.Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = false };
        private readonly System.Windows.Media.Media3D.OrthographicCamera _camera = new()
        {
            LookDirection = new System.Windows.Media.Media3D.Vector3D(0, 0, -1),
            UpDirection = new System.Windows.Media.Media3D.Vector3D(0, 1, 0),
            NearPlaneDistance = 1,
            FarPlaneDistance = 1000,
        };
        /// <summary>The genie meshes, lit flat so the picture keeps its colors.</summary>
        public System.Windows.Media.Media3D.Model3DGroup Models { get; } = new();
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
            Models.Children.Add(new System.Windows.Media.Media3D.AmbientLight(Colors.White));
            _viewport.Camera = _camera;
            _viewport.Children.Add(new System.Windows.Media.Media3D.ModelVisual3D { Content = Models });
            RenderOptions.SetBitmapScalingMode(_viewport, BitmapScalingMode.HighQuality);
            RenderOptions.SetEdgeMode(_viewport, EdgeMode.Unspecified); // smoothed edges
            var layers = new System.Windows.Controls.Grid();
            layers.Children.Add(_surface);
            layers.Children.Add(_viewport);
            Content = layers;
            Title = "CleanDock genie";
            RenderOptions.SetBitmapScalingMode(_surface, BitmapScalingMode.HighQuality);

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
        public Int32Rect Bounds => _bounds;
        public IntPtr Handle => _hwnd;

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

        public void InvalidateDrawing()
        {
            // The meshes are in DIPs from the overlay's top left, y pointing up in 3D.
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var width = _bounds.Width / scale;
            var height = _bounds.Height / scale;
            _camera.Width = width;
            _camera.Position = new System.Windows.Media.Media3D.Point3D(width / 2, -height / 2, 10);
            foreach (var effect in Effects) UpdateMesh(effect, this, scale);
            _surface.InvalidateVisual();
        }

        private sealed class Surface : FrameworkElement
        {
            protected override void OnRender(DrawingContext dc)
            {
                if (_overlay is not { } window) return;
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
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_RECTSOURCE = 0x2, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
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
    private static extern bool IsWindowVisible(IntPtr hWnd);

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
