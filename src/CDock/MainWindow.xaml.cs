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
    private readonly List<IconView> _leaving = []; // icons shrinking away
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    // Normal priority: at the default (Background) a busy animation could starve them, freezing the dock.
    private readonly DispatcherTimer _refreshTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _tickTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };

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

    // Window previews: which icon the mouse rests on, since when, and how long to keep an open preview.
    private IconView? _previewCandidate;
    private DateTime _candidateSince;
    private Rect _previewAnchor;
    private bool _previewEntered;
    private string? _previewSuppressedFor;

    public MainWindow()
    {
        InitializeComponent();

        // An owned window always sits above its owner, which keeps the icons above the glass.
        // WPF only accepts an owner that has already been shown.
        _glass.Show();
        Owner = _glass;
        // The genie plays just under the dock, so windows pour in behind the icons.
        Genie.Below = _glass.Handle;
        Genie.IconFor = hwnd =>
        {
            var view = _views.FirstOrDefault(v => v.Item.Windows.Contains(hwnd));
            if (view is null)
            {
                Refresh(); // a window that opened since the last look
                view = _views.FirstOrDefault(v => v.Item.Windows.Contains(hwnd));
            }
            return view is null ? null : IconRect(view.Item);
        };
        Genie.WatchMinimizes();
        Genie.Prepare();
        WindowPreview.ActivateWindow = ActivateWindow;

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
            _mouseX = e.GetPosition(Root).X - Root.ActualWidth / 2; // from the dock's center
            StartAnimating();
        };
        Panel.MouseLeave += (_, _) =>
        {
            _hovering = false;
            StartAnimating();
        };
        Panel.MouseRightButtonUp += (_, e) =>
        {
            WindowPreview.CloseCurrent();
            ShowMenu(BuildDockMenu(), Panel);
            e.Handled = true;
        };

        DockMenu.AllClosed += StartAnimating;
        WinKey.Tapped += OpenLaunchpad;
        _refreshTimer.Tick += (_, _) => Refresh();
        _tickTimer.Tick += (_, _) => OnTick();

        LoadConfig();
        _refreshTimer.Start();
        _tickTimer.Start();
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
        Root.Height = Math.Ceiling(panelHeight + _config.IconSize * (_config.Magnification - 1 + BounceHeight) + 12);

        if (_config.HideTaskbar) Taskbar.Hide();
        else Taskbar.Restore();
        ApplyWinKeySetting();
        TopBar.Apply(_config.ShowMenuBar, _config.MenuBarOnlyOnDesktop, () => _config, OpenLaunchpad, EditConfig);

        _icons.Clear();
        Refresh(force: true, rebuild: true);
        PositionAtBottom();
    }

    private void ApplyWinKeySetting()
    {
        if (_config.LaunchpadOnWinKey) WinKey.Install();
        else WinKey.Uninstall();
    }

    private void OpenLaunchpad()
    {
        WindowPreview.CloseCurrent();
        DockMenu.CloseAll();
        Launchpad.Toggle(_config, () => Refresh(force: true));
    }

    // ---------------------------------------------------------------- Items

    /// <summary>Re-reads the open windows and redraws the icons if anything changed.</summary>
    private void Refresh(bool force = false, bool rebuild = false)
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
        if (rebuild || (_views.Count == 0 && _leaving.Count == 0))
        {
            // From scratch, without animation (at start, or when the icon size changed).
            _views.Clear();
            _leaving.Clear();
            AppsPanel.Children.Clear();
            foreach (var item in items)
            {
                var view = CreateView(item);
                _views.Add(view);
                AppsPanel.Children.Add(view.Button);
            }
        }
        else
        {
            Rearrange(items);
        }

        // An empty dock still needs something to right-click on.
        AppsPanel.MinWidth = items.Count == 0 ? 120 : 0;
        AppsPanel.MinHeight = _config.IconSize + DotRow;
        StartAnimating();
    }

    /// <summary>
    /// Like the Mac: icons that stay keep their place, new ones grow in while the others make room,
    /// and the ones that go shrink away while the others close the gap.
    /// </summary>
    private void Rearrange(List<DockItem> items)
    {
        var oldOrder = AppsPanel.Children.OfType<Button>().ToList();
        var old = new Dictionary<string, IconView>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in _views) old.TryAdd(view.Item.Key, view);

        var next = new List<IconView>();
        foreach (var item in items)
        {
            if (old.Remove(item.Key, out var view))
            {
                view.Item = item;
            }
            else if (_leaving.FirstOrDefault(v => v.Item.Key.Equals(item.Key, StringComparison.OrdinalIgnoreCase)) is { } back)
            {
                // Came back while it was going away: it grows back from where it is.
                _leaving.Remove(back);
                view = back;
                view.Item = item;
                view.Button.IsHitTestVisible = true;
                view.Show(1);
            }
            else
            {
                view = CreateView(item);
                view.Presence = 0;
                view.Show(1);
            }
            view.Dot.Visibility = item.IsRunning ? Visibility.Visible : Visibility.Hidden;
            next.Add(view);
        }

        foreach (var gone in old.Values)
        {
            gone.Button.IsHitTestVisible = false;
            gone.Show(0);
            _leaving.Add(gone);
        }

        // The new order, with the icons that are going away left where they were until they're gone.
        var order = next.Select(v => v.Button).ToList();
        foreach (var gone in _leaving.OrderBy(v => oldOrder.IndexOf(v.Button)))
            order.Insert(Math.Clamp(oldOrder.IndexOf(gone.Button), 0, order.Count), gone.Button);

        AppsPanel.Children.Clear();
        foreach (var button in order) AppsPanel.Children.Add(button);
        _views.Clear();
        _views.AddRange(next);
    }

    private IconView CreateView(DockItem item)
    {
        var size = _config.IconSize;
        var scale = new ScaleTransform(1, 1);
        var bounce = new TranslateTransform();
        var transforms = new TransformGroup();
        transforms.Children.Add(scale);
        transforms.Children.Add(bounce);

        var image = new Image
        {
            Width = size,
            Height = size,
            Source = IconFor(item),
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = transforms,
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
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var view = new IconView(item, button, scale, bounce) { Dot = dot };
        button.Click += (_, _) =>
        {
            WindowPreview.CloseCurrent();
            OnIconClick(view.Item);
        };
        button.MouseRightButtonUp += (_, e) =>
        {
            WindowPreview.CloseCurrent();
            ShowMenu(BuildItemMenu(view.Item), button, grownBy: _config.IconSize * (view.Current - 1));
            e.Handled = true;
        };

        return view;
    }

    private ImageSource? IconFor(DockItem item)
    {
        if (_icons.TryGetValue(item.Target, out var icon)) return icon;
        var own = Shell.GetIcon(item.Target);
        _icons[item.Target] = icon = own is not null && Shell.Coverage(own) < 0.6 ? BetterIcon(item) ?? own : own;
        return icon;
    }

    /// <summary>
    /// For programs whose .exe only carries a small icon (games, mostly: Valorant's sits tiny in the middle),
    /// the icon of the app's Start menu entry, found by name, if that one is big.
    /// </summary>
    private static ImageSource? BetterIcon(DockItem item)
    {
        var exeName = System.IO.Path.GetFileNameWithoutExtension(item.Target);
        bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);
        var candidates = AppCatalog.Apps([])
            .Where(a => Same(a.Name, item.Name) || (a.Name.Trim().Length >= 3 && exeName.StartsWith(a.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(a => Same(a.Name, item.Name))
            .ThenByDescending(a => a.Name.Length);
        foreach (var app in candidates)
            if (AppCatalog.Icon(app) is System.Windows.Media.Imaging.BitmapSource icon && Shell.Coverage(icon) >= 0.6) return icon;
        return null;
    }

    /// <summary>Opens the app; if it's open, brings its windows forward, or minimizes them if it's already in front.</summary>
    private void OnIconClick(DockItem item)
    {
        if (!item.IsRunning)
        {
            Launch(item);
            return;
        }

        var foreground = AppWindows.Foreground();
        if (item.Windows.Contains(foreground) && !AppWindows.IsMinimized(foreground))
        {
            // Into the icon, genie style.
            var icon = IconRect(item);
            foreach (var hwnd in item.Windows) Genie.Minimize(hwnd, icon);
        }
        else if (item.Windows.All(AppWindows.IsMinimized))
        {
            // All minimized: the front one pours back out of the icon.
            Genie.Restore(item.Windows[0], IconRect(item));
        }
        else
        {
            // All of the app's windows come forward; right-click picks a single one.
            AppWindows.BringToFront(item.Windows);
        }
    }


    /// <summary>Brings one window forward; a minimized one comes out of its dock icon.</summary>
    private void ActivateWindow(IntPtr hwnd)
    {
        var view = _views.FirstOrDefault(v => v.Item.Windows.Contains(hwnd));
        if (view is not null && AppWindows.IsMinimized(hwnd)) Genie.Restore(hwnd, IconRect(view.Item));
        else AppWindows.Activate(hwnd);
    }

    /// <summary>Where an item's icon is on screen, in pixels (as currently magnified).</summary>
    private Int32Rect IconRect(DockItem item)
    {
        var view = _views.FirstOrDefault(v => v.Item.Key == item.Key);
        if (view is null) return default;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var button = ScreenRect(view.Button);
        var side = _config.IconSize * view.Current;
        var top = button.Bottom - DotRow - side;
        return new Int32Rect((int)Math.Round(button.X * scale), (int)Math.Round(top * scale),
            (int)Math.Round(button.Width * scale), (int)Math.Round(side * scale));
    }

    private void Launch(DockItem item)
    {
        // Like the Mac, the icon bounces until the app has opened.
        if (!item.IsRunning)
        {
            _bounces[item.Key] = new Bounce(DateTime.Now);
            StartAnimating();
        }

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

    /// <summary>Mac-style app menu: its windows to pick from, then options, open and quit.</summary>
    private List<MenuEntry> BuildItemMenu(DockItem item)
    {
        var entries = new List<MenuEntry>();

        if (item.IsRunning)
        {
            var foreground = AppWindows.Foreground();
            foreach (var hwnd in item.Windows)
            {
                var title = AppWindows.Title(hwnd);
                entries.Add(new MenuEntry(string.IsNullOrWhiteSpace(title) ? item.Name : title, () => ActivateWindow(hwnd))
                {
                    IsChecked = hwnd == foreground,
                });
            }
            entries.Add(MenuEntry.Separator());
        }

        var options = new List<MenuEntry>
        {
            new("Mantener en el Dock", () => TogglePin(item)) { IsChecked = item.Pin is not null },
        };
        if (File.Exists(item.Target) || Directory.Exists(item.Target))
            options.Add(new MenuEntry("Mostrar en el Explorador", () => ShowInExplorer(item.Target)));
        entries.Add(new MenuEntry("Opciones") { Children = options });

        entries.Add(new MenuEntry(item.IsRunning ? "Nueva ventana" : "Abrir", () => Launch(item)));

        if (item.IsRunning)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(new MenuEntry("Salir", () => item.Windows.ForEach(AppWindows.Close)));
        }

        // The dock's own options (and quitting CDock), reachable from any icon.
        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry("Dock") { Children = BuildDockMenu() });

        return entries;
    }

    /// <summary>The dock's own menu, from a right-click on its edges.</summary>
    private List<MenuEntry> BuildDockMenu() =>
    [
        new("Ocultar automáticamente", () =>
        {
            _config.AutoHide = !_config.AutoHide;
            _config.Save();
        }) { IsChecked = _config.AutoHide },

        new("Ampliación", () =>
        {
            _config.Magnification = _config.Magnification > 1 ? 1 : 1.6;
            _config.Save();
            LoadConfig();
        }) { IsChecked = _config.Magnification > 1 },

        new("Ocultar la barra de Windows", () =>
        {
            _config.HideTaskbar = !_config.HideTaskbar;
            _config.Save();
            if (_config.HideTaskbar) Taskbar.Hide();
            else Taskbar.Restore();
        }) { IsChecked = _config.HideTaskbar },

        new("Mostrar la barra de menú", () =>
        {
            _config.ShowMenuBar = !_config.ShowMenuBar;
            _config.Save();
            TopBar.Apply(_config.ShowMenuBar, _config.MenuBarOnlyOnDesktop, () => _config, OpenLaunchpad, EditConfig);
        }) { IsChecked = _config.ShowMenuBar },

        new("Barra de menú solo en el escritorio", () =>
        {
            _config.MenuBarOnlyOnDesktop = !_config.MenuBarOnlyOnDesktop;
            _config.Save();
            TopBar.Apply(_config.ShowMenuBar, _config.MenuBarOnlyOnDesktop, () => _config, OpenLaunchpad, EditConfig);
        }) { IsChecked = _config.MenuBarOnlyOnDesktop },

        new("La tecla Windows abre el Launchpad", () =>
        {
            _config.LaunchpadOnWinKey = !_config.LaunchpadOnWinKey;
            _config.Save();
            ApplyWinKeySetting();
        }) { IsChecked = _config.LaunchpadOnWinKey },

        MenuEntry.Separator(),
        new("Abrir el Launchpad", OpenLaunchpad),
        new("Editar apps fijadas…", EditConfig),
        new("Recargar", LoadConfig),
        MenuEntry.Separator(),
        new("Salir de CDock", () => Application.Current.Shutdown()),
    ];

    /// <summary>Opens a menu above an icon (or the dock), clear of a magnified icon.</summary>
    private void ShowMenu(List<MenuEntry> entries, FrameworkElement anchor, double grownBy = 0)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var left = anchor.PointToScreen(new Point(0, 0)).X / scale;
        var top = Panel.PointToScreen(new Point(0, 0)).Y / scale - grownBy;
        DockMenu.Show(entries, new Rect(left, top, anchor.ActualWidth, anchor.ActualHeight));
    }

    private static void ShowInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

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

        for (var i = 0; i < _views.Count; i++)
        {
            var view = _views[i];
            view.Target = TargetScale(i, view);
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

            if (view.UpdatePresence()) busy = true;
            ApplySize(view, size);

            view.Lift.Y = -BounceLift(view.Item) * size;
            if (view.Lift.Y != 0 || _bounces.ContainsKey(view.Item.Key)) busy = true;
        }
        // Icons going away: they shrink, then leave the dock.
        foreach (var view in _leaving.ToList())
        {
            if (view.UpdatePresence())
            {
                busy = true;
            }
            else
            {
                _leaving.Remove(view);
                AppsPanel.Children.Remove(view.Button);
                continue;
            }
            view.Current += (1 - view.Current) * 0.35;
            ApplySize(view, size);
        }

        // Bounces of icons that left the dock.
        foreach (var key in _bounces.Keys.Where(k => _views.All(v => v.Item.Key != k)).ToList()) _bounces.Remove(key);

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

    /// <summary>
    /// Icons near the mouse grow, the nearest the most, fading out over a few icons.
    /// Distances use where the icons sit when nothing is magnified (the dock is centered, so the mouse is
    /// measured from the center): measuring the moving icons instead made the sizes chase each other forever.
    /// </summary>
    private double TargetScale(int index, IconView view)
    {
        if (DockMenu.IsOpen || WindowPreview.OpenFor is not null) return view.Current; // hold still, like the Mac
        if (!_hovering || _config.Magnification <= 1) return 1;

        var slot = _config.IconSize + 6; // icon plus its margins
        var center = (index + 0.5) * slot - _views.Count * slot / 2.0;
        var closeness = Math.Max(0, 1 - Math.Abs(_mouseX - center) / (_config.IconSize * MagnifyReach));
        return 1 + (_config.Magnification - 1) * (1 - Math.Cos(Math.PI * closeness)) / 2;
    }

    /// <summary>
    /// How high (in icon heights) a launching icon is right now. Each hop rises fast and falls back like
    /// something thrown; it keeps hopping until the app shows a window (finishing the hop it's in),
    /// or gives up after a while.
    /// </summary>
    private double BounceLift(DockItem item)
    {
        if (!_bounces.TryGetValue(item.Key, out var bounce)) return 0;

        var elapsed = (DateTime.Now - bounce.Start).TotalMilliseconds;
        if (bounce.StopAt is null && ((item.IsRunning && elapsed > BouncePeriod) || elapsed > 8000))
            bounce.StopAt = Math.Ceiling(elapsed / BouncePeriod) * BouncePeriod;
        if (elapsed >= bounce.StopAt)
        {
            _bounces.Remove(item.Key);
            return 0;
        }

        var phase = elapsed % BouncePeriod / BouncePeriod;
        return BounceHeight * 4 * phase * (1 - phase);
    }

    private const double BounceHeight = 0.5;
    private const double BouncePeriod = 650;
    private readonly Dictionary<string, Bounce> _bounces = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Bounce(DateTime start)
    {
        public DateTime Start { get; } = start;
        public double? StopAt { get; set; }
    }

    /// <summary>
    /// Every 50 ms: checks where the mouse really is (mouse events can be missed when windows move under it),
    /// opens or closes window previews, and slides the dock in or out when auto-hide is on.
    /// </summary>
    private void OnTick()
    {
        GetCursorPos(out var cursor);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var mouse = new Point(cursor.X / scale, cursor.Y / scale);

        var overDock = ScreenRect(Panel, extraTop: _config.IconSize * (_config.Magnification - 1)).Contains(mouse);
        if (!overDock && _hovering)
        {
            _hovering = false;
            StartAnimating();
        }

        UpdatePreview(mouse, overDock);

        double target;
        if (!_config.AutoHide)
        {
            target = 0;
        }
        else
        {
            var atBottomEdge = cursor.Y >= GetSystemMetrics(SM_CYSCREEN) - 2;
            if (atBottomEdge || overDock || DockMenu.IsOpen || WindowPreview.OpenFor is not null) _lastActive = DateTime.Now;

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

    /// <summary>
    /// Resting on an app with several windows shows a live picture of each to pick from.
    /// They close the moment the mouse is no longer on them. Before the mouse first reaches them,
    /// the icon and the small gap between icon and previews count too, so it can travel up.
    /// </summary>
    private void UpdatePreview(Point mouse, bool overDock)
    {
        var hovered = overDock && !DockMenu.IsOpen
            ? _views.FirstOrDefault(v => ScreenRect(v.Button, extraTop: _config.IconSize * (v.Current - 1)).Contains(mouse))
            : null;

        if (hovered != _previewCandidate)
        {
            _previewCandidate = hovered;
            _candidateSince = DateTime.Now;
        }

        // After previews close, resting on the same icon doesn't reopen them until the mouse leaves it.
        if (hovered?.Item.Key != _previewSuppressedFor) _previewSuppressedFor = null;

        var openFor = WindowPreview.OpenFor;
        if (hovered is { Item.Windows.Count: >= 2 } && openFor != hovered.Item.Key && hovered.Item.Key != _previewSuppressedFor
            && DateTime.Now - _candidateSince > TimeSpan.FromMilliseconds(350))
        {
            _previewAnchor = ScreenRect(hovered.Button, extraTop: _config.IconSize * (hovered.Current - 1));
            WindowPreview.Show(hovered.Item, IconFor(hovered.Item), _previewAnchor);
            _previewEntered = false;
            return;
        }

        if (openFor is null) return;

        var bounds = WindowPreview.Bounds;
        var onPreview = bounds.Contains(mouse);
        if (onPreview) _previewEntered = true;

        var gap = new Rect(bounds.Left, bounds.Bottom, bounds.Width, Math.Max(0, _previewAnchor.Top - bounds.Bottom + 4));
        var travellingUp = !_previewEntered && (hovered?.Item.Key == openFor || gap.Contains(mouse));
        if (onPreview || travellingUp || DockMenu.IsOpen) return;

        WindowPreview.CloseCurrent();
        if (hovered?.Item.Key == openFor) _previewSuppressedFor = openFor;
        StartAnimating();
    }
    /// <summary>An element's rectangle on screen, in DIPs, optionally stretched upward (for magnified icons).</summary>
    private Rect ScreenRect(FrameworkElement element, double extraTop = 0)
    {
        if (!element.IsLoaded || PresentationSource.FromVisual(element) is null) return Rect.Empty;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = element.PointToScreen(new Point(0, 0));
        return new Rect(origin.X / scale, origin.Y / scale - extraTop, element.ActualWidth, element.ActualHeight + extraTop);
    }
    /// <summary>An icon's size, room and opacity: magnified (Current) and arriving or leaving (Presence).</summary>
    private static void ApplySize(IconView view, double size)
    {
        var presence = view.Presence;
        view.Button.Width = size * view.Current * presence;
        view.Button.Margin = new Thickness(3 * presence, 0, 3 * presence, 0);
        view.Button.Opacity = presence;
        view.Scale.ScaleX = view.Scale.ScaleY = view.Current * presence;
    }

    private sealed class IconView(DockItem item, Button button, ScaleTransform scale, TranslateTransform lift)
    {
        private const double PresenceMs = 300;
        private double _from = 1, _to = 1;
        private long _start;

        public DockItem Item { get; set; } = item;
        public Button Button { get; } = button;
        public ScaleTransform Scale { get; } = scale;
        public TranslateTransform Lift { get; } = lift;
        public Ellipse Dot { get; init; } = new();
        public double Current { get; set; } = 1;
        public double Target { get; set; } = 1;

        /// <summary>1 when the icon is in the dock; 0 when it has no room at all (arriving or leaving).</summary>
        public double Presence { get; set; } = 1;

        /// <summary>Starts growing in (1) or shrinking away (0).</summary>
        public void Show(double to)
        {
            _from = Presence;
            _to = to;
            _start = Environment.TickCount64;
        }

        /// <summary>Moves Presence along on the clock; false once it has arrived.</summary>
        public bool UpdatePresence()
        {
            var t = Math.Min(1, (Environment.TickCount64 - _start) / PresenceMs);
            var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            Presence = _from + (_to - _from) * eased;
            return t < 1;
        }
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
