using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CleanDock;

/// <summary>
/// Live thumbnails of an app's windows, shown above its dock icon, to pick one with a click.
/// The thumbnails are drawn by Windows itself (DWM thumbnails), so they show the window as it is now.
/// </summary>
internal sealed class WindowPreview : Window
{
    private const double BoxWidth = 220;
    private const double BoxHeight = 138;

    private static WindowPreview? _current;

    private readonly List<(IntPtr Source, Border Box)> _tiles = [];
    private readonly List<IntPtr> _thumbnails = [];

    /// <summary>The dock item the open preview belongs to, or null.</summary>
    public static string? OpenFor => _current?._itemKey;

    private readonly string _itemKey;

    private WindowPreview(DockItem item, ImageSource? icon)
    {
        _itemKey = item.Key;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var hwnd in item.Windows) row.Children.Add(CreateTile(hwnd, item.Name, icon));

        var content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = row,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);

        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Ceiling(content.DesiredSize.Width);
        Height = Math.Ceiling(content.DesiredSize.Height);
        Content = content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        Loaded += (_, _) => AttachThumbnails();
        Closed += (_, _) =>
        {
            foreach (var thumb in _thumbnails) DwmUnregisterThumbnail(thumb);
            _thumbnails.Clear();
        };
    }

    /// <summary>
    /// Shows the previews next to <paramref name="anchor"/> (screen rectangle in DIPs): centered above it for
    /// a dock at the bottom, beside it for a dock on the left or right.
    /// </summary>
    public static void Show(DockItem item, ImageSource? icon, Rect anchor, DockEdge edge = DockEdge.Bottom)
    {
        CloseCurrent();
        var preview = new WindowPreview(item, icon);
        var area = SystemParameters.WorkArea;
        if (edge == DockEdge.Bottom)
        {
            preview.Left = Math.Clamp(anchor.Left + (anchor.Width - preview.Width) / 2, area.Left + 4, area.Right - preview.Width - 4);
            preview.Top = Math.Max(area.Top + 4, anchor.Top - preview.Height - 8);
        }
        else
        {
            var left = edge == DockEdge.Left ? anchor.Right + 8 : anchor.Left - preview.Width - 8;
            preview.Left = Math.Clamp(left, area.Left + 4, area.Right - preview.Width - 4);
            preview.Top = Math.Clamp(anchor.Top + (anchor.Height - preview.Height) / 2, area.Top + 4, area.Bottom - preview.Height - 4);
        }
        _current = preview;
        preview.Show();
    }

    /// <summary>What clicking a tile does; the dock sets it so minimized windows come out of their icon.</summary>
    public static Action<IntPtr> ActivateWindow { get; set; } = AppWindows.Activate;

    public static void CloseCurrent()
    {
        _current?.Close();
        _current = null;
    }

    /// <summary>The open preview's screen rectangle in DIPs, or Rect.Empty.</summary>
    public static Rect Bounds => _current is { } p ? new Rect(p.Left, p.Top, p.Width, p.Height) : Rect.Empty;

    private FrameworkElement CreateTile(IntPtr hwnd, string appName, ImageSource? icon)
    {
        var title = AppWindows.Title(hwnd);
        var box = new Border
        {
            Width = BoxWidth,
            Height = BoxHeight,
            Margin = new Thickness(0, 6, 0, 0),
            // The app icon shows through when Windows has no picture of the window (minimized ones).
            Child = new Image { Source = icon, Width = 48, Height = 48, Opacity = 0.9 },
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? appName : title,
            Foreground = Theme.Brush(Theme.TextColor),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            MaxWidth = BoxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        stack.Children.Add(box);

        var tile = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 8),
            Margin = new Thickness(2),
            Background = Brushes.Transparent,
            Child = stack,
            Cursor = Cursors.Hand,
        };
        tile.MouseEnter += (_, _) => tile.Background = Theme.Brush(Theme.HoverFill);
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.MouseLeftButtonUp += (_, _) =>
        {
            CloseCurrent();
            ActivateWindow(hwnd);
        };

        _tiles.Add((hwnd, box));
        return tile;
    }

    /// <summary>Asks Windows to draw each window's live picture into its box, keeping its proportions.</summary>
    private void AttachThumbnails()
    {
        var self = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;

        foreach (var (source, box) in _tiles)
        {
            if (AppWindows.IsMinimized(source)) continue; // Windows has no picture of it; the icon stays
            if (DwmRegisterThumbnail(self, source, out var thumb) != 0) continue;
            _thumbnails.Add(thumb);

            DwmQueryThumbnailSourceSize(thumb, out var size);
            if (size.cx <= 0 || size.cy <= 0) continue;

            var fit = Math.Min(BoxWidth / size.cx, BoxHeight / size.cy);
            var w = size.cx * fit;
            var h = size.cy * fit;
            var origin = box.TranslatePoint(new Point((BoxWidth - w) / 2, (BoxHeight - h) / 2), this);

            box.Child = null; // the live picture replaces the icon
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                rcDestination = new RECT
                {
                    Left = (int)Math.Round(origin.X * scale),
                    Top = (int)Math.Round(origin.Y * scale),
                    Right = (int)Math.Round((origin.X + w) * scale),
                    Bottom = (int)Math.Round((origin.Y + h) * scale),
                },
                opacity = 255,
                fVisible = 1,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private const int DWM_TNP_RECTDESTINATION = 0x1;
    private const int DWM_TNP_OPACITY = 0x4;
    private const int DWM_TNP_VISIBLE = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx, cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out SIZE size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
}
