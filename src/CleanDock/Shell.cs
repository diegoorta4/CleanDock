using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanDock;

/// <summary>
/// Windows shell helpers: icons, display names and shortcut targets for files, folders,
/// shortcuts and Store apps ("shell:AppsFolder\&lt;app id&gt;").
/// </summary>
internal static class Shell
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";

    /// <summary>True if the shell can find this path or app.</summary>
    public static bool Exists(string path)
    {
        var item = CreateItem(path);
        if (item is null) return false;
        Marshal.ReleaseComObject(item);
        return true;
    }

    /// <summary>The name the shell shows for this item (e.g. a Store app's name).</summary>
    public static string? GetDisplayName(string path)
    {
        var item = CreateItem(path);
        if (item is null) return null;
        try
        {
            if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out var ptr) != 0) return null;
            try { return Marshal.PtrToStringUni(ptr); }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>Large icon for the item. Ask for 256 px: smaller sizes come out with rough edges.</summary>
    /// <param name="preview">A picture's or document's own preview (as File Explorer shows it), not its type's icon.</param>
    /// <param name="previewOnly">Only a real preview: null for a file that has none (rather than the icon of the app that opens it).</param>
    public static BitmapSource? GetIcon(string path, int pixelSize = 256, bool preview = false, bool previewOnly = false)
    {
        var item = CreateItem(path);
        if (item is null) return null;

        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var factory = (IShellItemImageFactory)item;
            var hr = factory.GetImage(new NativeSize(pixelSize, pixelSize), SIIGBF.BiggerSizeOk | (previewOnly ? SIIGBF.ThumbnailOnly : preview ? 0 : SIIGBF.IconOnly), out hBitmap);
            return hr == 0 ? ToBitmapSource(hBitmap) : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>
    /// Every app in the Start menu's list (the "Applications" shell folder): its name and its id,
    /// which opens it as <c>shell:AppsFolder\&lt;id&gt;</c>. Covers Store apps and classic programs alike.
    /// </summary>
    public static List<(string Name, string Id)> ListApps()
    {
        var apps = new List<(string, string)>();
        var folderId = FOLDERID_AppsFolder;
        var itemIid = typeof(IShellItem).GUID;
        IShellItem? folder = null;
        IEnumShellItems? items = null;
        try
        {
            SHGetKnownFolderItem(ref folderId, 0, IntPtr.Zero, ref itemIid, out folder);
            var bhid = BHID_EnumItems;
            var enumIid = typeof(IEnumShellItems).GUID;
            folder.BindToHandler(IntPtr.Zero, ref bhid, ref enumIid, out var enumPtr);
            items = (IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            Marshal.Release(enumPtr);

            while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
            {
                try
                {
                    var name = Name(item, SIGDN_NORMALDISPLAY);
                    var id = Name(item, SIGDN_PARENTRELATIVEPARSING);
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(id)) apps.Add((name, id));
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
        }
        catch (Exception)
        {
            // An empty list is better than no Launchpad.
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
            if (folder is not null) Marshal.ReleaseComObject(folder);
        }

        return apps;

        static string? Name(IShellItem item, uint kind)
        {
            if (item.GetDisplayName(kind, out var ptr) != 0) return null;
            try { return Marshal.PtrToStringUni(ptr); }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }
    }

    /// <summary>The file a .lnk shortcut points to, or null if it has none (some point to Store apps).</summary>
    public static string? ResolveShortcut(string lnkPath)
    {
        object? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);
            var target = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(target, target.Capacity, IntPtr.Zero, 0);
            return target.Length > 0 ? target.ToString() : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    private static IShellItem? CreateItem(string path)
    {
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
            return item;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Imaging.CreateBitmapSourceFromHBitmap drops the alpha channel, so copy the pixels by hand.
    /// <summary>
    /// How much of the picture the icon really fills (0 to 1, by its widest side). Programs that only carry
    /// a small icon come back as a tiny picture in the middle of a big empty square.
    /// </summary>
    public static double Coverage(BitmapSource icon)
    {
        if (icon.Format != PixelFormats.Bgra32 || icon.PixelWidth == 0) return 1;
        int width = icon.PixelWidth, height = icon.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        icon.CopyPixels(pixels, stride, 0);
        int left = width, right = -1, top = height, bottom = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            // Only clearly visible pixels: the shell draws a faint frame around icons that are too small.
            if (pixels[y * stride + x * 4 + 3] < 128) continue;
            if (x < left) left = x;
            if (x > right) right = x;
            if (y < top) top = y;
            if (y > bottom) bottom = y;
        }
        if (right < 0) return 0;
        return Math.Max(right - left + 1, bottom - top + 1) / (double)Math.Max(width, height);
    }

    // The shell hands back straight (not premultiplied) alpha, hence Bgra32 rather than Pbgra32.
    private static BitmapSource? ToBitmapSource(IntPtr hBitmap)
    {
        if (GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out var bmp) == 0) return null;

        var info = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = bmp.bmWidth,
            biHeight = -bmp.bmHeight, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };

        var stride = bmp.bmWidth * 4;
        var pixels = new byte[stride * bmp.bmHeight];
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(hdc, hBitmap, 0, (uint)bmp.bmHeight, pixels, ref info, 0) == 0) return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }

        // Photo previews come without any alpha at all (every pixel 0): those are solid, not invisible.
        var anyAlpha = false;
        for (var i = 3; i < pixels.Length && !anyAlpha; i += 4) anyAlpha = pixels[i] != 0;
        var format = PixelFormats.Bgra32;
        if (!anyAlpha) format = PixelFormats.Bgr32;

        var source = BitmapSource.Create(bmp.bmWidth, bmp.bmHeight, 96, 96, format, null, pixels, stride);
        source.Freeze();
        return source;
    }

    private const uint SIGDN_NORMALDISPLAY = 0;
    private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;
    private static readonly Guid FOLDERID_AppsFolder = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint celt, out IShellItem item, out uint fetched);
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(ref Guid folderId, uint flags, IntPtr token, ref Guid riid, out IShellItem item);

    [Flags]
    private enum SIIGBF
    {
        BiggerSizeOk = 0x1,
        IconOnly = 0x4,
        ThumbnailOnly = 0x8,
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int cx, int cy)
    {
        public readonly int Cx = cx;
        public readonly int Cy = cy;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);

        [PreserveSig]
        int GetDisplayName(uint sigdnName, out IntPtr ppszName);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, SIIGBF flags, out IntPtr phbm);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
}
