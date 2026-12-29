using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CleanDock;

/// <summary>
/// Keeps the desktop icons where the user put them. When the work area changes (the Windows taskbar hidden or
/// back, the menu bar reserving its strip, a screen changing), File Explorer pushes the icons that no longer fit
/// and never puts them back. CleanDock notes where every icon is while nothing changes, and once the work area
/// has settled it moves back the ones that were pushed. The positions are kept in desktop-layout.json, so the
/// icons the taskbar pushed when CleanDock quit go back at its next start.
/// </summary>
internal static class DesktopLayout
{
    private static string FilePath => Path.Combine(Path.GetDirectoryName(DockConfig.FilePath)!, "desktop-layout.json");

    private static Timer? _timer;
    private static Dictionary<string, Spot>? _saved; // where the icons were, by name (and number, for repeated names)
    private static string _area = "";                // the work area those positions were noted under
    private static DateTime _areaChanged;
    private static bool _restorePending;
    private static volatile bool _stopped;
    private static int _busy;

    private record struct Spot(int X, int Y);

    private sealed class Saved
    {
        public string Area { get; set; } = "";
        public Dictionary<string, int[]> Icons { get; set; } = [];
    }

    /// <summary>Starts or stops keeping the icons in place.</summary>
    public static void Enable(bool on)
    {
        if (DesktopStacks.FoldersForTests is not null) on = false; // a test: the real desktop stays as it is
        if (on == (_timer is not null)) return;
        if (!on)
        {
            _timer?.Dispose();
            _timer = null;
            return;
        }
        _stopped = false;
        _saved = Load();
        _restorePending = _saved is not null; // what the taskbar pushed when CleanDock last quit goes back
        _area = "";
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
    }

    /// <summary>No more noting (CleanDock is quitting and the taskbar comes back: what it pushes isn't the user's layout).</summary>
    public static void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
        _timer = null;
    }

    private static void Tick()
    {
        if (_stopped || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var area = WorkAreas();
            if (area != _area)
            {
                // Something changed: wait until it has settled, then move back what was pushed.
                if (_area != "") _restorePending = _saved is not null;
                _area = area;
                _areaChanged = DateTime.UtcNow;
                return;
            }
            if (DateTime.UtcNow - _areaChanged < TimeSpan.FromSeconds(2.5)) return;

            var list = DesktopIcons.ListView();
            if (list == IntPtr.Zero) return;
            var now = Read(list);
            if (now is null || now.Count == 0) return;

            if (_restorePending && _saved is not null)
            {
                _restorePending = false;
                if (PutBack(list, now, _saved)) now = Read(list) ?? now;
            }

            if (_stopped) return;
            if (_saved is null || !Same(now, _saved))
            {
                _saved = now;
                Save(now, area);
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>
    /// Moves the icons that are somewhere else back to where they were. Only when few of them moved: if most
    /// did, the user sorted or rearranged the desktop on purpose, and that stays.
    /// </summary>
    private static bool PutBack(IntPtr list, Dictionary<string, Spot> now, Dictionary<string, Spot> saved)
    {
        if ((GetWindowLong(list, GWL_STYLE) & LVS_AUTOARRANGE) != 0) return false; // Windows places them itself
        var moved = now.Where(i => saved.TryGetValue(i.Key, out var was) && was != i.Value).Select(i => i.Key).ToList();
        if (moved.Count == 0) return false;
        var common = now.Keys.Count(saved.ContainsKey);
        if (moved.Count * 3 > common) return false;

        var screens = Screens.All();
        var taken = now.Values.ToHashSet();
        var index = Indexes(list);
        var any = false;
        foreach (var key in moved)
        {
            var was = saved[key];
            if (!Fits(list, was, screens)) continue; // that spot is now under the taskbar or the menu bar, or off the screens
            if (taken.Contains(was)) continue; // another icon is there now
            if (!index.TryGetValue(key, out var i)) continue;
            SendMessageTimeout(list, LVM_SETITEMPOSITION, (IntPtr)i, (IntPtr)((was.Y << 16) | (was.X & 0xFFFF)), SMTO_ABORTIFHUNG, 200, out _);
            taken.Remove(now[key]);
            taken.Add(was);
            any = true;
        }
        return any;
    }

    private static bool Same(Dictionary<string, Spot> a, Dictionary<string, Spot> b) =>
        a.Count == b.Count && a.All(i => b.TryGetValue(i.Key, out var s) && s == i.Value);

    /// <summary>The work area of every screen, as one string to compare.</summary>
    private static string WorkAreas() =>
        string.Join(";", Screens.All().Select(s => $"{s.Work.X},{s.Work.Y},{s.Work.Width},{s.Work.Height}"));

    /// <summary>Whether an icon at this spot of the list (its top-left corner) would be inside a work area, clear of the taskbar and the menu bar.</summary>
    private static bool Fits(IntPtr list, Spot spot, IReadOnlyList<ScreenInfo> screens)
    {
        var corner = new POINT { X = spot.X, Y = spot.Y };
        ClientToScreen(list, ref corner);
        bool Inside(int x, int y) => screens.Any(s => x >= s.Work.X && y >= s.Work.Y && x < s.Work.X + s.Work.Width && y < s.Work.Y + s.Work.Height);
        var scale = Screens.Scale;
        return Inside(corner.X, corner.Y) && Inside(corner.X + (int)(40 * scale), corner.Y + (int)(64 * scale));
    }

    // ---------------------------------------------------------------- Reading File Explorer's list

    /// <summary>Every icon's name and position, read from File Explorer's desktop list across processes.</summary>
    private static Dictionary<string, Spot>? Read(IntPtr list)
    {
        var result = new Dictionary<string, Spot>();
        WithRemote(list, (process, remote) =>
        {
            var count = (int)Send(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            if (count <= 0 || count > 2000) return;
            foreach (var (name, i) in Names(list, process, remote, count))
            {
                if (Send(list, LVM_GETITEMPOSITION, (IntPtr)i, remote + PointOffset) == IntPtr.Zero) continue;
                var point = new byte[8];
                if (!ReadProcessMemory(process, remote + PointOffset, point, (UIntPtr)8, out _)) continue;
                result[name] = new Spot(BitConverter.ToInt32(point, 0), BitConverter.ToInt32(point, 4));
            }
        });
        return result;
    }

    /// <summary>Each icon's index by its key, to move it.</summary>
    private static Dictionary<string, int> Indexes(IntPtr list)
    {
        var result = new Dictionary<string, int>();
        WithRemote(list, (process, remote) =>
        {
            var count = (int)Send(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            foreach (var (name, i) in Names(list, process, remote, count)) result[name] = i;
        });
        return result;
    }

    /// <summary>The icons' names, with "#2", "#3"… added to repeated ones (a file and a shortcut can share a name).</summary>
    private static IEnumerable<(string Name, int Index)> Names(IntPtr list, IntPtr process, IntPtr remote, int count)
    {
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < count; i++)
        {
            // LVITEMW (64-bit): iSubItem 0, pszText at 24 pointing to the text buffer, cchTextMax at 32.
            var item = new byte[ItemSize];
            BitConverter.GetBytes((long)(remote + TextOffset)).CopyTo(item, 24);
            BitConverter.GetBytes(TextChars).CopyTo(item, 32);
            if (!WriteProcessMemory(process, remote, item, (UIntPtr)item.Length, out _)) yield break;
            var length = (int)Send(list, LVM_GETITEMTEXTW, (IntPtr)i, remote);
            if (length <= 0) continue;
            var text = new byte[Math.Min(length, TextChars) * 2];
            if (!ReadProcessMemory(process, remote + TextOffset, text, (UIntPtr)text.Length, out _)) continue;
            var name = Encoding.Unicode.GetString(text);
            var n = seen[name] = seen.GetValueOrDefault(name) + 1;
            yield return (n == 1 ? name : $"{name}#{n}", i);
        }
    }

    private static void WithRemote(IntPtr list, Action<IntPtr, IntPtr> use)
    {
        GetWindowThreadProcessId(list, out var pid);
        var process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
        if (process == IntPtr.Zero) return;
        var remote = IntPtr.Zero;
        try
        {
            remote = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)RemoteSize, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote != IntPtr.Zero) use(process, remote);
        }
        finally
        {
            if (remote != IntPtr.Zero) VirtualFreeEx(process, remote, UIntPtr.Zero, MEM_RELEASE);
            CloseHandle(process);
        }
    }

    private static IntPtr Send(IntPtr list, int message, IntPtr w, IntPtr l) =>
        SendMessageTimeout(list, message, w, l, SMTO_ABORTIFHUNG, 200, out var result) == IntPtr.Zero ? IntPtr.Zero : result;

    // ---------------------------------------------------------------- The file

    private static Dictionary<string, Spot>? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath));
            return saved?.Icons.Where(i => i.Value.Length == 2).ToDictionary(i => i.Key, i => new Spot(i.Value[0], i.Value[1]));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Save(Dictionary<string, Spot> icons, string area)
    {
        try
        {
            var saved = new Saved { Area = area, Icons = icons.ToDictionary(i => i.Key, i => new[] { i.Value.X, i.Value.Y }) };
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(saved));
        }
        catch (Exception)
        {
        }
    }

    // ---------------------------------------------------------------- Win32

    private const int ItemSize = 88, PointOffset = 128, TextOffset = 256, TextChars = 512, RemoteSize = TextOffset + TextChars * 2;
    private const int LVM_GETITEMCOUNT = 0x1004, LVM_SETITEMPOSITION = 0x100F, LVM_GETITEMPOSITION = 0x1010, LVM_GETITEMTEXTW = 0x1073;
    private const int GWL_STYLE = -16, LVS_AUTOARRANGE = 0x0100;
    private const uint SMTO_ABORTIFHUNG = 0x2;
    private const uint PROCESS_VM_OPERATION = 0x0008, PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020;
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);
    [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr written);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr read);
}
