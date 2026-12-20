using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CleanDock;

/// <summary>
/// Windows' own right-click menu (the classic one, "Show more options"): for some files, or for the desktop
/// itself. Built by the shell with IContextMenu and shown at a point; its submenus (Send to, New, Open with)
/// fill in through a small hidden window of ours that passes their messages on.
/// </summary>
internal static class ShellMenu
{
    private static HwndSource? _owner;
    private static IContextMenu2? _menu2;
    private static IContextMenu3? _menu3;

    /// <summary>The menu for files and folders that sit in the same folder, at a point in pixels.</summary>
    public static void ForFiles(IReadOnlyList<string> paths, int x, int y)
    {
        if (paths.Count == 0) return;
        var pidls = new List<IntPtr>();
        IShellFolder? parent = null;
        try
        {
            var children = new List<IntPtr>();
            foreach (var path in paths)
            {
                if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) continue;
                pidls.Add(pidl);
                var iid = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref iid, out var folder, out var child) != 0) continue;
                if (parent is null) parent = (IShellFolder)folder;
                else if (!SameFolder(path, paths[0]))
                {
                    Marshal.ReleaseComObject(folder);
                    continue; // one folder's files at a time
                }
                else Marshal.ReleaseComObject(folder);
                children.Add(child);
            }
            if (parent is null || children.Count == 0) return;

            var menuIid = typeof(IContextMenu).GUID;
            if (parent.GetUIObjectOf(Owner(), (uint)children.Count, children.ToArray(), ref menuIid, IntPtr.Zero, out var menu) != 0) return;
            Show((IContextMenu)menu, x, y);
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }
        finally
        {
            foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl);
            if (parent is not null) Marshal.ReleaseComObject(parent);
        }
    }

    /// <summary>The menu of the desktop's empty space (New, Paste, Personalize…).</summary>
    public static void ForDesktop(int x, int y)
    {
        IShellFolder? desktop = null;
        try
        {
            if (SHGetDesktopFolder(out desktop) != 0 || desktop is null) return;
            var iid = typeof(IContextMenu).GUID;
            if (desktop.CreateViewObject(Owner(), ref iid, out var menu) != 0) return;
            Show((IContextMenu)menu, x, y);
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }
        finally
        {
            if (desktop is not null) Marshal.ReleaseComObject(desktop);
        }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(System.IO.Path.GetDirectoryName(a), System.IO.Path.GetDirectoryName(b), StringComparison.OrdinalIgnoreCase);

    private static void Show(IContextMenu menu, int x, int y)
    {
        var popup = CreatePopupMenu();
        try
        {
            var shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
            if (menu.QueryContextMenu(popup, 0, FirstId, LastId, CMF_NORMAL | (shift ? CMF_EXTENDEDVERBS : 0)) < 0) return;
            _menu2 = menu as IContextMenu2;
            _menu3 = menu as IContextMenu3;

            // A menu only closes on an outside click when its window is in front.
            var owner = Owner();
            Native.ForceForeground(owner);
            var chosen = TrackPopupMenuEx(popup, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, owner, IntPtr.Zero);
            PostMessage(owner, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen < FirstId) return;

            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE | (shift ? CMIC_MASK_SHIFT_DOWN : 0),
                hwnd = owner,
                lpVerb = (IntPtr)(chosen - FirstId),
                lpVerbW = (IntPtr)(chosen - FirstId),
                nShow = SW_SHOWNORMAL,
                ptInvoke = new POINT { X = x, Y = y },
            };
            menu.InvokeCommand(ref info);
        }
        finally
        {
            _menu2 = null;
            _menu3 = null;
            DestroyMenu(popup);
            Marshal.ReleaseComObject(menu);
        }
    }

    /// <summary>The hidden window that owns the menu and hands its submenu messages to the shell.</summary>
    private static IntPtr Owner()
    {
        if (_owner is not null) return _owner.Handle;
        var parameters = new HwndSourceParameters("CleanDock shell menu")
        {
            Width = 1,
            Height = 1,
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080,         // WS_EX_TOOLWINDOW
        };
        _owner = new HwndSource(parameters);
        _owner.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
            {
                try
                {
                    if (_menu3 is not null)
                    {
                        if (_menu3.HandleMenuMsg2((uint)msg, wParam, lParam, out var result) == 0)
                        {
                            handled = true;
                            return result;
                        }
                    }
                    else if (_menu2 is not null && _menu2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                }
                catch (Exception)
                {
                    // A shell extension that fails: its submenu stays empty.
                }
            }
            return IntPtr.Zero;
        });
        return _owner.Handle;
    }

    /// <summary>Windows' Properties window for a file or folder.</summary>
    public static void Properties(string path) => SHObjectProperties(IntPtr.Zero, SHOP_FILEPATH, path, null);

    // ---------------------------------------------------------------- Windows

    private const uint FirstId = 1, LastId = 0x7FFF;
    private const uint CMF_NORMAL = 0, CMF_EXTENDEDVERBS = 0x100;
    private const int CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_SHIFT_DOWN = 0x10000000;
    private const uint TPM_RETURNCMD = 0x0100, TPM_RIGHTBUTTON = 0x0002;
    private const int SW_SHOWNORMAL = 1;
    private const int WM_NULL = 0x0000, WM_INITMENUPOPUP = 0x0117, WM_DRAWITEM = 0x002B, WM_MEASUREITEM = 0x002C, WM_MENUCHAR = 0x0120;
    private const int VK_SHIFT = 0x10;
    private const uint SHOP_FILEPATH = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public int fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public int dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
        public IntPtr lpVerbW;
        public string? lpParametersW;
        public string? lpDirectoryW;
        public string? lpTitleW;
        public POINT ptInvoke;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr bindContext, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attributes);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr bindContext, ref Guid riid, out IntPtr result);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr bindContext, ref Guid riid, out IntPtr result);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object result);
        [PreserveSig] int GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref Guid riid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out object result);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint size);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint size);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint size);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object folder, out IntPtr childPidl);

    [DllImport("shell32.dll")]
    private static extern int SHGetDesktopFolder(out IShellFolder folder);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr hwnd, uint type, string name, string? page);

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
}
