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

namespace CleanDock;

/// <summary>The dock's icons. The frosted glass behind them is <see cref="GlassWindow"/>.</summary>
public partial class MainWindow : Window
{
    /// <summary>Gap between the dock and the bottom of the screen, in DIPs.</summary>
    private const double BottomGap = 6;

    /// <summary>How far from the mouse, in icon widths, the magnification reaches.</summary>
    private const double MagnifyReach = 2.2;

    /// <summary>Height of the row under each icon that holds the "open" dot.</summary>
    private const double DotRow = 7;

    /// <summary>The "open" dot is black (chosen, or automatic on the light theme) instead of white.</summary>
    private bool BlackDot => _config.DotColor == "black" || (_config.DotColor == "auto" && Theme.IsLight);

    private readonly GlassWindow _glass = new();
    private readonly List<IconView> _views = [];
    private readonly List<IconView> _leaving = []; // icons shrinking away
    private static readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    // One dock per screen, all alike. The main one (on the main screen) holds the settings and does what's done
    // once for all: the taskbar, the menu bar, the Windows key, the genie, windows asking for attention.
    private static readonly List<MainWindow> Docks = [];
    private static MainWindow? Main => Docks.FirstOrDefault(d => d._isMain);
    private readonly bool _isMain;
    private ScreenInfo _screen;
    // Normal priority: at the default (Background) a busy animation could starve them, freezing the dock.
    private readonly DispatcherTimer _refreshTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _tickTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };

    private static DockConfig _config = new();

    /// <summary>The settings now in use.</summary>
    internal static DockConfig Config => _config;
    private string _signature = "";
    private Int32Rect _glassRect;
    private int _lastX = int.MinValue, _lastY = int.MinValue;

    // Which screen edge the dock is on: bottom (icons in a row) or left/right (icons in a column).
    private DockEdge _edge = DockEdge.Bottom;
    private bool Horizontal => _edge == DockEdge.Bottom;

    // Magnification state. _mouseX: the mouse along the dock, from its center.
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

    // Window previews, opened by clicking an app with several windows.
    private static MainWindow? _previewOwner; // the dock whose icon opened the previews (there's one per screen)
    private Rect _previewAnchor;
    private bool _previewEntered;

    /// <summary>The main dock, on the main screen; it makes the others.</summary>
    public MainWindow() : this(null)
    {
    }

    private MainWindow(ScreenInfo? screen)
    {
        _isMain = screen is null;
        _screen = screen ?? Screens.Primary;
        Docks.Add(this);
        InitializeComponent();

        // An owned window always sits above its owner, which keeps the icons above the glass.
        // WPF only accepts an owner that has already been shown.
        _glass.Show();
        Owner = _glass;
        if (_isMain)
        {
            // A window minimized from its own button pours into its icon on the dock of its screen.
            Genie.IconFor = hwnd =>
            {
                var dock = DockFor(hwnd);
                var view = dock._views.FirstOrDefault(v => v.Item.Windows.Contains(hwnd));
                if (view is null)
                {
                    dock.Refresh(); // a window that opened since the last look
                    view = dock._views.FirstOrDefault(v => v.Item.Windows.Contains(hwnd));
                }
                if (view is null) return null;
                dock.UseForGenie();
                return dock.IconRect(view.Item);
            };
            Genie.WatchMinimizes();
            Genie.Prepare();

            // A screen plugged in or out, or moved: a dock and a menu bar for each one, in its new place.
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(ScreensChanged);
            SystemParameters.StaticPropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.BeginInvoke(ScreensChanged);
            };
            UseForGenie();
        }

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            if (_isMain)
            {
                WatchAttention(hwnd);
                WatchShortcutsAndExplorer(hwnd);
            }
        };
        SizeChanged += (_, _) => PositionAtBottom();
        Panel.LayoutUpdated += (_, _) => PlaceWindows();

        Panel.MouseMove += (_, e) =>
        {
            _hovering = true;
            var point = e.GetPosition(Root);
            _mouseX = Horizontal ? point.X - Root.ActualWidth / 2 : point.Y - Root.ActualHeight / 2; // from the dock's center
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

        Root.MouseMove += (_, _) => DragIconMove();
        Root.MouseLeftButtonUp += (_, _) => EndDrag();
        Root.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource == Root) EndDrag(); // another window took the mouse (not a button handing it over to start a drag)
        };

        DockMenu.AllClosed += StartAnimating;
        _refreshTimer.Tick += (_, _) => Refresh();
        _tickTimer.Tick += (_, _) => OnTick();
        // On exit the glass closes first and takes this dock (its owned window) with it: then it must not be closed again.
        var glassClosing = false;
        _glass.Closing += (_, _) => glassClosing = true;
        Closed += (_, _) =>
        {
            _refreshTimer.Stop();
            _tickTimer.Stop();
            DockMenu.AllClosed -= StartAnimating;
            if (!glassClosing) _glass.Close(); // a screen's dock that went away with its screen
        };

        if (_isMain)
        {
            Stacks.Changed += StackChanged;
            WinKey.Tapped += OpenLaunchpad;
            WinKey.TabPressed += OpenMissionControl;
            WinKey.ScreenshotPressed += Screenshot.Shortcut;
            Screenshot.Init(() => _config);
            DesktopStacks.Init(() => _config);
            DesktopMenu.Init(() => _config);
            DesktopHide.Init(() => _config);
            DesktopWidgets.Init(() => _config);
            LoadConfig();
        }
        _refreshTimer.Start();
        _tickTimer.Start();
    }

    /// <summary>The dock on the screen a window is on (the main one if that screen has none).</summary>
    private static MainWindow DockFor(IntPtr hwnd)
    {
        var screen = Screens.FromWindow(hwnd);
        return Docks.FirstOrDefault(d => d._screen.Device == screen.Device) ?? Main ?? Docks[0];
    }

    /// <summary>The genie plays just under this dock, so windows pour in behind its icons.</summary>
    private void UseForGenie() => Genie.Below = _glass.Handle;

    /// <summary>Every dock reads the windows again (after pinning an app, emptying the Trash…).</summary>
    private static void RefreshAll(bool force = false)
    {
        foreach (var dock in Docks.ToList()) dock.Refresh(force);
    }

    private static void AnimateAll()
    {
        foreach (var dock in Docks) dock.StartAnimating();
    }

    /// <summary>
    /// A dock for each other screen, if the setting says so; the ones whose screen is gone close.
    /// The main dock always stays, on the main screen.
    /// </summary>
    private static void SyncScreens()
    {
        if (Main is not { } main) return;
        var screens = Screens.All();
        main._screen = screens[0];
        var others = _config.DockOnAllScreens ? screens.Skip(1).ToList() : [];

        foreach (var dock in Docks.Where(d => !d._isMain).ToList())
        {
            if (others.FirstOrDefault(s => s.Device == dock._screen.Device) is { } screen)
            {
                dock._screen = screen;
            }
            else
            {
                Docks.Remove(dock);
                dock.Close();
            }
        }
        foreach (var screen in others.Where(s => Docks.All(d => d._screen.Device != s.Device)))
        {
            var dock = new MainWindow(screen);
            dock.ApplyDockConfig();
            dock.Show();
        }
    }

    /// <summary>The screens changed: the docks and the menu bars follow.</summary>
    private static void ScreensChanged()
    {
        SyncScreens();
        foreach (var dock in Docks)
        {
            dock._lastX = dock._lastY = int.MinValue;
            dock.PositionAtBottom();
        }
        TopBar.SyncScreens();
    }

    private void LoadConfig()
    {
        try
        {
            _config = DockConfig.Load();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Lang.T("No se pudo leer la configuración:", "Couldn't read the settings:") + $"\n{DockConfig.FilePath}\n\n{ex.Message}",
                "CleanDock", MessageBoxButton.OK, MessageBoxImage.Warning);
            _config = new DockConfig();
        }
        ApplyConfig();
    }

    /// <summary>Puts the current settings into effect (after loading them, or as the settings window changes them).</summary>
    private void ApplyConfig()
    {
        Lang.Apply(_config);
        Theme.Apply(_config);
        _glass.SetCorners(_config.DockCorners);
        Genie.Edge = _config.Edge;
        Genie.Style = _config.WindowAnimation;
        Genie.Speed = Genie.SpeedOf(_config.AnimationSpeed);

        if (_config.HideTaskbar) Taskbar.Hide();
        else Taskbar.Restore();
        ApplyWinKeySetting();
        VolumeHud.Enable(_config.VolumeHud);
        ShakeToFind.Enable(_config.ShakeToFind);
        CleanDock.ClipboardHistory.Apply(_config.ClipboardHistory);
        TopBar.Apply(_config.ShowMenuBar, _config.MenuBarOnlyOnDesktop, _config.MenuBarOnAllScreens, () => _config, OpenLaunchpad, OpenSettings);
        TopBar.UpdateGlass();
        DesktopMenu.Enable(_config.DesktopMenu, _config.HideDesktopOnClick);
        if (!_config.HideDesktopOnClick) DesktopHide.Reveal();
        if (_isMain) DesktopWidgets.Apply(_config);
        if (_isMain) DesktopLayout.Enable(_config.KeepDesktopIcons);
        DesktopStacks.Apply(_config);

        _icons.Clear();
        ApplyDockConfig();
        SyncScreens(); // new docks set themselves up as they're made
        foreach (var dock in Docks.Where(d => !d._isMain)) dock.ApplyDockConfig();
    }

    /// <summary>The settings for one dock: its edge, size and icons, from scratch.</summary>
    private void ApplyDockConfig()
    {
        _edge = _config.Edge;
        ApplyLayout();
        _hideOffset = _hideTarget = _slideFrom = 0;
        Refresh(force: true, rebuild: true);
        PositionAtBottom();
    }

    /// <summary>A row along the bottom, or a column on the left or right, with room for magnified icons on the inner side.</summary>
    private void ApplyLayout()
    {
        var depth = 6 + _config.IconSize + DotRow + 1;
        var room = Math.Ceiling(depth + _config.IconSize * (_config.Magnification - 1 + BounceHeight) + 12);
        AppsPanel.Orientation = Horizontal ? Orientation.Horizontal : Orientation.Vertical;

        switch (_edge)
        {
            case DockEdge.Bottom:
                Panel.Padding = new Thickness(6, 6, 6, 1);
                Panel.HorizontalAlignment = HorizontalAlignment.Center;
                Panel.VerticalAlignment = VerticalAlignment.Bottom;
                SizeToContent = SizeToContent.Height;
                Root.Width = double.NaN;
                Root.Height = room;
                break;
            case DockEdge.Left:
            case DockEdge.Right:
                Panel.Padding = _edge == DockEdge.Left ? new Thickness(1, 6, 6, 6) : new Thickness(6, 6, 1, 6);
                Panel.HorizontalAlignment = _edge == DockEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                Panel.VerticalAlignment = VerticalAlignment.Center;
                SizeToContent = SizeToContent.Width;
                Root.Height = double.NaN;
                Root.Width = room;
                break;
        }
        _lastX = _lastY = int.MinValue; // place the windows again
    }

    private void ApplyWinKeySetting()
    {
        WinKey.TakeTap = _config.LaunchpadOnWinKey;
        WinKey.TakeTab = _config.MissionControlOnWinTab;
        WinKey.TakeScreenshots = _config.ScreenshotKeys;
        if (_config.LaunchpadOnWinKey || _config.MissionControlOnWinTab || _config.ScreenshotKeys) WinKey.Install();
        else WinKey.Uninstall();
        ApplySpotlightKey();
        HotCorners.Apply(() => _config.HotCorners, RunHotCorner);
        QuickLook.Enable(_config.QuickLookOnSpace);
    }

    /// <summary>What a hot corner does (the pointer pushed into a corner of a screen).</summary>
    private void RunHotCorner(string action)
    {
        switch (action)
        {
            case "missionControl": OpenMissionControl(); break;
            case "launchpad": OpenLaunchpad(); break;
            case "spotlight": OpenSpotlight(); break;
            case "desktop": HotCorners.ShowDesktop(); break;
            case "notifications": HotCorners.ShowNotifications(); break;
            case "displaySleep": HotCorners.SleepDisplays(); break;
            case "lock": HotCorners.Lock(); break;
            case "quickNote": OpenQuickNoteAtCorner(); break;
        }
    }

    /// <summary>The quick note, opened in the corner of the screen the pointer was pushed into.</summary>
    private static void OpenQuickNoteAtCorner()
    {
        if (QuickNote.IsOpen) return;
        var screen = Screens.AtCursor();
        var work = screen.WorkDip;
        GetCursorPos(out var cursor);
        var p = new Point(cursor.X / Screens.Scale, cursor.Y / Screens.Scale);
        var right = p.X > work.Left + work.Width / 2;
        var bottom = p.Y > work.Top + work.Height / 2;
        QuickNote.Open(new Point(right ? work.Right : work.Left, bottom ? work.Bottom : work.Top), right, bottom);
    }

    private void OpenLaunchpad()
    {
        WindowPreview.CloseCurrent();
        DockMenu.CloseAll();
        MissionControl.CloseAll();
        Launchpad.Toggle(_config, () => RefreshAll(force: true));
    }

    /// <summary>Every window spread out on its screen, to pick one (Windows+Tab, or the Dock menu).</summary>
    private void OpenMissionControl()
    {
        WindowPreview.CloseCurrent();
        DockMenu.CloseAll();
        if (Launchpad.IsOpen) return;
        MissionControl.Toggle(IconForWindow, BringDocksForward);
    }

    /// <summary>The icon of a window's app, as the dock shows it.</summary>
    private ImageSource? IconForWindow(AppWindow window)
    {
        var target = window.AppId is not null ? Shell.AppsFolderPrefix + window.AppId : window.ExePath;
        var item = _views.FirstOrDefault(v => v.Item.Windows.Contains(window.Hwnd))?.Item;
        return item is not null ? IconFor(item) : IconFor(new DockItem { Key = target, Name = "", Target = target });
    }

    /// <summary>The docks stay above Mission Control, like the Mac's.</summary>
    private static void BringDocksForward()
    {
        foreach (var dock in Docks)
        {
            var icons = new WindowInteropHelper(dock).Handle;
            SetWindowPos(dock._glass.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetWindowPos(icons, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    // ---------------------------------------------------------------- Items

    /// <summary>Re-reads the open windows and redraws the icons if anything changed.</summary>
    private void Refresh(bool force = false, bool rebuild = false)
    {
        if (_dragging) return; // the order is the user's until the icon is let go

        var windows = AppWindows.Enumerate();
        _spotCovered = SpotCovered(windows);
        var (pinned, others) = DockItems.Build(_config, windows);
        var items = pinned.Concat(others).ToList();
        if (_isMain) Stacks.Watch(_config.Stacks.Select(s => s.FullPath));
        foreach (var stack in _config.Stacks.DistinctBy(s => s.FullPath.ToLowerInvariant()))
            items.Add(new DockItem { Key = "stack:" + stack.FullPath.ToLowerInvariant(), Name = Stacks.NameOf(stack.FullPath), Target = stack.FullPath, Stack = stack });
        if (_config.TrashInDock)
            items.Add(new DockItem { Key = "trash", Name = Lang.T("Papelera", "Trash"), Target = RecycleBin.Target, IsTrash = true });
        UpdateTrashIcon();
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
        if (Horizontal)
        {
            AppsPanel.MinHeight = _config.IconSize + DotRow;
            AppsPanel.MinWidth = items.Count == 0 ? 120 : 0;
        }
        else
        {
            AppsPanel.MinWidth = _config.IconSize + DotRow;
            AppsPanel.MinHeight = items.Count == 0 ? 120 : 0;
        }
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
            else if (item.IsRunning && old.Values.FirstOrDefault(v => v.Item.Windows.Any(item.Windows.Contains)) is { } same)
            {
                // The same open app under another name (just pinned or unpinned): its icon stays where it is.
                old.Remove(same.Item.Key);
                view = same;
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
            // Icons grow away from the screen edge.
            RenderTransformOrigin = _edge switch { DockEdge.Left => new Point(0, 0.5), DockEdge.Right => new Point(1, 0.5), _ => new Point(0.5, 1) },
            RenderTransform = transforms,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        // A black dot looks smaller than a white one on the glass: it's drawn a little bigger (in the same row).
        var dotSide = BlackDot ? 5.5 : 4;
        var dotGap = 6 - dotSide;
        var dot = new Ellipse
        {
            Width = dotSide,
            Height = dotSide,
            // The dot sits between the icon and the screen edge.
            Margin = _edge switch
            {
                DockEdge.Left => new Thickness(DotRow - 6, 0, dotGap, 0),
                DockEdge.Right => new Thickness(dotGap, 0, DotRow - 6, 0),
                _ => new Thickness(0, dotGap, 0, DotRow - 6),
            },
            Fill = BlackDot ? new SolidColorBrush(Color.FromArgb(0xF0, 0x1A, 0x1A, 0x1C)) : new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
            Stroke = BlackDot ? new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)) : new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)),
            StrokeThickness = 0.5,
            Visibility = item.IsRunning ? Visibility.Visible : Visibility.Hidden,
        };

        var content = new StackPanel { Orientation = Horizontal ? Orientation.Vertical : Orientation.Horizontal };
        if (_edge == DockEdge.Left) content.Children.Add(dot);
        content.Children.Add(image);
        if (_edge != DockEdge.Left) content.Children.Add(dot);

        var button = new Button
        {
            Style = (Style)FindResource("DockButton"),
            Content = content,
        };
        if (Horizontal)
        {
            content.VerticalAlignment = VerticalAlignment.Bottom;
            button.Width = size;
            button.VerticalAlignment = VerticalAlignment.Bottom;
        }
        else
        {
            content.HorizontalAlignment = _edge == DockEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            button.Height = size;
            button.HorizontalAlignment = content.HorizontalAlignment;
        }

        var view = new IconView(item, button, scale, bounce) { Dot = dot, Image = image };
        button.RenderTransform = view.Shift;
        if (item.IsTrash) AcceptDrops(view);
        else if (!item.IsStack) AllowDragging(view);
        button.Click += (_, _) =>
        {
            if (_dragMoved)
            {
                _dragMoved = false; // the end of a drag, not a click
                return;
            }
            MissionControl.CloseAll(giveFocusBack: false); // the dock works over Mission Control, which steps aside
            if (view.Item.Stack is { } stack)
            {
                WindowPreview.CloseCurrent();
                // A second click closes it (the press already did): it doesn't open again.
                if (!StackView.JustClosed(view.Item.Key))
                    StackView.Show(stack, view.Item.Key, MenuAnchor(button, _config.IconSize * (view.Current - 1)), _edge);
                StartAnimating();
                return;
            }
            var wasOpen = WindowPreview.OpenFor == view.Item.Key && _previewOwner == this;
            WindowPreview.CloseCurrent();
            // An app with several windows shows them all to pick one; clicking again closes them.
            if (!view.Item.IsTrash && view.Item.Windows.Count >= 2)
            {
                if (!wasOpen) ShowPreview(view);
                StartAnimating();
                return;
            }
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
        if (item.IsTrash) return RecycleBin.Icon(_trashFull);
        if (item.Stack is { } stack) return Stacks.Icon(stack);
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
        if (item.IsTrash)
        {
            RecycleBin.Open();
            return;
        }
        if (!item.IsRunning)
        {
            Launch(item);
            return;
        }

        var foreground = AppWindows.Foreground();
        UseForGenie(); // into (or out of) the icon on this dock, the one clicked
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
        if (view is not null && AppWindows.IsMinimized(hwnd))
        {
            UseForGenie();
            Genie.Restore(hwnd, IconRect(view.Item));
        }
        else
        {
            AppWindows.Activate(hwnd);
        }
    }

    /// <summary>Where an item's icon is on screen, in pixels (as currently magnified).</summary>
    private Int32Rect IconRect(DockItem item)
    {
        var view = _views.FirstOrDefault(v => v.Item.Key == item.Key);
        if (view is null) return default;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var button = ScreenRect(view.Button);
        var side = _config.IconSize * view.Current;
        var icon = _edge switch
        {
            DockEdge.Left => new Rect(button.X + DotRow, button.Y, side, button.Height),
            DockEdge.Right => new Rect(button.Right - DotRow - side, button.Y, side, button.Height),
            _ => new Rect(button.X, button.Bottom - DotRow - side, button.Width, side),
        };
        return new Int32Rect((int)Math.Round(icon.X * scale), (int)Math.Round(icon.Y * scale),
            (int)Math.Round(icon.Width * scale), (int)Math.Round(icon.Height * scale));
    }

    private void Launch(DockItem item)
    {
        // Like the Mac, the icon bounces until the app has opened.
        if (!item.IsRunning)
        {
            _bounces[item.Key] = new Bounce(DateTime.Now); // on every screen's dock
            AnimateAll();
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
            MessageBox.Show(Lang.T($"No se pudo abrir «{item.Name}»:", $"Couldn't open “{item.Name}”:") + $"\n{item.Target}\n\n{ex.Message}",
                "CleanDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TogglePin(DockItem item)
    {
        if (item.Pin is not null) _config.Apps.Remove(item.Pin);
        else _config.Apps.Add(new PinnedApp { Name = item.Name, Path = item.Target, Arguments = item.Arguments });

        _config.Save();
        RefreshAll(force: true);
    }

    // ---------------------------------------------------------------- Dragging icons

    private IconView? _pressed;   // the icon the mouse went down on
    private Point _pressPoint;    // where, on screen in DIPs
    private IconView? _dragView;  // the icon being dragged
    private bool _dragging;
    private bool _dragMoved;      // a drag just ended: the button's click that may follow isn't a click
    private bool _dragOut;        // pulled out of the dock
    private DragGhost? _ghost;
    private List<string> _orderBefore = [];

    /// <summary>
    /// Like the Mac: drag an icon along the dock to move it (the others make room), and an open app that isn't
    /// kept in the dock is kept where it's dropped. Drag a kept app out of the dock and let go to remove it.
    /// </summary>
    private void AllowDragging(IconView view)
    {
        var button = view.Button;
        button.PreviewMouseLeftButtonDown += (_, _) =>
        {
            // About to minimize an app in front: its pictures are taken now, on the press, so the click finds
            // them ready and the animation starts at once.
            if (view.Item is { IsRunning: true, IsTrash: false } item && item.Windows.Contains(AppWindows.Foreground()) && !AppWindows.IsMinimized(AppWindows.Foreground()))
                Genie.PrepareMinimize(item.Windows.Where(h => !AppWindows.IsMinimized(h)));
            _pressed = view;
            _pressPoint = MouseDip();
            _dragMoved = false;
        };
        button.PreviewMouseMove += (_, e) =>
        {
            if (_dragging || _pressed != view || e.LeftButton != MouseButtonState.Pressed) return;
            var now = MouseDip();
            if (Math.Abs(now.X - _pressPoint.X) + Math.Abs(now.Y - _pressPoint.Y) > 6) StartDrag(view);
        };
        button.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (!_dragging) _pressed = null;
        };
    }

    private Point MouseDip()
    {
        GetCursorPos(out var cursor);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new Point(cursor.X / scale, cursor.Y / scale);
    }

    private void StartDrag(IconView view)
    {
        _dragging = true;
        _dragMoved = true;
        _dragView = view;
        _dragOut = false;
        _orderBefore = _views.Select(v => v.Item.Key).ToList();
        WindowPreview.CloseCurrent();
        DockMenu.CloseAll();

        // The icon lifts off into a window of its own; its place in the dock stays, empty, and moves with it.
        _ghost = new DragGhost(view.Image.Source, _config.IconSize * Math.Max(1, view.Current));
        _ghost.MoveTo(MouseDip());
        _ghost.Show();
        view.Image.Opacity = 0;
        view.Dot.Opacity = 0;
        Mouse.Capture(Root); // the mouse is ours wherever it goes, until it's let go
        DragIconMove();
    }

    private void DragIconMove()
    {
        if (!_dragging || _dragView is not { } view) return;
        var mouse = MouseDip();
        _ghost?.MoveTo(mouse);

        // Out of the dock: far enough away from it, towards the screen or off its ends.
        var size = _config.IconSize;
        var zone = ScreenRect(Panel);
        zone.Inflate(size * 0.8, size * 0.8);
        _dragOut = !zone.Contains(mouse);
        _ghost?.SetRemoving(_dragOut && view.Item.Pin is not null);

        var root = ScreenRect(Root);
        _hovering = !_dragOut;
        _mouseX = Horizontal ? mouse.X - (root.Left + root.Width / 2) : mouse.Y - (root.Top + root.Height / 2);
        if (!_dragOut) MoveSlot(view);
        StartAnimating();
    }

    /// <summary>Moves the dragged icon's empty place to under the mouse; the icons in between glide aside.</summary>
    private void MoveSlot(IconView view)
    {
        var slot = _config.IconSize + 6;
        var total = _views.Count * slot + TotalGap();
        // Kept apps come first: the dragged one goes among them (an open app joins them where it's dropped).
        var kept = _views.Count(v => v != view && v.Item.Pin is not null);
        var to = Math.Clamp((int)Math.Floor((_mouseX + total / 2) / slot), 0, kept);
        var from = _views.IndexOf(view);
        if (to == from) return;

        _views.RemoveAt(from);
        _views.Insert(to, view);
        // The icons it passed slide over by one place, starting from where they were.
        var step = from < to ? slot : -slot;
        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
        {
            if (_views[i] == view) continue;
            if (Horizontal) _views[i].Shift.X += step;
            else _views[i].Shift.Y += step;
        }

        AppsPanel.Children.Remove(view.Button);
        var next = to + 1 < _views.Count ? AppsPanel.Children.IndexOf(_views[to + 1].Button) : -1;
        if (next >= 0) AppsPanel.Children.Insert(next, view.Button);
        else AppsPanel.Children.Insert(AppsPanel.Children.IndexOf(_views[to - 1].Button) + 1, view.Button);
    }

    /// <summary>An icon's step aside fades out; true while it's still moving.</summary>
    private static bool EaseShift(IconView view)
    {
        var moving = false;
        if (Math.Abs(view.Shift.X) > 0.3) { view.Shift.X *= 0.72; moving = true; } else view.Shift.X = 0;
        if (Math.Abs(view.Shift.Y) > 0.3) { view.Shift.Y *= 0.72; moving = true; } else view.Shift.Y = 0;
        return moving;
    }

    private void EndDrag()
    {
        if (!_dragging || _dragView is not { } view) return;
        _dragging = false;
        _pressed = null;
        _dragView = null;
        if (Mouse.Captured == Root) Mouse.Capture(null);
        var ghost = _ghost;
        _ghost = null;

        void Land()
        {
            view.Image.Opacity = 1;
            view.Dot.Opacity = 1;
        }

        if (_dragOut && view.Item.Pin is { } pin)
        {
            // Let go outside the dock: out it goes, in a puff.
            ghost?.Poof();
            _config.Apps.Remove(pin);
            _config.Save();
            RefreshAll(force: true);
            if (_views.Contains(view)) Land(); // still open: it stays, as an open app
            return;
        }

        if (!_dragOut)
        {
            if (view.Item.Pin is null)
            {
                // An open app dropped in the dock is kept there, where it was dropped.
                var at = Math.Min(_views.IndexOf(view), _config.Apps.Count);
                _config.Apps.Insert(at, new PinnedApp { Name = view.Item.Name, Path = view.Item.Target, Arguments = view.Item.Arguments });
                _config.Save();
            }
            else if (!_views.Select(v => v.Item.Key).SequenceEqual(_orderBefore))
            {
                _config.Apps = _views.Where(v => v.Item.Pin is not null).Select(v => v.Item.Pin!).ToList();
                _config.Save();
            }
        }
        // Read again from the settings: the new order, or (an app that isn.t kept, let go outside) the old one.
        RefreshAll(force: true);
        UpdateLayout();
        if (ghost is not null) ghost.FlyTo(IconRectDip(view), Land);
        else Land();
        StartAnimating();
    }

    /// <summary>Where an icon is on screen, in DIPs.</summary>
    private Rect IconRectDip(IconView view)
    {
        var px = IconRect(view.Item);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new Rect(px.X / scale, px.Y / scale, px.Width / scale, px.Height / scale);
    }

    // ---------------------------------------------------------------- The Trash

    /// <summary>The extra room between the apps and the Trash.</summary>
    private const double TrashGap = 8;

    /// <summary>The extra room where a separator line is drawn.</summary>
    private const double SeparatorGap = 14;

    /// <summary>
    /// Extra room before an icon: before the first folder or the Trash, and (with "all") before the first open
    /// app that isn't kept, after the kept ones. Where a line is chosen, a little more, with the line in it.
    /// </summary>
    private double GapBefore(IconView view)
    {
        var lines = _config.Separators;
        if (view.Item.IsRightSide)
            return _views.FirstOrDefault(v => v.Item.IsRightSide) == view ? (lines == "none" ? TrashGap : SeparatorGap) : 0;
        if (lines != "all" || view.Item.Pin is not null) return 0;
        var index = _views.IndexOf(view);
        return index > 0 && _views[index - 1].Item.Pin is not null && !_views[index - 1].Item.IsRightSide ? SeparatorGap : 0;
    }

    private double TotalGap() => _views.Sum(GapBefore);

    /// <summary>
    /// The line, drawn in the room before the icon (outside the button, which doesn't clip): as tall as most of an
    /// icon, across the dock, fading in and out with the icon.
    /// </summary>
    private void ShowSeparator(IconView view, bool on, double size)
    {
        if (!on)
        {
            if (view.Separator is { } old) old.Visibility = Visibility.Collapsed;
            return;
        }
        if (view.Separator is null)
        {
            view.Separator = new Border { IsHitTestVisible = false, CornerRadius = new CornerRadius(0.5) };
            if (view.Button.Content is FrameworkElement content && view.Button.Content is not Grid)
            {
                view.Button.Content = null;
                var holder = new Grid { ClipToBounds = false };
                holder.Children.Add(content);
                holder.Children.Add(view.Separator);
                view.Button.Content = holder;
            }
        }
        var line = view.Separator;
        line.Visibility = Visibility.Visible;
        line.Background = new SolidColorBrush(Theme.IsLight ? Color.FromArgb(0x40, 0, 0, 0) : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        var length = size * 0.78;
        var middle = SeparatorGap / 2 + 3 + 0.5; // from the icon's edge back to the middle of the room
        var dotRoom = DotRow - 6 + 6; // the running dot's row stays clear
        if (Horizontal)
        {
            line.Width = 1;
            line.Height = length;
            line.HorizontalAlignment = HorizontalAlignment.Left;
            line.VerticalAlignment = VerticalAlignment.Bottom;
            line.Margin = new Thickness(-middle, 0, 0, dotRoom + (size - length) / 2);
        }
        else
        {
            line.Height = 1;
            line.Width = length;
            line.VerticalAlignment = VerticalAlignment.Top;
            line.HorizontalAlignment = _edge == DockEdge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            line.Margin = _edge == DockEdge.Left
                ? new Thickness(dotRoom + (size - length) / 2, -middle, 0, 0)
                : new Thickness(0, -middle, dotRoom + (size - length) / 2, 0);
        }
    }

    /// <summary>Whether a window (not minimized) covers where this dock sits on its screen; read with the windows.</summary>
    private bool _spotCovered;

    /// <summary>
    /// "Always show it on the desktop", screen by screen like the menu bar: the dock stays up while nothing covers
    /// its spot (the band along its edge of its own screen), whichever screen has the keyboard. Visible frames,
    /// without Windows' invisible resize borders, so a window snapped just above doesn't count.
    /// </summary>
    private bool SpotCovered(List<AppWindow> windows)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var depth = (int)Math.Ceiling(((Horizontal ? Panel.ActualHeight : Panel.ActualWidth) + BottomGap) * dpi);
        var b = _screen.Bounds;
        var (left, top, right, bottom) = _edge switch
        {
            DockEdge.Left => (b.X, b.Y, b.X + depth, b.Y + b.Height),
            DockEdge.Right => (b.X + b.Width - depth, b.Y, b.X + b.Width, b.Y + b.Height),
            _ => (b.X, b.Y + b.Height - depth, b.X + b.Width, b.Y + b.Height),
        };
        foreach (var window in windows)
        {
            if (AppWindows.IsMinimized(window.Hwnd)) continue;
            if (DwmGetWindowAttribute(window.Hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<FullRect>()) != 0
                && !GetWindowRect(window.Hwnd, out r)) continue;
            if (r.Left < right && r.Right > left && r.Top < bottom && r.Bottom > top) return true;
        }
        return false;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out FullRect value, int size);
    private const double TrashHopMs = 420;
    private bool _trashFull;
    private bool _trashDragOver;
    /// <summary>When an icon started a small hop: the Trash as files land on it, a stack as a download lands in it.</summary>
    private readonly Dictionary<string, long> _hops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How high (in icon heights) an icon is in its hop.</summary>
    private double HopLift(string key)
    {
        if (!_hops.TryGetValue(key, out var start)) return 0;
        var t = (Environment.TickCount64 - start) / TrashHopMs;
        if (t >= 1)
        {
            _hops.Remove(key);
            return 0;
        }
        return 0.22 * Math.Sin(Math.PI * t) * (1 - 0.3 * t);
    }

    /// <summary>Empty or full, like the Recycle Bin on the desktop.</summary>
    private void UpdateTrashIcon()
    {
        var full = _config.TrashInDock && RecycleBin.IsFull;
        if (full == _trashFull) return;
        _trashFull = full;
        if (_views.FirstOrDefault(v => v.Item.IsTrash) is { } view) view.Image.Source = RecycleBin.Icon(full);
    }

    private List<MenuEntry> BuildTrashMenu()
    {
        RecycleBin.Recheck();
        var empty = Lang.T("Vaciar papelera…", "Empty Trash…");
        return
        [
            new(Lang.T("Abrir", "Open"), RecycleBin.Open),
            MenuEntry.Separator(),
            RecycleBin.IsFull ? new(empty, EmptyTrash) : new(empty), // dimmed when there's nothing in it
            MenuEntry.Separator(),
            new("Dock") { Children = BuildDockMenu() },
        ];
    }

    /// <summary>Like the Mac: it asks first, since there's no taking it back.</summary>
    private void EmptyTrash()
    {
        DockMenu.CloseAll();
        ConfirmDialog.Ask(
            Lang.T("¿Seguro que quieres eliminar para siempre los elementos de la papelera?", "Are you sure you want to permanently erase the items in the Trash?"),
            _ => Lang.T("No se puede deshacer.", "You can't undo this action."),
            Lang.T("Vaciar papelera", "Empty Trash"), "\uE74D", 0,
            () => RecycleBin.Empty(() => Dispatcher.BeginInvoke(() => RefreshAll())));
    }

    /// <summary>Files and folders dropped on the Trash go to the Recycle Bin (they can be taken back out).</summary>
    private void AcceptDrops(IconView view)
    {
        var button = view.Button;
        button.AllowDrop = true;
        void Over(object sender, DragEventArgs e)
        {
            var files = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = files ? DragDropEffects.Move : DragDropEffects.None;
            view.Image.Opacity = files ? 0.6 : 1; // it darkens under the files, like the Mac's
            if (_trashDragOver != files)
            {
                _trashDragOver = files; // and opens up a little to take them
                StartAnimating();
            }
            e.Handled = true;
        }
        button.DragEnter += Over;
        button.DragOver += Over;
        button.DragLeave += (_, _) =>
        {
            view.Image.Opacity = 1;
            _trashDragOver = false;
            StartAnimating();
        };
        button.Drop += (_, e) =>
        {
            view.Image.Opacity = 1;
            _trashDragOver = false;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            {
                if (_config.TrashSound) Sounds.Crumple();
                _hops["trash"] = Environment.TickCount64; // a small hop as the files land
                StartAnimating();
                RecycleBin.Send(paths, () => Dispatcher.BeginInvoke(() => RefreshAll()));
            }
            // Nothing for the program the files came from to do: a "move" would have it delete them itself, for good.
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        };
    }

    // ---------------------------------------------------------------- Stacks

    /// <summary>A stack's folder changed: its piled-up icon follows, and it hops if a file (a download) just landed.</summary>
    private static void StackChanged(string folder, bool arrived)
    {
        foreach (var dock in Docks)
            foreach (var view in dock._views.Where(v => v.Item.Stack is { } s && string.Equals(s.FullPath, folder, StringComparison.OrdinalIgnoreCase)))
            {
                view.Image.Source = dock.IconFor(view.Item);
                if (!arrived) continue;
                dock._hops[view.Item.Key] = Environment.TickCount64;
                dock.StartAnimating();
            }
    }

    /// <summary>After a change of order or look: every stack's icon again.</summary>
    private static void UpdateStackIcons()
    {
        Stacks.ForgetIcons();
        foreach (var dock in Docks)
            foreach (var view in dock._views.Where(v => v.Item.IsStack)) view.Image.Source = dock.IconFor(view.Item);
    }

    /// <summary>Like the Mac's: how to sort it, how it looks in the dock, how it opens; open the folder, or take it away.</summary>
    private List<MenuEntry> BuildStackMenu(DockItem item, StackFolder stack)
    {
        MenuEntry Choice(string text, string value, string current, Action<string> set) =>
            new(text, () =>
            {
                set(value);
                _config.Save();
                UpdateStackIcons();
            }) { IsChecked = value == current };

        return
        [
            new(Lang.T($"Abrir «{item.Name}»", $"Open “{item.Name}”"), () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{stack.FullPath}\"") { UseShellExecute = true })),
            MenuEntry.Separator(),
            new(Lang.T("Ordenar por", "Sort By"))
            {
                Children =
                [
                    Choice(Lang.T("Nombre", "Name"), "name", stack.Sort, v => stack.Sort = v),
                    Choice(Lang.T("Fecha de incorporación", "Date Added"), "added", stack.Sort, v => stack.Sort = v),
                    Choice(Lang.T("Fecha de modificación", "Date Modified"), "modified", stack.Sort, v => stack.Sort = v),
                    Choice(Lang.T("Tipo", "Kind"), "kind", stack.Sort, v => stack.Sort = v),
                ],
            },
            new(Lang.T("Mostrar como", "Display As"))
            {
                Children =
                [
                    Choice(Lang.T("Icono de la carpeta", "Folder"), "folder", stack.Display, v => stack.Display = v),
                    Choice(Lang.T("Últimos archivos", "Stack"), "stack", stack.Display, v => stack.Display = v),
                ],
            },
            new(Lang.T("Ver contenido como", "View Content As"))
            {
                Children =
                [
                    Choice(Lang.T("Abanico", "Fan"), "fan", stack.View, v => stack.View = v),
                    Choice(Lang.T("Cuadrícula", "Grid"), "grid", stack.View, v => stack.View = v),
                    Choice(Lang.T("Automático", "Automatic"), "auto", stack.View, v => stack.View = v),
                ],
            },
            MenuEntry.Separator(),
            new(Lang.T("Opciones", "Options"))
            {
                Children =
                [
                    new(Lang.T("Quitar del Dock", "Remove from Dock"), () =>
                    {
                        _config.Stacks.Remove(stack);
                        _config.Save();
                        RefreshAll(force: true);
                    }),
                    new(Lang.T("Mostrar en el Explorador", "Show in File Explorer"), () => ShowInExplorer(stack.FullPath)),
                ],
            },
            MenuEntry.Separator(),
            new("Dock") { Children = BuildDockMenu() },
        ];
    }

    // ---------------------------------------------------------------- Menus

    /// <summary>Mac-style app menu: its windows to pick from, then options, open and quit.</summary>
    private List<MenuEntry> BuildItemMenu(DockItem item)
    {
        if (item.IsTrash) return BuildTrashMenu();
        if (item.Stack is { } stack) return BuildStackMenu(item, stack);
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

            // Its own volume, if it has sound open (like a line of Windows' volume mixer).
            if (AppVolume.Of(item.Windows.Select(AppWindows.ExePathOf).Append(item.Target).OfType<string>()) is { } sound)
            {
                var speaker = new System.Windows.Controls.TextBlock
                {
                    Text = "\uE767",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = Theme.Brush(Theme.TextColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                };
                var slider = new VolumeSlider(sound.Muted ? 0 : sound.Level, 170);
                slider.ValueChanged += value => AppVolume.Set(sound.ExePath, (float)value);
                var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                row.Children.Add(speaker);
                row.Children.Add(slider);
                entries.Add(new MenuEntry("") { Content = row });
                entries.Add(MenuEntry.Separator());
            }
        }

        var options = new List<MenuEntry>
        {
            new(Lang.T("Mantener en el Dock", "Keep in Dock"), () => TogglePin(item)) { IsChecked = item.Pin is not null },
        };
        if (File.Exists(item.Target) || Directory.Exists(item.Target))
            options.Add(new MenuEntry(Lang.T("Mostrar en el Explorador", "Show in File Explorer"), () => ShowInExplorer(item.Target)));
        entries.Add(new MenuEntry(Lang.T("Opciones", "Options")) { Children = options });

        entries.Add(new MenuEntry(item.IsRunning ? Lang.T("Nueva ventana", "New Window") : Lang.T("Abrir", "Open"), () => Launch(item)));

        if (item.IsRunning)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(new MenuEntry(Lang.T($"Cerrar {item.Name}", $"Close {item.Name}"), () => item.Windows.ForEach(AppWindows.Close)));
        }

        // The dock's own options (and quitting CleanDock), reachable from any icon.
        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry("Dock") { Children = BuildDockMenu() });

        return entries;
    }

    /// <summary>
    /// The dock's own menu, from a right-click on its edges: kept short on purpose. Every option lives in
    /// the settings window, sorted into sections.
    /// </summary>
    private List<MenuEntry> BuildDockMenu() =>
    [
        new(Lang.T("Configuración de CleanDock…", "CleanDock Settings…"), OpenSettings),
        new(Lang.T("Abrir el Launchpad", "Open Launchpad"), OpenLaunchpad),
        new(Lang.T("Abrir Mission Control", "Open Mission Control"), OpenMissionControl),
        MenuEntry.Separator(),
        new(Lang.T("Salir de CleanDock", "Quit CleanDock"), () => Application.Current.Shutdown()),
    ];

    /// <summary>Opens a menu above an icon (or the dock), clear of a magnified icon.</summary>
    private void ShowMenu(List<MenuEntry> entries, FrameworkElement anchor, double grownBy = 0) =>
        DockMenu.ShowBeside(entries, MenuAnchor(anchor, grownBy), _edge);

    /// <summary>The anchor stretched across the dock's depth (plus a magnified icon), so what opens from it clears both.</summary>
    private Rect MenuAnchor(FrameworkElement anchor, double grownBy)
    {
        var item = ScreenRect(anchor);
        var dock = ScreenRect(Panel, grow: grownBy);
        return Horizontal
            ? new Rect(item.Left, dock.Top, item.Width, dock.Height)
            : new Rect(dock.Left, item.Top, dock.Width, item.Height);
    }

    private static void ShowInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    /// <summary>CleanDock's settings window; every change takes effect at once.</summary>
    private void OpenSettings() => OpenSettingsAt("dock");

    private void OpenSettingsAt(string section)
    {
        DockMenu.CloseAll();
        var main = Main ?? this; // the main dock holds the settings for all of them
        SettingsWindow.Open(_config, () =>
        {
            _config.Save();
            main.ApplyConfig();
        }, EditConfig, () =>
        {
            // The file was edited by hand: read it again and reopen where the user was.
            main.LoadConfig();
            main.OpenSettingsAt("advanced");
        }, section);
    }

    private void EditConfig()
    {
        if (!File.Exists(DockConfig.FilePath)) _config.Save();
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{DockConfig.FilePath}\"") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- Layout and animation

    /// <summary>Spans the bottom of its screen's work area; the icons are centered inside.</summary>
    private void PositionAtBottom()
    {
        // Along the whole edge; the icons are centered inside.
        var area = _screen.WorkDip;
        if (Horizontal && Width != area.Width) Width = area.Width;
        if (!Horizontal && Height != area.Height) Height = area.Height;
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

        var area = _screen.WorkDip;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int Px(double dip) => (int)Math.Round(dip * scale);

        var height = Px(ActualHeight);
        var width = Px(ActualWidth);
        var (x, y) = _edge switch
        {
            DockEdge.Left => (Px(area.Left + BottomGap - _hideOffset), Px(area.Top)),
            DockEdge.Right => (Px(area.Right - BottomGap + _hideOffset) - width, Px(area.Top)),
            _ => (Px(area.Left), Px(area.Bottom - BottomGap + _hideOffset) - height),
        };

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
            if (EaseShift(view)) busy = true;

            // Bounces away from the screen edge.
            var lift = BounceLift(view.Item);
            if (lift == 0 && WantsAttention(view.Item)) lift = AttentionLift();
            if (lift == 0 && _hops.ContainsKey(view.Item.Key))
            {
                lift = HopLift(view.Item.Key);
                busy = true;
            }
            lift *= size;
            view.Lift.Y = _edge == DockEdge.Bottom ? -lift : 0;
            view.Lift.X = _edge == DockEdge.Left ? lift : _edge == DockEdge.Right ? -lift : 0;
            if (lift != 0 || _bounces.ContainsKey(view.Item.Key)) busy = true;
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
        var scale = MagnifiedScale(index, view);
        return view.Item.IsTrash && _trashDragOver ? Math.Max(scale, 1) * 1.18 : scale;
    }

    private double MagnifiedScale(int index, IconView view)
    {
        if (DockMenu.IsOpen || WindowPreview.OpenFor is not null) return view.Current; // hold still, like the Mac
        if (!_hovering || _config.Magnification <= 1) return 1;

        var slot = _config.IconSize + 6; // icon plus its margins
        // The Trash sits a little apart from the apps (with a line only if chosen: Diego didn't want one at first).
        var before = 0.0;
        for (var i = 0; i <= index && i < _views.Count; i++) before += GapBefore(_views[i]);
        var center = (index + 0.5) * slot + before - (_views.Count * slot + TotalGap()) / 2.0;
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

    // ---------------------------------------------------------------- Windows asking for attention

    /// <summary>Windows that asked for attention (flashing on the Windows taskbar) and haven't had it yet.</summary>
    private static readonly HashSet<IntPtr> _attention = [];
    private uint _shellHookMessage;

    /// <summary>Windows tells shell hook windows when a window flashes, as it does to the taskbar.</summary>
    private void WatchAttention(IntPtr hwnd)
    {
        _shellHookMessage = RegisterWindowMessage("SHELLHOOK");
        if (_shellHookMessage == 0 || !RegisterShellHookWindow(hwnd)) return;
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr lParam, ref bool _) =>
        {
            if (msg != _shellHookMessage) return IntPtr.Zero;
            switch (wParam.ToInt64())
            {
                case HSHELL_FLASH:
                    if (lParam != IntPtr.Zero && _attention.Add(AppWindows.RootOwner(lParam)))
                    {
                        RefreshAll(); // it may be a window that just opened
                        AnimateAll(); // it hops on every screen's dock
                    }
                    break;
                case HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED:
                    _attention.Remove(AppWindows.RootOwner(lParam));
                    break;
            }
            return IntPtr.Zero;
        });
        Closed += (_, _) => DeregisterShellHookWindow(hwnd);
    }

    /// <summary>
    /// Ctrl+Alt+Esc opens Force Quit (the Mac's is Cmd+Option+Esc). And when Explorer starts again, Windows
    /// tells every window with "TaskbarCreated": the menu bars keep their space again.
    /// </summary>
    private void WatchShortcutsAndExplorer(IntPtr hwnd)
    {
        _mainHwnd = hwnd;
        RegisterHotKey(hwnd, ForceQuitHotKey, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_ESCAPE);
        ApplySpotlightKey();
        var taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // Ctrl+Alt+Shift+R: the watchdog hears it and asks the dock to quit (see Watchdog). In the Store package
        // the watchdog is a script without a keyboard, so there the dock listens for the keys itself.
        var emergency = RegisterWindowMessage(Watchdog.EmergencyMessage);
        if (StorePackage.IsPackaged) RegisterHotKey(hwnd, EmergencyHotKey, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, 'R');
#if DEBUG
        // Only in a development copy: lets a test open the Launchpad (the Windows key ignores simulated keys).
        var testLaunchpad = RegisterWindowMessage("CleanDock.Test.Launchpad");
#endif
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool _) =>
        {
#if DEBUG
            if (testLaunchpad != 0 && msg == testLaunchpad) { OpenLaunchpad(); return IntPtr.Zero; }
#endif
            if ((emergency != 0 && msg == emergency) || (msg == WM_HOTKEY && wParam.ToInt32() == EmergencyHotKey)) Application.Current.Shutdown();
            else if (msg == WM_HOTKEY && wParam.ToInt32() == ForceQuitHotKey) ForceQuit.Open();
            else if (msg == WM_HOTKEY && wParam.ToInt32() == SpotlightHotKey) OpenSpotlight();
            else if (taskbarCreated != 0 && msg == taskbarCreated) Dispatcher.BeginInvoke(TopBar.Recreate);
            return IntPtr.Zero;
        });
        Closed += (_, _) =>
        {
            UnregisterHotKey(hwnd, ForceQuitHotKey);
            UnregisterHotKey(hwnd, SpotlightHotKey);
            UnregisterHotKey(hwnd, EmergencyHotKey);
        };
    }

    private IntPtr _mainHwnd;
    private bool _spotlightKey;

    /// <summary>Alt+Space for Spotlight, if the setting says so (taken from the window menu it usually opens).</summary>
    private void ApplySpotlightKey()
    {
        if (_mainHwnd == IntPtr.Zero) return;
        if (_config.SpotlightOnAltSpace && !_spotlightKey)
            _spotlightKey = RegisterHotKey(_mainHwnd, SpotlightHotKey, MOD_ALT | MOD_NOREPEAT, VK_SPACE);
        else if (!_config.SpotlightOnAltSpace && _spotlightKey)
        {
            UnregisterHotKey(_mainHwnd, SpotlightHotKey);
            _spotlightKey = false;
        }
    }

    private void OpenSpotlight()
    {
        WindowPreview.CloseCurrent();
        MissionControl.CloseAll(giveFocusBack: false);
        if (Launchpad.IsOpen) return;
        Spotlight.Toggle(_config, OpenSettings);
    }

    private const int ForceQuitHotKey = 0xCD01;
    private const int SpotlightHotKey = 0xCD02;
    private const int EmergencyHotKey = 0xCD03;
    private const uint MOD_SHIFT = 0x4;
    private const uint VK_SPACE = 0x20;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1;
    private const uint MOD_CONTROL = 0x2;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_ESCAPE = 0x1B;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    /// <summary>Lets go of windows that got their attention: in front now, or gone.</summary>
    private void ForgetAttended()
    {
        if (_attention.Count == 0) return;
        var front = AppWindows.Foreground();
        _attention.RemoveWhere(h => h == front || !AppWindows.Exists(h));
    }

    private bool WantsAttention(DockItem item) => _attention.Count > 0 && item.Windows.Any(_attention.Contains);

    /// <summary>
    /// Like the Mac: an app that wants attention hops twice, rests a moment, and again, until it's looked at.
    /// </summary>
    private double AttentionLift()
    {
        var elapsed = Environment.TickCount64 % AttentionCycle;
        if (elapsed >= 2 * BouncePeriod) return 0;
        var phase = elapsed % BouncePeriod / BouncePeriod;
        return BounceHeight * 4 * phase * (1 - phase);
    }

    private const double AttentionCycle = 2 * BouncePeriod + 1100;
    private const long HSHELL_WINDOWACTIVATED = 4;
    private const long HSHELL_RUDEAPPACTIVATED = 0x8004;
    private const long HSHELL_FLASH = 0x8006;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(IntPtr hwnd);
    private static readonly Dictionary<string, Bounce> _bounces = new(StringComparer.OrdinalIgnoreCase);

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
        KeepDrawingOverFullScreen();
        GetCursorPos(out var cursor);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var mouse = new Point(cursor.X / scale, cursor.Y / scale);

        var overDock = ScreenRect(Panel, grow: _config.IconSize * (_config.Magnification - 1)).Contains(mouse);
        if (!overDock && _hovering)
        {
            _hovering = false;
            StartAnimating();
        }

        UpdatePreview(mouse, overDock);

        // Something wants attention: hop (the frames stop while it rests between hops) and stay in sight.
        ForgetAttended();
        var attention = _views.Any(v => WantsAttention(v.Item));
        if (attention && AttentionLift() > 0) StartAnimating();

        double target;
        if (!_config.AutoHide)
        {
            target = 0;
        }
        else
        {
            // The edge of this dock's own screen: going down on another screen opens that screen's dock.
            var b = _screen.Bounds;
            var onScreenX = cursor.X >= b.X && cursor.X < b.X + b.Width;
            var onScreenY = cursor.Y >= b.Y && cursor.Y < b.Y + b.Height;
            var atBottomEdge = _edge switch
            {
                DockEdge.Left => onScreenY && cursor.X <= b.X + 1,
                DockEdge.Right => onScreenY && cursor.X >= b.X + b.Width - 2,
                _ => onScreenX && cursor.Y >= b.Y + b.Height - 2,
            };
            // An open menu or preview keeps up only a dock that is up already (the one it came from), not the other screens' docks.
            var holding = _hideTarget == 0 && (DockMenu.IsOpen || (WindowPreview.OpenFor is not null && _previewOwner == this));
            var onDesktop = _config.ShowOnDesktop && !_spotCovered;
            if (atBottomEdge || overDock || attention || holding || _dragging || onDesktop) _lastActive = DateTime.Now;

            var idle = DateTime.Now - _lastActive > TimeSpan.FromMilliseconds(600);
            target = idle ? (Horizontal ? Panel.ActualHeight : Panel.ActualWidth) + BottomGap + 2 : 0;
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

    private bool _software;

    /// <summary>
    /// A game in full screen takes the graphics card for itself, and WPF stops drawing with it: the dock on the
    /// other screen slid up but stayed invisible (Valorant on the main screen, seen by Diego). While a full-screen
    /// app is in front, the dock draws in software, which doesn't need the graphics card; afterwards, back to normal.
    /// </summary>
    private void KeepDrawingOverFullScreen()
    {
        var software = FullScreenAppInFront();
        if (software == _software) return;
        _software = software;
        var mode = software ? RenderMode.SoftwareOnly : RenderMode.Default;
        foreach (var hwnd in new[] { new WindowInteropHelper(this).Handle, _glass.Handle })
            if (hwnd != IntPtr.Zero && HwndSource.FromHwnd(hwnd) is { } source) source.CompositionTarget.RenderMode = mode;
    }

    /// <summary>The window in front (not CleanDock's own, not the desktop) covers a whole screen.</summary>
    private static bool FullScreenAppInFront()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || AppWindows.IsDesktop(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return false;
        var b = Screens.FromWindow(hwnd).Bounds;
        return r.Left <= b.X && r.Top <= b.Y && r.Right >= b.X + b.Width && r.Bottom >= b.Y + b.Height;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out FullRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [StructLayout(LayoutKind.Sequential)]
    private struct FullRect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>A live picture of each of the app's windows, to click the one wanted.</summary>
    private void ShowPreview(IconView view)
    {
        _previewAnchor = ScreenRect(view.Button, grow: _config.IconSize * (view.Current - 1));
        _previewOwner = this; // only this dock keeps an eye on them; the others leave them alone
        WindowPreview.ActivateWindow = ActivateWindow; // a minimized window comes out of this dock's icon
        WindowPreview.Show(view.Item, IconFor(view.Item), _previewAnchor, _edge);
        _previewEntered = false;
    }

    /// <summary>
    /// Previews opened with a click close the moment the mouse is no longer on them. Before the mouse
    /// first reaches them, the icon and the small gap between icon and previews count too, so it can travel up.
    /// </summary>
    private void UpdatePreview(Point mouse, bool overDock)
    {
        var openFor = WindowPreview.OpenFor;
        if (openFor is null || _previewOwner != this) return;

        var hovered = overDock && !DockMenu.IsOpen
            ? _views.FirstOrDefault(v => ScreenRect(v.Button, grow: _config.IconSize * (v.Current - 1)).Contains(mouse))
            : null;

        var bounds = WindowPreview.Bounds;
        var onPreview = bounds.Contains(mouse);
        if (onPreview) _previewEntered = true;

        // The band from the previews down to the bottom of the icon, as wide as the previews: crossed on the way
        // to them. Down to the icon's far edge, so a quick move up can't skip over it between two looks.
        var gap = _edge switch
        {
            DockEdge.Left => new Rect(_previewAnchor.Left, bounds.Top, Math.Max(0, bounds.Left - _previewAnchor.Left), bounds.Height),
            DockEdge.Right => new Rect(bounds.Right, bounds.Top, Math.Max(0, _previewAnchor.Right - bounds.Right), bounds.Height),
            _ => new Rect(bounds.Left, bounds.Bottom, bounds.Width, Math.Max(0, _previewAnchor.Bottom - bounds.Bottom)),
        };
        var travellingUp = !_previewEntered && (hovered?.Item.Key == openFor || gap.Contains(mouse));
        if (onPreview || travellingUp || DockMenu.IsOpen) return;

        WindowPreview.CloseCurrent();
        StartAnimating();
    }
    /// <summary>
    /// An element's rectangle on screen, in DIPs, optionally stretched away from the screen edge
    /// (where magnified icons grow).
    /// </summary>
    private Rect ScreenRect(FrameworkElement element, double grow = 0)
    {
        if (!element.IsLoaded || PresentationSource.FromVisual(element) is null) return Rect.Empty;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = element.PointToScreen(new Point(0, 0));
        var rect = new Rect(origin.X / scale, origin.Y / scale, element.ActualWidth, element.ActualHeight);
        return _edge switch
        {
            DockEdge.Left => new Rect(rect.X, rect.Y, rect.Width + grow, rect.Height),
            DockEdge.Right => new Rect(rect.X - grow, rect.Y, rect.Width + grow, rect.Height),
            _ => new Rect(rect.X, rect.Y - grow, rect.Width, rect.Height + grow),
        };
    }
    /// <summary>An icon's size, room and opacity: magnified (Current) and arriving or leaving (Presence).</summary>
    private void ApplySize(IconView view, double size)
    {
        var presence = view.Presence;
        var gap = GapBefore(view);
        ShowSeparator(view, gap >= SeparatorGap, size);
        if (Horizontal)
        {
            view.Button.Width = size * view.Current * presence;
            view.Button.Margin = new Thickness((3 + gap) * presence, 0, 3 * presence, 0);
        }
        else
        {
            view.Button.Height = size * view.Current * presence;
            view.Button.Margin = new Thickness(0, (3 + gap) * presence, 0, 3 * presence);
        }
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

        /// <summary>A step aside that eases back to nothing: icons making room for a dragged one glide over.</summary>
        public TranslateTransform Shift { get; } = new();
        public Ellipse Dot { get; init; } = new();
        public Border? Separator { get; set; }
        public Image Image { get; init; } = new();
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

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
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
