using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// Shake the mouse to find it, like the Mac: a hard shake back and forth makes the pointer itself (the user's own,
/// whatever shape it has) grow for a moment, and it goes back to its size as soon as the shaking stops.
/// The bigger pointer is Windows' own cursor loaded at a larger size and put in place with SetSystemCursor;
/// Windows' cursor settings are reloaded afterwards (also on exit, on a crash and by the watchdog).
/// Not while a button is held (Windows shakes windows that way), nor while a game hides or traps the pointer.
/// </summary>
internal static class ShakeToFind
{
    private const double MaxGrow = 4;        // up to four times its size (Windows' cursors go up to 256 px)
    private const int WindowMs = 700;        // how far back a shake is looked for
    private const int Reversals = 7;         // turns back within that time
    private const double MinStretch = 90;    // DIPs one way before a turn counts
    private const double MinPath = 2100;     // DIPs travelled within that time
    private const int HoldMs = 120;          // after the last turn, still "shaking" for this long

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(15) };
    private static readonly Queue<(long T, double D)> Samples = new();
    private static readonly Axis X = new(), Y = new();
    private static readonly Dictionary<(uint Id, int Size), IntPtr> Loaded = [];
    private static double _grow = 1;          // how much bigger it is now
    private static long _lastShake = -100_000;
    private static long _lastTick;
    private static long _lastMove = -100_000;
    private static POINT _last;
    private static bool _hooked, _hasLast, _enlarged;
    private static uint _id;                  // which of Windows' cursors is being enlarged
    private static int _base, _shownSize;

    private static string NotePath => Path.Combine(Path.GetDirectoryName(DockConfig.FilePath)!, "cursor-enlarged.txt");

    public static void Enable(bool on)
    {
        if (!_hooked)
        {
            _hooked = true;
            Timer.Tick += (_, _) => Tick();
        }
        if (on) Timer.Start();
        else
        {
            Timer.Stop();
            Reset();
            _grow = 1;
            RestoreCursors();
        }
    }

    private static void Reset()
    {
        Samples.Clear();
        X.Clear();
        Y.Clear();
        _hasLast = false;
        _lastShake = -100_000;
    }

    private static void Tick()
    {
        var now = Environment.TickCount64;
        var dt = _lastTick == 0 ? 15 : Math.Clamp(now - _lastTick, 1, 100);
        _lastTick = now;

        if (!GetCursorPos(out var p) || ButtonDown() || PointerHiddenOrTrapped())
            Reset();
        else
        {
            if (_hasLast)
            {
                var scale = Screens.Scale;
                double dx = (p.X - _last.X) / scale, dy = (p.Y - _last.Y) / scale;
                if (dx * dx + dy * dy >= 4) _lastMove = now;
                if (dx != 0 || dy != 0)
                {
                    Samples.Enqueue((now, Math.Sqrt(dx * dx + dy * dy)));
                    X.Add(dx, now);
                    Y.Add(dy, now);
                }
            }
            _last = p;
            _hasLast = true;
            while (Samples.Count > 0 && now - Samples.Peek().T > WindowMs) Samples.Dequeue();
            if (Samples.Sum(s => s.D) >= MinPath && Math.Max(X.Turns(now), Y.Turns(now)) >= Reversals) _lastShake = now;
        }

        // Only while it's still moving: the moment it stops, it shrinks (the shake just before doesn't count).
        var shaking = now - _lastShake < HoldMs && now - _lastMove < 70;
        if (!shaking && !_enlarged) return;
        var target = shaking ? MaxGrow : 1;
        var tau = target > _grow ? 60.0 : 70.0; // grows fast and goes back fast once the shaking stops
        _grow += (target - _grow) * (1 - Math.Exp(-dt / tau));
        if (!shaking && _grow < 1.08)
        {
            _grow = 1;
            RestoreCursors();
            return;
        }
        Show();
    }

    /// <summary>Puts the pointer in place at the current size (in steps of 8 px, loaded once each).</summary>
    private static void Show()
    {
        if (!_enlarged)
        {
            // Which cursor is showing (arrow, text, hand…) and its size now, so that one is the one that grows.
            var info = new CURSORINFO { Size = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref info) || WhichCursor(info.Cursor) is not { } id) return;
            _id = id;
            _base = CursorSize(info.Cursor);
            _shownSize = 0;
            _enlarged = true;
            try { File.WriteAllText(NotePath, "The pointer is enlarged; reload Windows' cursors if CleanDock stops."); }
            catch (Exception) { }
        }
        var size = Math.Min(256, (int)Math.Round(_base * _grow / 8) * 8);
        if (size == _shownSize || size <= _base) return;
        if (!Loaded.TryGetValue((_id, size), out var cursor))
        {
            cursor = Load(_id, size);
            if (cursor == IntPtr.Zero) return;
            Loaded[(_id, size)] = cursor;
        }
        var copy = CopyIcon(cursor); // Windows takes the one it's given
        if (copy != IntPtr.Zero && SetSystemCursor(copy, _id)) _shownSize = size;
    }

    /// <summary>Windows' cursors back as the user set them (their scheme and size).</summary>
    public static void RestoreCursors()
    {
        if (!_enlarged && !File.Exists(NotePath)) return;
        _enlarged = false;
        _shownSize = 0;
        SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);
        try { File.Delete(NotePath); }
        catch (Exception) { }
    }

    /// <summary>For the watchdog: CleanDock stopped with the pointer still big.</summary>
    public static void RestoreAfterCrash()
    {
        if (!File.Exists(NotePath)) return;
        SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);
        try { File.Delete(NotePath); }
        catch (Exception) { }
    }


    private static readonly (uint Id, string Name)[] Cursors =
    [
        (32512, "Arrow"), (32513, "IBeam"), (32514, "Wait"), (32515, "Crosshair"), (32516, "UpArrow"),
        (32642, "SizeNWSE"), (32643, "SizeNESW"), (32644, "SizeWE"), (32645, "SizeNS"), (32646, "SizeAll"),
        (32648, "No"), (32649, "Hand"), (32650, "AppStarting"), (32651, "Help"),
    ];

    /// <summary>Which of Windows' standard cursors this is; an app's own cursor isn't enlarged, the arrow is used.</summary>
    private static uint? WhichCursor(IntPtr cursor)
    {
        foreach (var (id, _) in Cursors)
            if (LoadCursor(IntPtr.Zero, new IntPtr(id)) == cursor) return id;
        return 32512;
    }

    /// <summary>The cursor from the user's scheme (their file, or Windows' own) at a size.</summary>
    private static IntPtr Load(uint id, int size)
    {
        var name = Cursors.First(c => c.Id == id).Name;
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Cursors", name, null) is string file && file.Length > 0)
        {
            var path = Environment.ExpandEnvironmentVariables(file);
            if (File.Exists(path))
            {
                var fromFile = LoadImage(IntPtr.Zero, path, IMAGE_CURSOR, size, size, LR_LOADFROMFILE);
                if (fromFile != IntPtr.Zero) return fromFile;
            }
        }
        // Windows' own (the scheme leaves it empty, as for the text cursor): from its resource at the best size, or stretched.
        var system = LoadCursor(IntPtr.Zero, new IntPtr(id));
        if (system == IntPtr.Zero) return IntPtr.Zero;
        var copy = CopyImage(system, IMAGE_CURSOR, size, size, LR_COPYFROMRESOURCE);
        return copy != IntPtr.Zero ? copy : CopyImage(system, IMAGE_CURSOR, size, size, 0);
    }

    private static int CursorSize(IntPtr cursor)
    {
        var fallback = GetSystemMetrics(SM_CXCURSOR);
        if (!GetIconInfo(cursor, out var info)) return fallback;
        try
        {
            var bitmap = info.Color != IntPtr.Zero ? info.Color : info.Mask;
            return GetObject(bitmap, Marshal.SizeOf<BITMAP>(), out var b) != 0 && b.Width > 0 ? b.Width : fallback;
        }
        finally
        {
            if (info.Color != IntPtr.Zero) DeleteObject(info.Color);
            if (info.Mask != IntPtr.Zero) DeleteObject(info.Mask);
        }
    }

    /// <summary>Turns back on one axis: a move one way of at least <see cref="MinStretch"/>, then the other way.</summary>
    private sealed class Axis
    {
        private readonly Queue<long> _turns = new();
        private int _dir;
        private double _run;

        public void Clear()
        {
            _turns.Clear();
            _dir = 0;
            _run = 0;
        }

        public void Add(double d, long now)
        {
            if (d == 0) return;
            var dir = Math.Sign(d);
            if (dir == _dir) { _run += Math.Abs(d); return; }
            if (_dir != 0 && _run >= MinStretch) _turns.Enqueue(now);
            _dir = dir;
            _run = Math.Abs(d);
        }

        public int Turns(long now)
        {
            while (_turns.Count > 0 && now - _turns.Peek() > WindowMs) _turns.Dequeue();
            return _turns.Count;
        }
    }

    private static bool ButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    /// <summary>A game hides the pointer or keeps it inside its window: its quick moves are aiming, not looking for it.</summary>
    private static bool PointerHiddenOrTrapped()
    {
        var info = new CURSORINFO { Size = Marshal.SizeOf<CURSORINFO>() };
        if (GetCursorInfo(ref info) && (info.Flags & CURSOR_SHOWING) == 0) return true;
        if (GetClipCursor(out var clip))
        {
            var w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            var h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (clip.Right - clip.Left < w || clip.Bottom - clip.Top < h) return true;
        }
        return false;
    }

    private const int CURSOR_SHOWING = 1;
    private const int SM_CXCURSOR = 13, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint IMAGE_CURSOR = 2, LR_LOADFROMFILE = 0x10, LR_COPYFROMRESOURCE = 0x4000, SPI_SETCURSORS = 0x57;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int Size;
        public int Flags;
        public IntPtr Cursor;
        public POINT Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool IsIcon;
        public int HotspotX, HotspotY;
        public IntPtr Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out RECT rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW")] private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "LoadImageW")] private static extern IntPtr LoadImage(IntPtr instance, IntPtr name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CopyImage(IntPtr image, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr obj, int size, out BITMAP bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, IntPtr data, uint winIni);
}
