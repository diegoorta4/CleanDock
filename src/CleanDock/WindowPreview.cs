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
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Border _content;
    private Rect _anchor;
    private DockEdge _edge;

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

        foreach (var hwnd in item.Windows) _row.Children.Add(CreateTile(hwnd, item.Name, icon));

        var content = _content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = _row,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);

        FitToContent();
        Content = content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        Loaded += (_, _) => AttachThumbnails();
        Closed += (_, _) => DetachThumbnails();
    }

    private void FitToContent()
    {
        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Ceiling(_content.DesiredSize.Width);
        Height = Math.Ceiling(_content.DesiredSize.Height);
    }

    /// <summary>
    /// Shows the previews next to <paramref name="anchor"/> (screen rectangle in DIPs): centered above it for
    /// a dock at the bottom, beside it for a dock on the left or right.
    /// </summary>
    public static void Show(DockItem item, ImageSource? icon, Rect anchor, DockEdge edge = DockEdge.Bottom)
    {
        CloseCurrent();
        var preview = new WindowPreview(item, icon) { _anchor = anchor, _edge = edge };
        preview.Place();
        _current = preview;
        preview.Show();
    }

    /// <summary>Next to its icon, inside the screen of that icon.</summary>
    private void Place()
    {
        var area = Screens.WorkAreaAt(new Point(_anchor.Left + _anchor.Width / 2, _anchor.Top + _anchor.Height / 2));
        if (_edge == DockEdge.Bottom)
        {
            Left = Math.Clamp(_anchor.Left + (_anchor.Width - Width) / 2, area.Left + 4, area.Right - Width - 4);
            Top = Math.Max(area.Top + 4, _anchor.Top - Height - 8);
        }
        else
        {
            var left = _edge == DockEdge.Left ? _anchor.Right + 8 : _anchor.Left - Width - 8;
            Left = Math.Clamp(left, area.Left + 4, area.Right - Width - 4);
            Top = Math.Clamp(_anchor.Top + (_anchor.Height - Height) / 2, area.Top + 4, area.Bottom - Height - 4);
        }
    }

    /// <summary>
    /// The red dot of a tile: the window is asked to close (it may still ask to save), and its tile goes away.
    /// The last one closes the previews.
    /// </summary>
    private void CloseWindow(IntPtr hwnd, FrameworkElement tile)
    {
        AppWindows.Close(hwnd);
        _tiles.RemoveAll(t => t.Source == hwnd);
        _row.Children.Remove(tile);
        if (_tiles.Count == 0)
        {
            CloseCurrent();
            return;
        }
        // The box shrinks away from the mouse, which was on the red dot: the space it took still counts as the
        // previews, or they'd close at once as if the mouse had left them.
        _held = Rect.Union(_held, new Rect(Left, Top, Width, Height));
        // The live pictures are placed in pixels: take them off, shrink the box, put them back.
        DetachThumbnails();
        FitToContent();
        Place();
        UpdateLayout();
        AttachThumbnails();
    }

    private void DetachThumbnails()
    {
        foreach (var thumb in _thumbnails) DwmUnregisterThumbnail(thumb);
        _thumbnails.Clear();
    }

    /// <summary>What clicking a tile does; the dock sets it so minimized windows come out of their icon.</summary>
    public static Action<IntPtr> ActivateWindow { get; set; } = AppWindows.Activate;

    public static void CloseCurrent()
    {
        _current?.Close();
        _current = null;
    }

    /// <summary>The open preview's screen rectangle in DIPs, or Rect.Empty.</summary>
    public static Rect Bounds => _current is { } p ? Rect.Union(p._held, new Rect(p.Left, p.Top, p.Width, p.Height)) : Rect.Empty;

    private Rect _held = Rect.Empty; // where the box was before a window of it closed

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

        // The title, with a red dot on its right that closes the window (the cross shows on hover, as on the Mac).
        var header = new DockPanel { LastChildFill = true };
        var dot = CloseDot();
        DockPanel.SetDock(dot, Dock.Right);
        header.Children.Add(dot);
        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? appName : title,
            Foreground = Theme.Brush(Theme.TextColor),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var stack = new StackPanel { Width = BoxWidth };
        stack.Children.Add(header);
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
        dot.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true; // not the tile's click, which would bring the window forward
            CloseWindow(hwnd, tile);
        };

        _tiles.Add((hwnd, box));
        return tile;
    }

    /// <summary>A small red circle; its cross appears with the pointer over it.</summary>
    internal static FrameworkElement CloseDot()
    {
        var cross = new TextBlock
        {
            Text = "\uE8BB", // the close glyph of Segoe Fluent Icons
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 6.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0x4D, 0x00, 0x00)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Hidden,
        };
        var dot = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x57)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = cross,
            Cursor = Cursors.Arrow,
            ToolTip = null,
        };
        dot.MouseEnter += (_, _) => cross.Visibility = Visibility.Visible;
        dot.MouseLeave += (_, _) => cross.Visibility = Visibility.Hidden;
        return dot;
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
