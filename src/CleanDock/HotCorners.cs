using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>What each corner of the screen does when the pointer is pushed into it (Mac "hot corners").</summary>
public sealed class HotCornerSettings
{
    public string TopLeft { get; set; } = "none";
    public string TopRight { get; set; } = "none";
    public string BottomLeft { get; set; } = "none";
    public string BottomRight { get; set; } = "none";

    internal bool Any => new[] { TopLeft, TopRight, BottomLeft, BottomRight }.Any(a => a != "none");

    internal string For(string corner) => corner switch
    {
        "topLeft" => TopLeft,
        "topRight" => TopRight,
        "bottomLeft" => BottomLeft,
        _ => BottomRight,
    };

    internal void Set(string corner, string action)
    {
        switch (corner)
        {
            case "topLeft": TopLeft = action; break;
            case "topRight": TopRight = action; break;
            case "bottomLeft": BottomLeft = action; break;
            default: BottomRight = action; break;
        }
    }

    /// <summary>Unknown values (a hand-edited file) do nothing.</summary>
    internal void Clean()
    {
        foreach (var corner in Corners)
            if (!Actions.Contains(For(corner))) Set(corner, "none");
    }

    internal static readonly string[] Corners = ["topLeft", "topRight", "bottomLeft", "bottomRight"];

    internal static readonly string[] Actions = ["none", "missionControl", "desktop", "launchpad", "spotlight", "notifications", "quickNote", "displaySleep", "lock"];

    internal static string ActionName(string action) => action switch
    {
        "missionControl" => "Mission Control",
        "desktop" => Lang.T("Escritorio", "Desktop"),
        "launchpad" => "Launchpad",
        "spotlight" => "Spotlight",
        "notifications" => Lang.T("Notificaciones", "Notifications"),
        "quickNote" => Lang.T("Nota rápida", "Quick Note"),
        "displaySleep" => Lang.T("Apagar la pantalla", "Put Display to Sleep"),
        "lock" => Lang.T("Bloquear pantalla", "Lock Screen"),
        _ => "—",
    };
}

/// <summary>
/// Watches the pointer and, when it's pushed into a corner of a screen (one with no other screen beyond it)
/// and held there a moment, does that corner's action, once, until it leaves.
/// Not while a mouse button is held (dragging a window into a corner) nor over a full-screen game or video.
/// </summary>
internal static class HotCorners
{
    private const int Reach = 2;        // pixels from the very corner that still count
    private const int HoldMs = 120;     // a pointer just passing through doesn't fire it

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
    private static Func<HotCornerSettings>? _settings;
    private static Action<string>? _run;
    private static string? _corner;     // the corner the pointer is in, if any
    private static long _since;
    private static bool _fired;

    /// <summary>Starts (or stops, when every corner does nothing) watching the pointer.</summary>
    public static void Apply(Func<HotCornerSettings> settings, Action<string> run)
    {
        _settings = settings;
        _run = run;
        if (settings().Any)
        {
            if (!Timer.IsEnabled)
            {
                Timer.Tick -= Tick;
                Timer.Tick += Tick;
                Timer.Start();
            }
        }
        else
        {
            Timer.Stop();
            _corner = null;
        }
    }

    private static void Tick(object? sender, EventArgs e)
    {
        if (_settings is null || _run is null || !GetCursorPos(out var p)) return;
        var corner = CornerAt(p.X, p.Y);
        if (corner != _corner)
        {
            _corner = corner;
            _since = Environment.TickCount64;
            _fired = false;
            return;
        }
        if (corner is null || _fired || Environment.TickCount64 - _since < HoldMs) return;
        _fired = true;
        if (ButtonDown()) return; // a window dragged into the corner: not this time
        if (Screenshot.IsBusy) return; // choosing a screenshot: the corners are part of the picture
        var action = _settings().For(corner);
        if (action == "none" || CoveredByFullScreen(p)) return;
        _run(action);
    }

    /// <summary>Which corner the point is in, counting only corners with no screen beyond them.</summary>
    private static string? CornerAt(int x, int y)
    {
        var screens = Screens.All();
        var screen = screens.FirstOrDefault(s => s.Contains(x, y));
        if (screen is null) return null;
        var b = screen.Bounds;
        var left = x <= b.X + Reach - 1;
        var right = x >= b.X + b.Width - Reach;
        var top = y <= b.Y + Reach - 1;
        var bottom = y >= b.Y + b.Height - Reach;
        if (!(left || right) || !(top || bottom)) return null;

        // With two screens side by side, the inner corners are where the pointer crosses over: not hot.
        var outX = left ? b.X - 1 : b.X + b.Width;
        var outY = top ? b.Y - 1 : b.Y + b.Height;
        if (screens.Any(s => s.Contains(outX, y) || s.Contains(x, outY) || s.Contains(outX, outY))) return null;
        return (top ? "top" : "bottom") + (left ? "Left" : "Right");
    }

    private static bool ButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    /// <summary>A game or video filling the screen keeps its corners (a shooter's pointer lands there all the time).</summary>
    private static bool CoveredByFullScreen(POINT p)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || AppWindows.IsDesktop(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return false; // CleanDock's own (Mission Control, the Launchpad): the corner closes them again
        if (!GetWindowRect(hwnd, out var r)) return false;
        var b = Screens.FromPixel(p.X, p.Y).Bounds;
        return r.Left <= b.X && r.Top <= b.Y && r.Right >= b.X + b.Width && r.Bottom >= b.Y + b.Height;
    }

    // ---------------------------------------------------------------- Actions of their own

    /// <summary>Every window out of the way (Windows + D), and back again the next time.</summary>
    public static void ShowDesktop() => PressKeys(VK_LWIN, (byte)'D');

    public static void ShowNotifications() => PressKeys(VK_LWIN, (byte)'N');

    /// <summary>The screens go dark (moving the mouse or a key wakes them).</summary>
    public static void SleepDisplays() =>
        // A moment first: the pointer still moving as it arrives would wake them at once.
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(500);
            PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2)); // WM_SYSCOMMAND, SC_MONITORPOWER, off
        });

    public static void Lock() => LockWorkStation();

    private static void PressKeys(byte modifier, byte key)
    {
        keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(modifier, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private const byte VK_LWIN = 0x5B;
    private const uint KEYEVENTF_KEYUP = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);
}
