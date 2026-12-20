using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace CleanDock;

/// <summary>
/// A Mac-style menu for a right-click on the desktop's empty space: New Folder, Change Wallpaper, Use Stacks
/// and how to group them, and "Show more options" for Windows' own menu. Windows 11's own right-click menu
/// doesn't let apps add to it, so CleanDock takes the right-click on empty desktop (not on an icon) and shows
/// this one instead. While stacks are on, the desktop is CleanDock's own and the click comes straight here.
/// </summary>
internal static class DesktopMenu
{
    private static Func<DockConfig>? _config;
    private static Thread? _thread;
    private static uint _threadId;
    private static IntPtr _hook;
    private static HookProc? _proc;
    private static volatile bool _enabled;
    private static volatile bool _hideOnClick;
    private static bool _leftOnDesktop;
    private static POINT _leftAt;
    private static uint _leftTime;
    private static bool _swallowUp;

    public static void Init(Func<DockConfig> config) => _config = config;

    /// <summary>Takes the right-click on File Explorer's desktop (and watches its left clicks, to hide it), or gives them back.</summary>
    public static void Enable(bool on, bool hideOnClick)
    {
        _enabled = on;
        _hideOnClick = hideOnClick;
        if ((on || hideOnClick) && _thread is null)
        {
            // The hook lives on a thread of its own: asking File Explorer what's under the pointer must never slow the mouse.
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                _proc = Hook;
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            }) { IsBackground = true, Name = "Desktop right-click" };
            _thread.Start();
        }
    }

    private static IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && _hideOnClick && (int)message is WM_LBUTTONDOWN or WM_LBUTTONUP)
        {
            // Left clicks go on to File Explorer as always; one that lands on empty desktop and doesn't move
            // (not the start of a selection box) hides or shows what's on it.
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data);
            if ((info.flags & LLMHF_INJECTED) == 0)
            {
                if ((int)message == WM_LBUTTONDOWN)
                {
                    _leftOnDesktop = (GetAsyncKeyState(VK_SHIFT) & 0x8000) == 0 && (GetAsyncKeyState(VK_CONTROL) & 0x8000) == 0 && IsEmptyDesktop(info.pt);
                    _leftAt = info.pt;
                    _leftTime = info.time;
                }
                else if (_leftOnDesktop)
                {
                    _leftOnDesktop = false;
                    if (Math.Abs(info.pt.X - _leftAt.X) <= 4 && Math.Abs(info.pt.Y - _leftAt.Y) <= 4 && info.time - _leftTime < 600)
                        Application.Current?.Dispatcher.BeginInvoke(DesktopHide.ClickedEmpty);
                }
            }
        }
        if (code >= 0 && _enabled && (int)message is WM_RBUTTONDOWN or WM_RBUTTONUP)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data);
            if ((info.flags & LLMHF_INJECTED) == 0)
            {
                if ((int)message == WM_RBUTTONDOWN)
                {
                    _swallowUp = IsEmptyDesktop(info.pt);
                    if (_swallowUp) return (IntPtr)1;
                }
                else if (_swallowUp)
                {
                    _swallowUp = false;
                    var (x, y) = (info.pt.X, info.pt.Y);
                    Application.Current?.Dispatcher.BeginInvoke(() => Show(x, y));
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    /// <summary>Whether a point is on the desktop itself, not on one of its icons.</summary>
    private static bool IsEmptyDesktop(POINT pt)
    {
        var under = WindowFromPoint(pt);
        var name = ClassOf(under);
        if (name is "Progman" or "WorkerW" or "SHELLDLL_DefView") return GetParentChain(under);
        if (name != "SysListView32" || ClassOf(GetParent(under)) != "SHELLDLL_DefView" || !GetParentChain(GetParent(under))) return false;
        return HitTest(under, pt) < 0;
    }

    /// <summary>Whether a window is (inside) the desktop window, not a folder window's own list.</summary>
    private static bool GetParentChain(IntPtr hwnd)
    {
        for (var w = hwnd; w != IntPtr.Zero; w = GetParent(w))
            if (ClassOf(w) is "Progman" or "WorkerW") return true;
        return false;
    }

    /// <summary>The icon under a point in File Explorer's desktop list, asked across processes (-1: none).</summary>
    private static int HitTest(IntPtr list, POINT pt)
    {
        GetWindowThreadProcessId(list, out var pid);
        var process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
        if (process == IntPtr.Zero) return 0; // can't tell: leave the click to Windows
        var remote = IntPtr.Zero;
        try
        {
            remote = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)64, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote == IntPtr.Zero) return 0;
            var client = pt;
            ScreenToClient(list, ref client);
            var buffer = new byte[24];
            BitConverter.GetBytes(client.X).CopyTo(buffer, 0);
            BitConverter.GetBytes(client.Y).CopyTo(buffer, 4);
            if (!WriteProcessMemory(process, remote, buffer, (UIntPtr)buffer.Length, out _)) return 0;
            if (SendMessageTimeout(list, LVM_HITTEST, IntPtr.Zero, remote, SMTO_ABORTIFHUNG, 150, out var result) == IntPtr.Zero) return 0;
            return (int)(long)result;
        }
        finally
        {
            if (remote != IntPtr.Zero) VirtualFreeEx(process, remote, UIntPtr.Zero, MEM_RELEASE);
            CloseHandle(process);
        }
    }

    // ---------------------------------------------------------------- The menu

    /// <summary>Shows the desktop menu at a point in pixels.</summary>
    public static void Show(int x, int y)
    {
        if (_config is null) return;
        var config = _config();
        var scale = Screens.Scale;
        var entries = new List<MenuEntry>
        {
            new(Lang.T("Nueva carpeta", "New Folder"), NewFolder),
            new(Lang.T("Cambiar fondo de escritorio…", "Change Wallpaper…"), () =>
                Process.Start(new ProcessStartInfo("ms-settings:personalization-background") { UseShellExecute = true })),
            new(Lang.T("Editar widgets…", "Edit Widgets…"), DesktopWidgets.OpenGallery),
            MenuEntry.Separator(),
            new(DesktopHide.IsHidden ? Lang.T("Mostrar el escritorio", "Show Desktop Items") : Lang.T("Ocultar el escritorio", "Hide Desktop Items"), DesktopHide.Toggle),
            new(Lang.T("Apilar", "Use Stacks"), () => DesktopStacks.Change(c => c.DesktopStacks = !c.DesktopStacks)) { IsChecked = config.DesktopStacks },
        };
        if (config.DesktopStacks) entries.Add(GroupByEntry());
        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry(Lang.T("Mostrar más opciones", "Show more options"), () => ShellMenu.ForDesktop(x, y)));
        DockMenu.Show(entries, new Rect(x / scale, y / scale, 0, 0), below: true, alignLeft: true);
    }

    /// <summary>"Group Stacks By ›": kind, date modified or date created.</summary>
    public static MenuEntry GroupByEntry()
    {
        var current = _config?.Invoke().DesktopStacksGroupBy ?? "kind";
        MenuEntry Choice(string text, string value) =>
            new(text, () => DesktopStacks.Change(c => c.DesktopStacksGroupBy = value)) { IsChecked = current == value };
        return new MenuEntry(Lang.T("Agrupar por", "Group Stacks By"))
        {
            Children =
            [
                Choice(Lang.T("Clase", "Kind"), "kind"),
                Choice(Lang.T("Fecha de modificación", "Date Modified"), "modified"),
                Choice(Lang.T("Fecha de creación", "Date Created"), "added"),
            ],
        };
    }

    /// <summary>A new folder on the desktop, named like Windows names them; with stacks on, its name is ready to type.</summary>
    private static void NewFolder()
    {
        var desktop = DesktopStacks.UserDesktop;
        var name = Lang.T("Nueva carpeta", "New folder");
        var path = Path.Combine(desktop, name);
        for (var n = 2; Directory.Exists(path) || File.Exists(path); n++) path = Path.Combine(desktop, $"{name} ({n})");
        try { Directory.CreateDirectory(path); }
        catch (Exception) { return; }
        if (DesktopStacks.IsOn) DesktopStacks.RenameWhenShown(path);
    }

    private static string ClassOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    // ---------------------------------------------------------------- Windows

    private const int WH_MOUSE_LL = 14;
    private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11;
    private const uint LLMHF_INJECTED = 0x01;
    private const int LVM_HITTEST = 0x1012;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint PROCESS_VM_OPERATION = 0x0008, PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020;
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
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

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);
    [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr written);
}
