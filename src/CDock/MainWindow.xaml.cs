using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CDock;

/// <summary>The dock's icons. The frosted glass behind them is <see cref="GlassWindow"/>.</summary>
public partial class MainWindow : Window
{
    /// <summary>Gap between the dock and the bottom of the screen, in DIPs.</summary>
    private const double BottomGap = 6;

    /// <summary>How far from the mouse, in icon widths, the magnification reaches.</summary>
    private const double MagnifyReach = 2.2;

    /// <summary>Height of the row under each icon that holds the "open" dot.</summary>
    private const double DotRow = 7;

    private readonly GlassWindow _glass = new();
    private readonly List<IconView> _views = [];
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _autoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    private DockConfig _config = new();
    private string _signature = "";
    private Int32Rect _glassRect;
    private int _lastX = int.MinValue, _lastY = int.MinValue;

    // Magnification state.
    private bool _hovering;
    private double _mouseX;
    private bool _animating;

    // Auto-hide state: how far below its place the dock currently is, and where it's heading.
    private double _hideOffset;
    private double _hideTarget;
    private double _slideFrom;
    private DateTime _slideStart;
    private double _slideDuration = 1;
    private DateTime _lastActive = DateTime.Now;
    private int _openMenus;

    public MainWindow()
    {
        InitializeComponent();

        // An owned window always sits above its owner, which keeps the icons above the glass.
        // WPF only accepts an owner that has already been shown.
        _glass.Show();
        Owner = _glass;

        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        SizeChanged += (_, _) => PositionAtBottom();
        Panel.LayoutUpdated += (_, _) => PlaceWindows();
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) PositionAtBottom();
        };

        Panel.MouseMove += (_, e) =>
        {
            _hovering = true;
            _mouseX = e.GetPosition(AppsPanel).X;
            StartAnimating();
        };
        Panel.MouseLeave += (_, _) =>
        {
            _hovering = false;
            StartAnimating();
        };
        Panel.MouseRightButtonUp += (_, e) =>
        {
            ShowMenu(BuildDockMenu(), Panel);
            e.Handled = true;
        };

        _refreshTimer.Tick += (_, _) => Refresh();
        _autoHideTimer.Tick += (_, _) => UpdateAutoHide();

        LoadConfig();
        _refreshTimer.Start();
        _autoHideTimer.Start();
    }

    private void LoadConfig()
    {
        try
        {
            _config = DockConfig.Load();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo leer la configuración:\n{DockConfig.FilePath}\n\n{ex.Message}",
                "CDock", MessageBoxButton.OK, MessageBoxImage.Warning);
            _config = new DockConfig();
        }

        // Room for the dock plus the magnified icons above it.
        var panelHeight = Panel.Padding.Top + _config.IconSize + DotRow + Panel.Padding.Bottom;
        Root.Height = Math.Ceiling(panelHeight + _config.IconSize * (_config.Magnification - 1) + 12);

        if (_config.HideTaskbar) Taskbar.Hide();
        else Taskbar.Restore();

        _icons.Clear();
        Refresh(force: true);
        PositionAtBottom();
    }

    // ---------------------------------------------------------------- Items

    /// <summary>Re-reads the open windows and redraws the icons if anything changed.</summary>
    private void Refresh(bool force = false)
    {
        var (pinned, others) = DockItems.Build(_config, AppWindows.Enumerate());
        var items = pinned.Concat(others).ToList();
        var signature = string.Join("|", items.Select(i => i.Key + (i.IsRunning ? "*" : ""))) + "#" + pinned.Count;

        if (!force && signature == _signature)
        {
            // Same icons: only the window lists may have changed.
            for (var i = 0; i < items.Count; i++) _views[i].Item = items[i];
            return;
        }

        _signature = signature;
        _views.Clear();
        AppsPanel.Children.Clear();

        foreach (var item in pinned.Concat(others)) AddView(item);

        // An empty dock still needs something to right-click on.
        AppsPanel.MinWidth = items.Count == 0 ? 120 : 0;
        AppsPanel.MinHeight = _config.IconSize + DotRow;
        StartAnimating();
    }

    private void AddView(DockItem item)
    {
        var size = _config.IconSize;
        var scale = new ScaleTransform(1, 1);

        var image = new Image
        {
            Width = size,
            Height = size,
            Source = IconFor(item.Target),
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = scale,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var dot = new Ellipse
        {
            Width = 4,
            Height = 4,
            Margin = new Thickness(0, 2, 0, DotRow - 6),
            Fill = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
            Stroke = new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)),
            StrokeThickness = 0.5,
            Visibility = item.IsRunning ? Visibility.Visible : Visibility.Hidden,
        };

        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        content.Children.Add(image);
        content.Children.Add(dot);

        var button = new Button
        {
            Style = (Style)FindResource("DockButton"),
            Content = content,
            Width = size,
            ToolTip = item.Name,
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var view = new IconView(item, button, scale);
        button.Click += (_, _) => OnIconClick(view.Item);
        button.MouseRightButtonUp += (_, e) =>
        {
            ShowMenu(BuildItemMenu(view.Item), button);
            e.Handled = true;
        };

        _views.Add(view);
        AppsPanel.Children.Add(button);
    }

    private ImageSource? IconFor(string target)
    {
        if (!_icons.TryGetValue(target, out var icon)) _icons[target] = icon = Shell.GetIcon(target);
        return icon;
    }

    /// <summary>Opens the app; if it's open, brings it forward, or minimizes it if it's already in front.</summary>
    private void OnIconClick(DockItem item)
    {
        if (!item.IsRunning)
        {
            Launch(item);
            return;
        }

        var front = item.Windows[0];
        var foreground = AppWindows.Foreground();
        if (item.Windows.Contains(foreground) && !AppWindows.IsMinimized(foreground))
        {
            foreach (var hwnd in item.Windows) AppWindows.Minimize(hwnd);
        }
        else
        {
            AppWindows.Activate(front);
        }
    }

    private static void Launch(DockItem item)
    {
        try
        {
            Process.Start(new ProcessStartInfo(item.Target)
            {
                Arguments = item.Arguments ?? "",
                UseShellExecute = true,
                WorkingDirectory = File.Exists(item.Target) ? System.IO.Path.GetDirectoryName(item.Target) ?? "" : "",
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir «{item.Name}»:\n{item.Target}\n\n{ex.Message}",
                "CDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TogglePin(DockItem item)
    {
        if (item.Pin is not null) _config.Apps.Remove(item.Pin);
        else _config.Apps.Add(new PinnedApp { Name = item.Name, Path = item.Target, Arguments = item.Arguments });

        _config.Save();
        Refresh(force: true);
    }

    // ---------------------------------------------------------------- Menus

    private ContextMenu BuildItemMenu(DockItem item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Entry(item.IsRunning ? "Nueva ventana" : "Abrir", () => Launch(item)));
        menu.Items.Add(Entry("Mantener en el Dock", () => TogglePin(item), isChecked: item.Pin is not null));

        if (item.IsRunning)
        {
            menu.Items.Add(new Separator());
            var label = item.Windows.Count == 1 ? "Cerrar" : $"Cerrar {item.Windows.Count} ventanas";
            menu.Items.Add(Entry(label, () => item.Windows.ForEach(AppWindows.Close)));
        }

        menu.Items.Add(new Separator());
        var dock = new MenuItem { Header = "CDock" };
        foreach (var entry in DockMenuEntries()) dock.Items.Add(entry);
        menu.Items.Add(dock);
        return menu;
    }

    private ContextMenu BuildDockMenu()
    {
        var menu = new ContextMenu();
        foreach (var entry in DockMenuEntries()) menu.Items.Add(entry);
        return menu;
    }

    private IEnumerable<Control> DockMenuEntries()
    {
        yield return Entry("Ocultar automáticamente", () =>
        {
            _config.AutoHide = !_config.AutoHide;
            _config.Save();
        }, isChecked: _config.AutoHide);

        yield return Entry("Ocultar la barra de Windows", () =>
        {
            _config.HideTaskbar = !_config.HideTaskbar;
            _config.Save();
            if (_config.HideTaskbar) Taskbar.Hide();
            else Taskbar.Restore();
        }, isChecked: _config.HideTaskbar);

        yield return new Separator();
        yield return Entry("Editar apps fijadas…", EditConfig);
        yield return Entry("Recargar", LoadConfig);
        yield return new Separator();
        yield return Entry("Salir de CDock", () => Application.Current.Shutdown());
    }

    private static MenuItem Entry(string header, Action action, bool? isChecked = null)
    {
        var item = new MenuItem { Header = header };
        if (isChecked is { } value)
        {
            item.IsCheckable = true;
            item.IsChecked = value;
        }
        item.Click += (_, _) => action();
        return item;
    }

    private void ShowMenu(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.Opened += (_, _) => _openMenus++;
        menu.Closed += (_, _) => _openMenus--;
        menu.IsOpen = true;
    }

    private void EditConfig()
    {
        if (!File.Exists(DockConfig.FilePath)) _config.Save();
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{DockConfig.FilePath}\"") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- Layout and animation

    /// <summary>Spans the bottom of the primary screen's work area; the icons are centered inside.</summary>
    private void PositionAtBottom()
    {
        var area = SystemParameters.WorkArea;
        if (Width != area.Width) Width = area.Width;
        PlaceWindows();
    }

    /// <summary>
    /// Moves the icons window and the glass together, in one step (DeferWindowPos), so the glass
    /// never lags a frame behind the icons while the dock slides or grows.
    /// </summary>
    private void PlaceWindows()
    {
        var iconsHwnd = new WindowInteropHelper(this).Handle;
        if (!IsLoaded || iconsHwnd == IntPtr.Zero || _glass.Handle == IntPtr.Zero) return;

        var area = SystemParameters.WorkArea;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int Px(double dip) => (int)Math.Round(dip * scale);

        var height = Px(ActualHeight);
        var x = Px(area.Left);
        var y = Px(area.Bottom - BottomGap + _hideOffset) - height;

        var panel = Panel.TranslatePoint(new Point(0, 0), this);
        var glass = new Int32Rect(x + Px(panel.X), y + Px(panel.Y), Px(Panel.ActualWidth), Px(Panel.ActualHeight));
        if (y == _lastY && x == _lastX && glass == _glassRect) return;

        _lastX = x;
        _lastY = y;
        _glassRect = glass;

        var batch = BeginDeferWindowPos(2);
        batch = DeferWindowPos(batch, iconsHwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        batch = DeferWindowPos(batch, _glass.Handle, IntPtr.Zero, glass.X, glass.Y, glass.Width, glass.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        EndDeferWindowPos(batch);
    }
    private void StartAnimating()
    {
        if (_animating) return;
        _animating = true;
        CompositionTarget.Rendering += AnimationFrame;
    }

    /// <summary>One animation frame: eases each icon toward its magnified size and the dock toward shown or hidden.</summary>
    private void AnimationFrame(object? sender, EventArgs e)
    {
        var busy = false;
        var size = _config.IconSize;

        foreach (var view in _views)
        {
            view.Target = TargetScale(view);
            var diff = view.Target - view.Current;
            if (Math.Abs(diff) > 0.002)
            {
                view.Current += diff * 0.35;
                busy = true;
            }
            else
            {
                view.Current = view.Target;
            }

            view.Button.Width = size * view.Current;
            view.Scale.ScaleX = view.Scale.ScaleY = view.Current;
        }

        // The slide runs on the clock with a gentle start and stop, so it looks the same at any frame rate.
        var progress = Math.Min(1, (DateTime.Now - _slideStart).TotalMilliseconds / _slideDuration);
        var eased = progress < 0.5 ? 4 * progress * progress * progress : 1 - Math.Pow(-2 * progress + 2, 3) / 2;
        _hideOffset = _slideFrom + (_hideTarget - _slideFrom) * eased;
        if (progress < 1) busy = true;
        PlaceWindows();

        if (!busy)
        {
            CompositionTarget.Rendering -= AnimationFrame;
            _animating = false;
        }
    }

    /// <summary>Icons near the mouse grow, the nearest the most, fading out over a few icons.</summary>
    private double TargetScale(IconView view)
    {
        if (!_hovering || _config.Magnification <= 1) return 1;

        var center = view.Button.TranslatePoint(new Point(view.Button.ActualWidth / 2, 0), AppsPanel).X;
        var closeness = Math.Max(0, 1 - Math.Abs(_mouseX - center) / (_config.IconSize * MagnifyReach));
        return 1 + (_config.Magnification - 1) * (1 - Math.Cos(Math.PI * closeness)) / 2;
    }

    /// <summary>With auto-hide on, slides the dock away when unused and back when the mouse hits the bottom edge.</summary>
    private void UpdateAutoHide()
    {
        double target;
        if (!_config.AutoHide)
        {
            target = 0;
        }
        else
        {
            GetCursorPos(out var cursor);
            var atBottomEdge = cursor.Y >= GetSystemMetrics(SM_CYSCREEN) - 2;
            if (atBottomEdge || Panel.IsMouseOver || _openMenus > 0) _lastActive = DateTime.Now;

            var idle = DateTime.Now - _lastActive > TimeSpan.FromMilliseconds(600);
            target = idle ? Panel.ActualHeight + BottomGap + 2 : 0;
        }

        if (target != _hideTarget)
        {
            _slideFrom = _hideOffset;
            _slideStart = DateTime.Now;
            _slideDuration = target > 0 ? 320 : 240; // hide a little slower than show
            _hideTarget = target;
            StartAnimating();
        }
    }

    private sealed class IconView(DockItem item, Button button, ScaleTransform scale)
    {
        public DockItem Item { get; set; } = item;
        public Button Button { get; } = button;
        public ScaleTransform Scale { get; } = scale;
        public double Current { get; set; } = 1;
        public double Target { get; set; } = 1;
    }

    private const int SM_CYSCREEN = 1;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")]
    private static extern IntPtr BeginDeferWindowPos(int count);

    [DllImport("user32.dll")]
    private static extern IntPtr DeferWindowPos(IntPtr winPosInfo, IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EndDeferWindowPos(IntPtr winPosInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
