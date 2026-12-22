using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanDock;

/// <summary>
/// A low-level keyboard or mouse hook on a thread of its own.
/// </summary>
/// <remarks>
/// Every key press or mouse move on the PC waits for a low-level hook to answer. On CleanDock's interface thread
/// that wait grew whenever the interface was busy (building the Launchpad the first time, a garbage collection),
/// keys lagged everywhere, and Windows skips, and after a few slow answers silently removes, a hook that takes too
/// long: the Windows key then opened Start instead of the Launchpad. Here the hook answers at once, always.
/// </remarks>
internal sealed class LowLevelHook
{
    public const int Keyboard = 13; // WH_KEYBOARD_LL
    public const int Mouse = 14;    // WH_MOUSE_LL

    public delegate IntPtr Callback(int code, IntPtr message, IntPtr data);

    private readonly Callback _callback; // kept alive while the hook is installed
    private uint _threadId;

    private LowLevelHook(Callback callback) => _callback = callback;

    /// <summary>Installs the hook on a new thread and returns once it is in place (or failed).</summary>
    public static LowLevelHook Start(int type, Callback callback, string name)
    {
        var hook = new LowLevelHook(callback);
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            hook._threadId = GetCurrentThreadId();
            var handle = SetWindowsHookEx(type, hook._callback, GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
            // A message queue must exist before Stop can post to it.
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            ready.Set();
            if (handle == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            UnhookWindowsHookEx(handle);
        }) { IsBackground = true, Name = name };
        thread.Start();
        ready.Wait(2000);
        return hook;
    }

    /// <summary>Takes the hook away and ends its thread.</summary>
    public void Stop()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _threadId = 0;
    }

    public static IntPtr Next(int code, IntPtr message, IntPtr data) => CallNextHookEx(IntPtr.Zero, code, message, data);

    private const uint WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, Callback proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
}
