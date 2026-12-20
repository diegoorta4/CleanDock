using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>What a screenshot takes: a whole screen, one window or a part of a screen.</summary>
internal enum ShotKind { Screen, Window, Area }

/// <summary>
/// Mac-style screenshots. Windows+Shift+3 takes the screen the mouse is on; Windows+Shift+4 lets you drag
/// over a part of it (Space switches to picking a window); Windows+Shift+5 opens a bar with every choice,
/// a timer and where to save. With Ctrl held too, the picture goes to the clipboard instead of a file.
/// Files are PNGs named like the Mac's ("Screenshot 2026-12-19 at 14.32.10.png"), on the Desktop unless
/// the settings say otherwise; a small picture of each slides in at the corner for a few seconds.
/// </summary>
internal static class Screenshot
{
    private static Func<DockConfig>? _config;

    /// <summary>Whether a screenshot is being chosen or counted down (hot corners keep still meanwhile).</summary>
    public static bool IsBusy => ShotSession.IsOpen || ShotCountdown.IsRunning;

    public static void Init(Func<DockConfig> config) => _config = config;

    /// <summary>Windows+Shift+3, 4 or 5, with Ctrl or not.</summary>
    public static void Shortcut(int digit, bool clipboard)
    {
        if (_config is null || IsBusy) return;
        var config = _config();
        switch (digit)
        {
            case 3:
                Later(() =>
                {
                    var screen = Screens.AtCursor();
                    if (Grab(screen.Bounds) is { } image) Deliver(image, screen, clipboard, window: false);
                });
                break;
            case 4:
                Later(() => ShotSession.Open(config, ShotKind.Area, toolbar: false, clipboard));
                break;
            case 5:
                OpenBar();
                break;
        }
    }

    /// <summary>The bar with every choice (Windows+Shift+5, and the Control Centre's Screenshot button).</summary>
    public static void OpenBar()
    {
        if (_config is null || IsBusy) return;
        var config = _config();
        var kind = config.ScreenshotMode switch { "screen" => ShotKind.Screen, "window" => ShotKind.Window, _ => ShotKind.Area };
        Later(() => ShotSession.Open(config, kind, toolbar: true, clipboard: false));
    }

    /// <summary>Closes CleanDock's menus first and waits for them to be gone, so they aren't in the picture.</summary>
    private static void Later(Action action)
    {
        var menus = DockMenu.IsOpen;
        DockMenu.CloseAll();
        if (!menus)
        {
            action();
            return;
        }
        var wait = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(160) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            action();
        };
        wait.Start();
    }

    // ---------------------------------------------------------------- Taking the picture

    /// <summary>What is on the screen in a rectangle (in pixels), as it looks now.</summary>
    public static BitmapSource? Grab(Int32Rect r)
    {
        if (r.Width <= 0 || r.Height <= 0) return null;
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, r.Width, r.Height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!BitBlt(memory, 0, 0, r.Width, r.Height, screen, r.X, r.Y, SRCCOPY | CAPTUREBLT)) return null;
            SelectObject(memory, old);
            old = IntPtr.Zero;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            return Opaque(image);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>A part of a picture, as a picture of its own.</summary>
    public static BitmapSource? Crop(BitmapSource image, Int32Rect r)
    {
        r.X = Math.Max(0, r.X);
        r.Y = Math.Max(0, r.Y);
        r.Width = Math.Min(r.Width, image.PixelWidth - r.X);
        r.Height = Math.Min(r.Height, image.PixelHeight - r.Y);
        if (r.Width <= 0 || r.Height <= 0) return null;
        var part = new WriteableBitmap(new CroppedBitmap(image, r));
        part.Freeze();
        return part;
    }

    /// <summary>
    /// A picture of one window, even where other windows cover it, without its invisible resize borders.
    /// Null if the window can't draw itself (frozen, or it gives back an empty picture).
    /// </summary>
    public static BitmapSource? GrabWindow(IntPtr hwnd)
    {
        if (IsIconic(hwnd) || IsHungAppWindow(hwnd) || !GetWindowRect(hwnd, out var outer) || FrameOf(hwnd) is not { } frame) return null;
        var width = outer.Right - outer.Left;
        var height = outer.Bottom - outer.Top;
        if (width < 8 || height < 8 || width > 16000 || height > 16000) return null;

        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT)) return null;
            SelectObject(memory, old);
            old = IntPtr.Zero;
            var crop = new Int32Rect(Math.Max(0, frame.X - outer.Left), Math.Max(0, frame.Y - outer.Top), frame.Width, frame.Height);
            crop.Width = Math.Min(crop.Width, width - crop.X);
            crop.Height = Math.Min(crop.Height, height - crop.Y);
            if (crop.Width <= 0 || crop.Height <= 0) return null;
            var image = Opaque(Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, crop, BitmapSizeOptions.FromEmptyOptions()));
            return IsFlat(image) ? null : image;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>The visible frame of a window in pixels, without the invisible resize borders of Windows 10 and 11.</summary>
    public static Int32Rect? FrameOf(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out r)) return null;
        if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return null;
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static bool IsMaximized(IntPtr hwnd) => IsZoomed(hwnd);

    /// <summary>Screen pictures come without a real alpha channel: made plainly opaque, so no app shows them see-through.</summary>
    private static BitmapSource Opaque(BitmapSource image)
    {
        var plain = new WriteableBitmap(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0));
        plain.Freeze();
        return plain;
    }

    /// <summary>Whether a picture is all one color (a window that didn't draw itself for PrintWindow).</summary>
    private static bool IsFlat(BitmapSource image)
    {
        var stride = image.PixelWidth * 3;
        var pixel = new byte[3];
        byte[]? first = null;
        const int Steps = 16;
        for (var i = 0; i < Steps; i++)
        for (var j = 0; j < Steps; j++)
        {
            var x = (int)((i + 0.5) * image.PixelWidth / Steps);
            var y = (int)((j + 0.5) * image.PixelHeight / Steps);
            image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, stride, 0);
            if (first is null) first = (byte[])pixel.Clone();
            else if (Math.Abs(first[0] - pixel[0]) + Math.Abs(first[1] - pixel[1]) + Math.Abs(first[2] - pixel[2]) > 12) return false;
        }
        return true;
    }

    /// <summary>
    /// A window's picture the Mac's way: its corners rounded like Windows 11 draws them, and a soft shadow
    /// around it on a see-through background.
    /// </summary>
    public static BitmapSource WithShadow(BitmapSource window, bool rounded)
    {
        var scale = Screens.Scale;
        double w = window.PixelWidth, h = window.PixelHeight;
        var radius = rounded ? Native.WindowCornerRadius * scale : 0;
        var margin = Math.Ceiling(44 * scale);
        var drop = Math.Round(14 * scale);

        var canvas = new Canvas { Width = w + 2 * margin, Height = h + 2 * margin };
        var shadow = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(radius),
            Background = Brushes.Black,
            Opacity = 0.42,
            Effect = new BlurEffect { Radius = 30 * scale, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
        };
        Canvas.SetLeft(shadow, margin);
        Canvas.SetTop(shadow, margin + drop);
        canvas.Children.Add(shadow);

        var image = new Image
        {
            Source = window,
            Width = w,
            Height = h,
            Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius),
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        Canvas.SetLeft(image, margin);
        Canvas.SetTop(image, margin);
        canvas.Children.Add(image);

        // A hairline around the window, as Windows 11 draws: it keeps light windows from melting into a light page.
        var edge = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(radius),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(Math.Max(1, Math.Round(scale))),
        };
        Canvas.SetLeft(edge, margin);
        Canvas.SetTop(edge, margin);
        canvas.Children.Add(edge);

        canvas.Measure(new Size(canvas.Width, canvas.Height));
        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
        var result = new RenderTargetBitmap((int)canvas.Width, (int)canvas.Height, 96, 96, PixelFormats.Pbgra32);
        result.Render(canvas);
        result.Freeze();
        return result;
    }

    // ---------------------------------------------------------------- What happens with it

    /// <summary>
    /// The picture is taken: a click, then onto the clipboard or into a file, with its thumbnail in the corner.
    /// </summary>
    public static void Deliver(BitmapSource image, ScreenInfo screen, bool clipboard, bool window, IntPtr hwnd = default)
    {
        if (_config is null) return;
        var config = _config();
        if (window && config.ScreenshotShadow) image = WithShadow(image, rounded: hwnd == IntPtr.Zero || !IsZoomed(hwnd));
        if (config.ScreenshotSound) Sounds.Shutter();

        if (clipboard || config.ScreenshotSaveTo == "clipboard")
        {
            CopyToClipboard(image);
            return;
        }

        var path = Save(image, config);
        if (path is null)
        {
            CopyToClipboard(image); // the folder can't be written: the picture isn't lost
            return;
        }
        if (config.ScreenshotThumbnail) ShotThumbnail.Show(image, path, screen, config.Edge);
    }

    public static void CopyToClipboard(BitmapSource image)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(60); // another app has the clipboard open for a moment
            }
        }
    }

    /// <summary>The folder screenshots go to, made if it isn't there.</summary>
    public static string Folder(DockConfig config)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var folder = config.ScreenshotSaveTo switch
        {
            "desktop" or "clipboard" => desktop,
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"),
            var custom => custom,
        };
        try
        {
            if (config.ScreenshotSaveTo == "pictures") Directory.CreateDirectory(folder);
            return Directory.Exists(folder) ? folder : desktop;
        }
        catch
        {
            return desktop;
        }
    }

    /// <summary>The name of a folder screenshots can go to, for the settings and the bar's Options menu.</summary>
    public static string FolderName(string saveTo) => saveTo switch
    {
        "desktop" => Lang.T("Escritorio", "Desktop"),
        "documents" => Lang.T("Documentos", "Documents"),
        "pictures" => Lang.T("Imágenes", "Pictures"),
        "clipboard" => Lang.T("Portapapeles", "Clipboard"),
        var custom => Path.GetFileName(custom.TrimEnd('\\')) is { Length: > 0 } name ? name : custom,
    };

    private static string? Save(BitmapSource image, DockConfig config)
    {
        var now = DateTime.Now;
        var name = Lang.T($"Captura de pantalla {now:yyyy-MM-dd} a las {now:HH.mm.ss}", $"Screenshot {now:yyyy-MM-dd} at {now:HH.mm.ss}");
        var folder = Folder(config);
        var path = Path.Combine(folder, name + ".png");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{name} ({n}).png");
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(path)) encoder.Save(file);
            return path;
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            return null;
        }
    }

    // ---------------------------------------------------------------- Windows

    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sx, int sy, int rop);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
}
