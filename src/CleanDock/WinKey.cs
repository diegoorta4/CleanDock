using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace CleanDock;

/// <summary>
/// Notices the Windows key pressed and released on its own (not as part of a shortcut like Win+E),
/// and stops the Start menu from opening for it.
/// </summary>
/// <remarks>
/// The Start menu opens when the Windows key goes up with no other key in between. So when that happens,
/// a harmless unassigned key (0xE8) is tapped just before the key goes up: Windows then sees a "shortcut"
/// and leaves the Start menu closed. Shortcuts with the Windows key keep working as usual.
/// </remarks>
internal static class WinKey
{
    private static IntPtr _hook;
    private static HookProc? _proc; // kept alive while the hook is installed
    private static bool _winDown;
    private static bool _usedInShortcut;

    /// <summary>Raised, on CleanDock's main thread, when the Windows key was tapped on its own.</summary>
    public static event Action? Tapped;

    public static bool IsInstalled => _hook != IntPtr.Zero;

    public static void Install()
    {
        if (IsInstalled) return;
        _proc = Hook;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
    }

    public static void Uninstall()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _winDown = false;
    }

    private static IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            var injected = (key.flags & LLKHF_INJECTED) != 0;
            var isWin = key.vkCode is VK_LWIN or VK_RWIN;
            var down = (int)message is WM_KEYDOWN or WM_SYSKEYDOWN;
            var up = (int)message is WM_KEYUP or WM_SYSKEYUP;

            if (!injected)
            {
                if (isWin && down && !_winDown)
                {
                    _winDown = true;
                    _usedInShortcut = false;
                }
                else if (!isWin && down && _winDown)
                {
                    _usedInShortcut = true;
                }
                else if (isWin && up && _winDown)
                {
                    _winDown = false;
                    if (!_usedInShortcut)
                    {
                        keybd_event(VK_UNASSIGNED, 0, 0, IntPtr.Zero);
                        keybd_event(VK_UNASSIGNED, 0, KEYEVENTF_KEYUP, IntPtr.Zero);
                        Application.Current.Dispatcher.BeginInvoke(() => Tapped?.Invoke());
                    }
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint VK_LWIN = 0x5B;
    private const uint VK_RWIN = 0x5C;
    private const byte VK_UNASSIGNED = 0xE8;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint LLKHF_INJECTED = 0x10;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr extraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extraInfo);
}
