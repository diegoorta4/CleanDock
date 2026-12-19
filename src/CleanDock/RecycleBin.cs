using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// The Recycle Bin, for the dock's Trash icon: whether it holds anything, open it, empty it, send files to it,
/// and Windows' own setting that shows it on the desktop.
/// </summary>
internal static class RecycleBin
{
    public const string Target = "shell:RecycleBinFolder";
    private const string DesktopIconKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
    private const string RecycleBinId = "{645FF040-5081-101B-9F08-00AA002F954E}";

    private static long _checkedAt;
    private static bool _full;

    /// <summary>Whether it holds anything (asked at most every 1.5 s: it looks at every drive).</summary>
    public static bool IsFull
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - _checkedAt < 1500) return _full;
            _checkedAt = now;
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0) _full = info.i64NumItems > 0;
            return _full;
        }
    }

    /// <summary>Asks again on the next look (after emptying it or sending something to it).</summary>
    public static void Recheck() => _checkedAt = 0;

    public static void Open() =>
        Process.Start(new ProcessStartInfo("explorer.exe", Target) { UseShellExecute = true });

    /// <summary>Empties it for good (the caller has already asked), with Windows' progress and sound.</summary>
    public static void Empty(Action done) => OnStaThread(() =>
    {
        SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION);
        Recheck();
        done();
    });

    /// <summary>
    /// Sends files and folders to it, like dropping them on the Recycle Bin. They can be taken back out.
    /// Windows still warns about anything too big for it, which would be deleted for good.
    /// </summary>
    public static void Send(string[] paths, Action done) => OnStaThread(() =>
    {
        var operation = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", paths) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING,
        };
        SHFileOperation(ref operation);
        Recheck();
        done();
    });

    // Windows' file dialogs and progress windows want a thread of their own, so the dock never waits on them.
    private static void OnStaThread(Action work)
    {
        var thread = new Thread(() =>
        {
            try { work(); }
            catch { /* nothing to undo: the bin stays as it was */ }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static readonly Dictionary<bool, System.Windows.Media.ImageSource?> Icons = [];

    /// <summary>Windows' own Recycle Bin icon, empty or full (the ones set for the desktop), big.</summary>
    public static System.Windows.Media.ImageSource? Icon(bool full)
    {
        if (Icons.TryGetValue(full, out var cached)) return cached;
        var name = full ? "full" : "empty";
        var spec = Registry.GetValue($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\{RecycleBinId}\DefaultIcon", name, null) as string
                   ?? Registry.GetValue($@"HKEY_CLASSES_ROOT\CLSID\{RecycleBinId}\DefaultIcon", name, null) as string
                   ?? (full ? @"%SystemRoot%\System32\imageres.dll,-54" : @"%SystemRoot%\System32\imageres.dll,-55");
        System.Windows.Media.ImageSource? image = null;
        try
        {
            var comma = spec.LastIndexOf(',');
            var file = Environment.ExpandEnvironmentVariables(comma > 0 ? spec[..comma] : spec).Trim('"');
            var index = comma > 0 && int.TryParse(spec[(comma + 1)..], out var i) ? i : 0;
            var icons = new IntPtr[1];
            if (PrivateExtractIcons(file, index, 256, 256, icons, null, 1, 0) > 0 && icons[0] != IntPtr.Zero)
            {
                var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icons[0], System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                DestroyIcon(icons[0]);
                image = bitmap;
            }
        }
        catch { /* falls back to the shell's picture of the bin */ }
        return Icons[full] = image ?? Shell.GetIcon(Target);
    }

    // ---------------------------------------------------------------- On the desktop

    /// <summary>Windows' own setting (Personalization › Themes › Desktop icon settings): it stays after CleanDock closes.</summary>
    public static bool HiddenFromDesktop
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopIconKey);
            return key?.GetValue(RecycleBinId) is int value && value == 1;
        }
    }

    public static void HideFromDesktop(bool hide)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(DesktopIconKey))
            key.SetValue(RecycleBinId, hide ? 1 : 0, RegistryValueKind.DWord);
        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero); // the desktop redraws its icons
    }

    // ---------------------------------------------------------------- Windows

    private const uint SHERB_NOCONFIRMATION = 0x1;
    private const uint FO_DELETE = 0x3;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0;

    // 64-bit Windows lays these out with natural alignment (24 bytes here).
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
