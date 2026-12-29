using System.Diagnostics;
using System.Globalization;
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

/// <summary>
/// The menu bar across the top of the screen, on frosted glass. Left: CleanDock's logo with the system menu
/// (sleep, restart, shut down...) and the name of the app in front with its menu. Right: Wi-Fi, volume,
/// battery, search and the date and time.
/// It's registered with Windows as an "app bar", so maximized windows stop below it instead of under it,
/// and it steps aside while an app is full screen.
/// </summary>
internal sealed class TopBar : Window
{
    public const double BarHeight = 28;

    // One bar per screen (or only on the main one), all alike; and what they were made with, to make them again.
    private static readonly List<TopBar> Bars = [];
    private static bool _show, _onAllScreens;
    private static bool _desktopMode;
    private static Func<DockConfig>? _makeConfig;
    private static Action? _makeLaunchpad, _makeSettings;

    private ScreenInfo _screen;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    // Read when the bar is made; the bar is made again when the theme changes.
    private static Brush TextBrush => Theme.Brush(Theme.TextColor);
    private static Brush HoverBrush => Theme.Brush(Theme.HoverFill);
    private static Brush OpenBrush => Theme.Brush(Theme.PressedFill);

    private readonly Func<DockConfig> _config;
    private readonly Action _openLaunchpad;
    private readonly Action _openSettings;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };

    private readonly TextBlock _appName;
    private readonly TextBlock _wifi, _volume, _batteryIcon, _batteryText, _clock;
    private readonly Border _batteryItem;
    private readonly Border _ejectItem;
    private readonly Border _noteItem, _pomodoroItem, _awakeItem;
    private readonly TextBlock _pomodoroTime;

    private IntPtr _hwnd;
    private int _callbackMessage;
    private bool _registered;
    private int _tick;

    private DockItem? _activeApp;
    private string _activeName = Lang.T("Escritorio", "Desktop");

    // A click on the item whose menu is open closes it (the menu's own hook closes it first); don't reopen it.
    private Border? _openItem;
    private Border? _justClosed;
    private DateTime _closedAt;

    private IntPtr _foregroundHook;
    private IntPtr _minimizeHook;
    private WinEventDelegate? _foregroundProc;

    static TopBar()
    {
        // A new look or language: make the bar again with the new colors and texts, in the same place.
        Theme.Changed += Remake;
        Lang.Changed += Remake;
        static void Remake()
        {
            foreach (var old in Bars.ToList()) old.Close();
            Bars.Clear();
            SyncScreens();
        }
    }

    /// <summary>Blurs what's behind the bars, or not, as their own setting says.</summary>
    public static void UpdateGlass()
    {
        foreach (var bar in Bars)
            if (bar._hwnd != IntPtr.Zero) Native.MakeFrostedGlass(bar._hwnd, roundCorners: false, blur: bar._config().MenuBarBlur);
    }

    /// <summary>
    /// Shows or removes the bar, on every screen or only the main one, and turns showing it only on the desktop on or off.
    /// </summary>
    public static void Apply(bool show, bool autoHide, bool onAllScreens, Func<DockConfig> config, Action openLaunchpad, Action openSettings)
    {
        (_show, _desktopMode, _onAllScreens) = (show, autoHide, onAllScreens);
        (_makeConfig, _makeLaunchpad, _makeSettings) = (config, openLaunchpad, openSettings);
        SyncScreens();
    }

    /// <summary>A bar for each screen that should have one (after a screen is plugged in or out, too).</summary>
    public static void SyncScreens()
    {
        if (_makeConfig is null || _makeLaunchpad is null || _makeSettings is null) return;
        var screens = !_show ? [] : _onAllScreens ? Screens.All() : [Screens.Primary];

        foreach (var bar in Bars.ToList())
        {
            if (screens.FirstOrDefault(s => s.Device == bar._screen.Device) is { } screen)
            {
                bar.MoveTo(screen);
                bar.SetAutoHide(_desktopMode);
            }
            else
            {
                Bars.Remove(bar);
                bar.Close();
            }
        }
        foreach (var screen in screens.Where(s => Bars.All(b => b._screen.Device != s.Device)))
        {
            var bar = new TopBar(screen, _makeConfig, _makeLaunchpad, _makeSettings, _desktopMode);
            Bars.Add(bar);
            bar.Show();
        }
    }

    /// <summary>
    /// Explorer restarted (relaunched from Force Quit, or after a crash) and forgot the space the bars had kept:
    /// they're made again, and keep it again.
    /// </summary>
    public static void Recreate()
    {
        foreach (var bar in Bars.ToList()) bar.Close();
        Bars.Clear();
        SyncScreens();
    }

    /// <summary>Shows or hides the eject button after its setting changed.</summary>
    public static void RefreshEject()
    {
        foreach (var bar in Bars)
        {
            bar.UpdateEject();
            bar.UpdatePomodoro();
        }
    }

    /// <summary>Gives the screen space back to Windows (on exit or a crash).</summary>
    public static void Unregister()
    {
        foreach (var bar in Bars) bar.RemoveAppBar();
    }

    /// <summary>The same screen, maybe somewhere else or another size now.</summary>
    private void MoveTo(ScreenInfo screen)
    {
        var moved = !screen.Bounds.Equals(_screen.Bounds);
        _screen = screen; // the work area may change (its own app bar does that) without the bar having to move
        if (!moved) return;
        Left = screen.BoundsDip.Left;
        Top = screen.BoundsDip.Top;
        Width = screen.BoundsDip.Width;
        if (_autoHide) PositionBar();
        else if (_registered) PlaceAppBar();
    }

    private TopBar(ScreenInfo screen, Func<DockConfig> config, Action openLaunchpad, Action openSettings, bool autoHide)
    {
        _screen = screen;
        _autoHide = autoHide;
        _config = config;
        _openLaunchpad = openLaunchpad;
        _openSettings = openSettings;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = !autoHide;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        Title = "CleanDock menu bar";
        Left = screen.BoundsDip.Left;
        Top = screen.BoundsDip.Top;
        Width = screen.BoundsDip.Width;
        Height = BarHeight;

        // ---- Left: logo, then the app in front
        var logo = Item(Logo(), ShowSystemMenu, padding: new Thickness(12, 0, 12, 0));
        _appName = Label("", bold: true);
        var app = Item(_appName, ShowAppMenu);

        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        left.Children.Add(logo);
        left.Children.Add(app);

        // ---- Right: status icons, search, date and time
        _wifi = Glyph("");
        _volume = Glyph("");
        _batteryIcon = Glyph("", size: 17);
        _batteryText = Label("", margin: new Thickness(5, 0, 0, 0));
        var batteryContent = new StackPanel { Orientation = Orientation.Horizontal };
        batteryContent.Children.Add(_batteryText);
        batteryContent.Children.Add(_batteryIcon);
        _batteryText.Margin = new Thickness(0, 0, 5, 0);
        _clock = Label("");

        var wifiItem = Item(_wifi, ShowNetworkMenu);
        var volumeItem = Item(_volume, ShowVolumeMenu);

        _batteryItem = Item(batteryContent, ShowBatteryMenu);
        var controlItem = Item(ControlCenterIcon(), item => ShowMenu(item, [new("") { Content = ControlCenter.Build(_screen, UpdateStatus) }]));
        var searchItem = Item(Glyph("", size: 14), _ => { if (!Launchpad.IsOpen) Spotlight.Toggle(_config(), _openSettings); }); // the magnifier opens Spotlight, like the Mac's
        // The date and time open a calendar, like the Mac's; Windows' notifications are a button in it.
        var clockItem = Item(_clock, item => ShowMenu(item, [new("") { Content = CalendarPanel.Build(() => PressKeys(VK_LWIN, (byte)'N')) }]), padding: new Thickness(10, 0, 12, 0));

        // Eject: only while a USB stick, a card or an external disk is plugged in.
        _ejectItem = Item(EjectIcon(), ShowEjectMenu);
        ExternalDrives.Start();
        ExternalDrives.Changed += UpdateEject;
        Closed += (_, _) => ExternalDrives.Changed -= UpdateEject;
        UpdateEject();

        // A note always at hand, and a pomodoro timer that shows the minutes left while it runs.
        _noteItem = Item(Glyph("\uE70B", size: 14), item =>
        {
            _openItem = item;
            item.Background = OpenBrush;
            QuickNote.Toggle(AnchorOf(item), () => { if (_openItem == item) OnMenusClosed(); });
        });
        _pomodoroTime = Label("", margin: new Thickness(5, 0, 0, 0));
        var pomodoroContent = new StackPanel { Orientation = Orientation.Horizontal };
        pomodoroContent.Children.Add(Glyph("\uE916", size: 14));
        pomodoroContent.Children.Add(_pomodoroTime);
        _pomodoroItem = Item(pomodoroContent, ShowPomodoroMenu);
        Pomodoro.Init(_config);
        Pomodoro.Changed += UpdatePomodoro;
        Closed += (_, _) => Pomodoro.Changed -= UpdatePomodoro;
        UpdatePomodoro();

        // A cup while "Keep Awake" (Control Centre) is on, with a menu to stop it.
        _awakeItem = Item(Glyph("\uEC32", size: 14), ShowAwakeMenu);
        KeepAwake.Changed += UpdateAwake;
        Closed += (_, _) => KeepAwake.Changed -= UpdateAwake;
        UpdateAwake();

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var item in new[] { _awakeItem, _pomodoroItem, _noteItem, _ejectItem, _batteryItem, wifiItem, volumeItem, controlItem, searchItem, clockItem }) right.Children.Add(item);

        var grid = new Grid { Background = Theme.Brush(Theme.BarFill) };
        grid.Children.Add(left);
        grid.Children.Add(right);
        TextOptions.SetTextFormattingMode(grid, TextFormattingMode.Display);
        Content = grid;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
            Native.MakeFrostedGlass(_hwnd, roundCorners: false, blur: _config().MenuBarBlur);
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            if (_autoHide)
            {
                // Lives on the desktop, under every window.
                PositionBar();
            }
            else
            {
                RegisterAppBar();
            }
        };
        _edgeTimer.Tick += (_, _) => WatchTopEdge();
        _edgeTimer.Start();
        _peekTimer.Tick += (_, _) => WatchPeek();
        _peekTimer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _edgeTimer.Stop();
            _peekTimer.Stop();
            _slideTimer.Stop();
            if (_foregroundHook != IntPtr.Zero) UnhookWinEvent(_foregroundHook);
            if (_minimizeHook != IntPtr.Zero) UnhookWinEvent(_minimizeHook);
            RemoveAppBar();
        };

        DockMenu.AllClosed += OnMenusClosed;
        Closed += (_, _) => DockMenu.AllClosed -= OnMenusClosed;

        // The app in front changes: update the name at once.
        _foregroundProc = (_, _, _, _, _, _, _) =>
        {
            UpdateActiveApp();
            _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(400); UpdateActiveApp(); }); // once a minimize has finished
        };
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        // A window minimized or restored: Windows often keeps a minimized window "in front", so look again then.
        _minimizeHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);

        _timer.Tick += (_, _) =>
        {
            UpdateClock();
            if (++_tick % 2 == 0) UpdateStatus();
            if (_tick % 3 == 0) UpdateActiveApp(); // in case a window title or app changed without a foreground switch
        };
        _timer.Start();
        UpdateClock();
        UpdateStatus();
        UpdateActiveApp();
    }

    // ---------------------------------------------------------------- Building blocks

    /// <summary>A clickable part of the bar: highlights on hover, stays lit while its menu is open.</summary>
    private Border Item(UIElement content, Action<Border> onClick, Thickness? padding = null)
    {
        var item = new Border
        {
            Child = content,
            Padding = padding ?? new Thickness(9, 0, 9, 0),
            Margin = new Thickness(1, 3, 1, 3),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        item.MouseEnter += (_, _) =>
        {
            if (_openItem != item) item.Background = HoverBrush;
        };
        item.MouseLeave += (_, _) =>
        {
            if (_openItem != item) item.Background = Brushes.Transparent;
        };
        item.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            // Clicking the item whose menu was just open only closes it, like the Mac.
            if (_justClosed == item && DateTime.Now - _closedAt < TimeSpan.FromMilliseconds(400)) return;
            onClick(item);
        };
        return item;
    }

    private static TextBlock Label(string text, bool bold = false, Thickness? margin = null) => new()
    {
        Text = text,
        Foreground = TextBrush,
        FontFamily = TextFont,
        FontSize = 13,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = margin ?? new Thickness(0),
    };

    /// <summary>The eject sign: a triangle over a bar.</summary>
    private static FrameworkElement EjectIcon()
    {
        var canvas = new Canvas { Width = 14, Height = 13, VerticalAlignment = VerticalAlignment.Center };
        var triangle = new System.Windows.Shapes.Polygon
        {
            Points = [new Point(0.5, 8), new Point(7, 1), new Point(13.5, 8)],
            Fill = TextBrush,
            StrokeLineJoin = PenLineJoin.Round,
            Stroke = TextBrush,
            StrokeThickness = 0.8,
        };
        var bar = new System.Windows.Shapes.Rectangle { Width = 13, Height = 2.2, RadiusX = 0.8, RadiusY = 0.8, Fill = TextBrush };
        Canvas.SetLeft(bar, 0.5);
        Canvas.SetTop(bar, 10);
        canvas.Children.Add(triangle);
        canvas.Children.Add(bar);
        return canvas;
    }

    /// <summary>The note and the timer, as their settings say; the timer shows the time left while it runs.</summary>
    private void UpdatePomodoro()
    {
        var config = _config();
        _noteItem.Visibility = config.QuickNoteInMenuBar ? Visibility.Visible : Visibility.Collapsed;
        var running = Pomodoro.Current != Pomodoro.Phase.Idle;
        _pomodoroItem.Visibility = config.PomodoroInMenuBar || running ? Visibility.Visible : Visibility.Collapsed;
        _pomodoroTime.Text = running ? Pomodoro.Clock : "";
        _pomodoroTime.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        // A break, or a pause, shows a little softer than focus.
        _pomodoroItem.Opacity = !running || (Pomodoro.Current == Pomodoro.Phase.Focus && !Pomodoro.Paused) ? 1 : 0.7;
    }

    /// <summary>Start focus or a break; while it runs: pause or resume, skip to the other, stop. And the lengths.</summary>
    private void ShowPomodoroMenu(Border item)
    {
        var entries = new List<MenuEntry>();
        var phase = Pomodoro.Current;
        if (phase == Pomodoro.Phase.Idle)
        {
            entries.Add(new("Pomodoro"));
            entries.Add(new(Lang.T($"Empezar enfoque · {Pomodoro.FocusMinutes} min", $"Start Focus · {Pomodoro.FocusMinutes} min"), () => Pomodoro.Start(Pomodoro.Phase.Focus)));
            entries.Add(new(Lang.T($"Empezar descanso · {Pomodoro.BreakMinutes} min", $"Start Break · {Pomodoro.BreakMinutes} min"), () => Pomodoro.Start(Pomodoro.Phase.Break)));
        }
        else
        {
            var name = phase == Pomodoro.Phase.Focus ? Lang.T("Enfoque", "Focus") : Lang.T("Descanso", "Break");
            entries.Add(new(Pomodoro.Paused ? Lang.T($"{name} · en pausa, quedan {Pomodoro.Clock}", $"{name} · paused, {Pomodoro.Clock} left")
                                            : Lang.T($"{name} · quedan {Pomodoro.Clock}", $"{name} · {Pomodoro.Clock} left")));
            entries.Add(Pomodoro.Paused ? new(Lang.T("Reanudar", "Resume"), Pomodoro.Resume) : new(Lang.T("Pausar", "Pause"), Pomodoro.Pause));
            entries.Add(phase == Pomodoro.Phase.Focus
                ? new(Lang.T("Pasar al descanso", "Skip to Break"), () => Pomodoro.Start(Pomodoro.Phase.Break))
                : new(Lang.T("Pasar al enfoque", "Skip to Focus"), () => Pomodoro.Start(Pomodoro.Phase.Focus)));
            entries.Add(new(Lang.T("Parar", "Stop"), Pomodoro.Stop));
        }
        entries.Add(MenuEntry.Separator());
        MenuEntry Length(int minutes, bool focus) => new(Pomodoro.Minutes(minutes), () =>
        {
            var config = _config();
            if (focus) config.PomodoroFocus = minutes; else config.PomodoroBreak = minutes;
            config.Save();
        }) { IsChecked = minutes == (focus ? Pomodoro.FocusMinutes : Pomodoro.BreakMinutes) };
        entries.Add(new(Lang.T("Duración del enfoque", "Focus Length")) { Children = [.. new[] { 15, 25, 45, 50, 60 }.Select(m => Length(m, true))] });
        entries.Add(new(Lang.T("Duración del descanso", "Break Length")) { Children = [.. new[] { 5, 10, 15, 20 }.Select(m => Length(m, false))] });
        ShowMenu(item, entries);
    }

    private void UpdateAwake() => _awakeItem.Visibility = KeepAwake.IsOn ? Visibility.Visible : Visibility.Collapsed;

    private void ShowAwakeMenu(Border item)
    {
        if (!KeepAwake.IsOn) return;
        ShowMenu(item,
        [
            new(Lang.T("Mantener despierto", "Keep Awake")),
            new(KeepAwake.Describe()),
            MenuEntry.Separator(),
            new(Lang.T("Durante 1 hora", "For 1 Hour"), () => KeepAwake.Start(60)),
            new(Lang.T("Hasta que lo apague", "Until I Turn It Off"), () => KeepAwake.Start(null)),
            new(Lang.T("Desactivar", "Turn Off"), KeepAwake.Stop),
        ]);
    }

    private void UpdateEject() =>
        _ejectItem.Visibility = _config().EjectInMenuBar && ExternalDrives.Current.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Each drive with its free space, "Open" and "Eject"; and "Eject All" when there are several.</summary>
    private void ShowEjectMenu(Border item)
    {
        var drives = ExternalDrives.Current;
        if (drives.Count == 0) return;
        var entries = new List<MenuEntry>();
        foreach (var drive in drives)
        {
            if (entries.Count > 0) entries.Add(MenuEntry.Separator());
            entries.Add(new(drive.Name));
            entries.Add(new(ExternalDrives.Space(drive)));
            entries.Add(new(Lang.T("Abrir", "Open"), () => OpenUri(drive.Root)));
            entries.Add(new(Lang.T("Expulsar", "Eject"), () => ExternalDrives.Eject(drive)));
        }
        if (drives.Count > 1)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(new(Lang.T("Expulsar todas", "Eject All"), () => { foreach (var d in drives) ExternalDrives.Eject(d); }));
        }
        ShowMenu(item, entries);
    }

    /// <summary>The Control Centre's icon: two little switches, one on to the right and one to the left.</summary>
    private static FrameworkElement ControlCenterIcon()
    {
        var canvas = new Canvas { Width = 16, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        void Switch(double top, bool knobRight)
        {
            var pill = new Rectangle { Width = 16, Height = 6, RadiusX = 3, RadiusY = 3, Stroke = TextBrush, StrokeThickness = 1.2 };
            Canvas.SetTop(pill, top);
            canvas.Children.Add(pill);
            var knob = new Ellipse { Width = 6, Height = 6, Fill = TextBrush };
            Canvas.SetTop(knob, top);
            Canvas.SetLeft(knob, knobRight ? 10 : 0);
            canvas.Children.Add(knob);
        }
        Switch(0.5, knobRight: true);
        Switch(7.5, knobRight: false);
        return canvas;
    }

    private static TextBlock Glyph(string glyph, double size = 15) => new()
    {
        Text = glyph,
        Foreground = TextBrush,
        FontFamily = IconFont,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// CleanDock's own logo, the app icon in one colour: dock icons growing towards the middle, like the
    /// magnification, with the "open" dot under the big one.
    /// </summary>
    private static UIElement Logo()
    {
        var canvas = new Canvas { Width = 17, Height = 13, VerticalAlignment = VerticalAlignment.Center };
        const double baseline = 9.2;
        foreach (var (left, size, opacity) in new[] { (0.0, 4.2, 0.75), (5.2, 6.6, 1.0), (12.8, 4.2, 0.75) })
        {
            var square = new Rectangle { Width = size, Height = size, RadiusX = size * 0.27, RadiusY = size * 0.27, Fill = TextBrush, Opacity = opacity };
            Canvas.SetLeft(square, left);
            Canvas.SetTop(square, baseline - size);
            canvas.Children.Add(square);
        }
        var dot = new Ellipse { Width = 2, Height = 2, Fill = TextBrush };
        Canvas.SetLeft(dot, 7.5);
        Canvas.SetTop(dot, 10.6);
        canvas.Children.Add(dot);
        return canvas;
    }

    // ---------------------------------------------------------------- Live content

    private void UpdateClock()
    {
        // "jue 17 dic  10:42" or "Thu 17 Dec  10:42", without the dots Spanish abbreviations carry.
        var now = DateTime.Now;
        var culture = Lang.Culture;
        var day = culture.DateTimeFormat.GetAbbreviatedDayName(now.DayOfWeek).TrimEnd('.');
        var month = culture.DateTimeFormat.GetAbbreviatedMonthName(now.Month).TrimEnd('.');
        var text = $"{day} {now.Day} {month}   {now:HH:mm}";
        if (_clock.Text != text) _clock.Text = text;
    }

    private void UpdateStatus()
    {
        var network = SystemStatus.Network();
        _wifi.Text = network.Kind switch
        {
            SystemStatus.NetworkKind.Ethernet => "",
            SystemStatus.NetworkKind.Wifi => network.Signal switch
            {
                >= 75 => "",
                >= 50 => "",
                >= 25 => "",
                _ => "",
            },
            _ => "",
        };

        var volume = SystemStatus.Volume();
        _volume.Text = volume switch
        {
            null => "",
            { Muted: true } => "",
            { Level: < 0.01f } => "",
            { Level: < 0.34f } => "",
            { Level: < 0.67f } => "",
            _ => "",
        };

        var battery = SystemStatus.Battery();
        _batteryItem.Visibility = battery is null ? Visibility.Collapsed : Visibility.Visible;
        if (battery is { } b)
        {
            var step = Math.Clamp((int)Math.Round(b.Percent / 10.0), 0, 10);
            _batteryIcon.Text = b.Charging
                ? (step == 10 ? "" : ((char)(0xE85A + step)).ToString())
                : (step == 10 ? "" : ((char)(0xE850 + step)).ToString());
            _batteryText.Text = $"{b.Percent} %";
        }
    }

    private static readonly HashSet<string> SystemPanels = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "ShellHost",
        "LockApp", "Widgets", "WidgetBoard", "SystemSettingsAdminFlows", "PeopleExperienceHost", "MiniSearchHost",
    };

    private void UpdateActiveApp()
    {
        var hwnd = AppWindows.Foreground();
        if (hwnd != IntPtr.Zero && AppWindows.IsOwn(hwnd)) return; // CleanDock's own windows don't count
        // Windows' own panels (notifications, quick settings, Start, search, the touch keyboard…) aren't apps:
        // the name stays that of the app before, instead of "Windows Shell Experience Host" and the like.
        if (hwnd != IntPtr.Zero && AppWindows.ExePathOf(hwnd) is { } host && SystemPanels.Contains(System.IO.Path.GetFileNameWithoutExtension(host))) return;

        DockItem? item = null;
        string name;
        // Nothing in front, or only a minimized window (Windows leaves it "in front"): the desktop, like the Finder.
        if (hwnd == IntPtr.Zero || AppWindows.IsDesktop(hwnd) || AppWindows.IsMinimized(hwnd))
        {
            name = Lang.T("Escritorio", "Desktop");
        }
        else
        {
            var (pinned, others) = DockItems.Build(_config(), AppWindows.Enumerate());
            item = pinned.Concat(others).FirstOrDefault(i => i.Windows.Contains(hwnd));
            name = item?.Name ?? (AppWindows.ExePathOf(hwnd) is { } exe ? DockItems.NameFor(exe) : _activeName);
        }

        _activeApp = item;
        _activeName = name;
        if (_appName.Text != name) _appName.Text = name;
    }

    // ---------------------------------------------------------------- Menus

    private Rect AnchorOf(Border item)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = item.PointToScreen(new Point(0, 0));
        return new Rect(origin.X / scale, origin.Y / scale, item.ActualWidth, item.ActualHeight);
    }

    private void ShowMenu(Border item, List<MenuEntry> entries)
    {
        DockMenu.Show(entries, AnchorOf(item), below: true, alignLeft: true);
        _openItem = item;
        item.Background = OpenBrush;
    }

    private void OnMenusClosed()
    {
        if (_openItem is null) return;
        _justClosed = _openItem;
        _closedAt = DateTime.Now;
        _openItem.Background = _openItem.IsMouseOver ? HoverBrush : Brushes.Transparent;
        _openItem = null;
    }

    private void ShowSystemMenu(Border item) => ShowMenu(item,
    [
        new(Lang.T("Acerca de este equipo", "About This PC"), () => OpenUri("ms-settings:about")),
        MenuEntry.Separator(),
        new(Lang.T("Configuración del sistema…", "System Settings…"), () => OpenUri("ms-settings:")),
        new(Lang.T("Configuración de CleanDock…", "CleanDock Settings…"), _openSettings),
        MenuEntry.Separator(),
        new(Lang.T("Forzar salida…", "Force Quit…"), ForceQuit.Open),
        MenuEntry.Separator(),
        new(Lang.T("Suspender", "Sleep"), () => SetSuspendState(false, false, false)),
        new(Lang.T("Reiniciar…", "Restart…"), () => ConfirmDialog.Ask(Lang.T("¿Seguro que quieres reiniciar el equipo ahora?", "Are you sure you want to restart your computer now?"),
            s => Lang.T($"Si no haces nada, el equipo se reiniciará automáticamente en {Seconds(s)}.", $"If you do nothing, the computer will restart automatically in {Seconds(s)}."), Lang.T("Reiniciar", "Restart"), "\uE72C", 60,
            () => RunHidden("shutdown.exe", "/r /t 0"))),
        new(Lang.T("Apagar…", "Shut Down…"), () => ConfirmDialog.Ask(Lang.T("¿Seguro que quieres apagar el equipo ahora?", "Are you sure you want to shut down your computer now?"),
            s => Lang.T($"Si no haces nada, el equipo se apagará automáticamente en {Seconds(s)}.", $"If you do nothing, the computer will shut down automatically in {Seconds(s)}."), Lang.T("Apagar", "Shut Down"), "\uE7E8", 60,
            () => RunHidden("shutdown.exe", "/s /t 0"))),
        MenuEntry.Separator(),
        new(Lang.T("Bloquear pantalla", "Lock Screen"), () => LockWorkStation()),
        new(Lang.T("Cerrar sesión…", "Sign Out…"), () => ConfirmDialog.Ask(Lang.T("¿Seguro que quieres cerrar la sesión y salir de todas las apps?", "Are you sure you want to sign out and quit all apps?"),
            s => Lang.T($"Si no haces nada, la sesión se cerrará automáticamente en {Seconds(s)}.", $"If you do nothing, you will be signed out automatically in {Seconds(s)}."), Lang.T("Cerrar sesión", "Sign Out"), "\uE77B", 60,
            () => ExitWindowsEx(EWX_LOGOFF, 0))),
    ]);

    private static string Seconds(int s) => s == 1 ? Lang.T("1 segundo", "1 second") : Lang.T($"{s} segundos", $"{s} seconds");

    private void ShowAppMenu(Border item)
    {
        UpdateActiveApp();
        var app = _activeApp;
        if (app is null)
        {
            ShowMenu(item, [new(Lang.T("Mostrar todo", "Show All"), ShowAll)]);
            return;
        }

        ShowMenu(item,
        [
            new(Lang.T($"Ocultar {app.Name}", $"Hide {app.Name}"), () => app.Windows.ForEach(AppWindows.Minimize)),
            new(Lang.T("Ocultar las demás", "Hide Others"), () => HideOthers(app)),
            new(Lang.T("Mostrar todo", "Show All"), ShowAll),
            MenuEntry.Separator(),
            new(Lang.T($"Salir de {app.Name}", $"Quit {app.Name}"), () => app.Windows.ForEach(AppWindows.Close)),
        ]);
    }

    private static void HideOthers(DockItem app)
    {
        foreach (var window in AppWindows.Enumerate())
            if (!app.Windows.Contains(window.Hwnd) && !AppWindows.IsMinimized(window.Hwnd)) AppWindows.Minimize(window.Hwnd);
    }

    private static void ShowAll()
    {
        foreach (var window in AppWindows.Enumerate()) AppWindows.ShowWithoutActivating(window.Hwnd);
    }

    private void ShowNetworkMenu(Border item)
    {
        var network = SystemStatus.Network();
        var status = network.Kind switch
        {
            SystemStatus.NetworkKind.Wifi => $"Wi-Fi: {network.Name} ({network.Signal} %)",
            SystemStatus.NetworkKind.Ethernet => Lang.T("Conectado por cable", "Connected by cable"),
            _ => Lang.T("Sin conexión", "Not connected"),
        };
        ShowMenu(item,
        [
            new(status),
            MenuEntry.Separator(),
            new(Lang.T("Redes disponibles…", "Available Networks…"), () => PressKeys(VK_LWIN, (byte)'A')),
            new(Lang.T("Configuración de red…", "Network Settings…"), () => OpenUri("ms-settings:network")),
        ]);
    }

    /// <summary>Like the Mac: a "Sonido" panel with a slider to drag, under the speaker icon.</summary>
    private void ShowVolumeMenu(Border item)
    {
        var volume = SystemStatus.Volume();
        if (volume is null)
        {
            ShowMenu(item, [new(Lang.T("Sin salida de sonido", "No sound output")), MenuEntry.Separator(), new(Lang.T("Configuración de sonido…", "Sound Settings…"), () => OpenUri("ms-settings:sound"))]);
            return;
        }

        var title = new TextBlock
        {
            Text = Lang.T("Sonido", "Sound"),
            Foreground = TextBrush,
            FontFamily = TextFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 2, 0, 4),
        };

        var level = volume.Value.Muted ? 0 : volume.Value.Level;
        var slider = new VolumeSlider(level, width: 210);
        var low = Glyph("", size: 13);
        var high = Glyph("", size: 13);
        low.Margin = new Thickness(0, 0, 8, 0);
        high.Margin = new Thickness(8, 0, 0, 0);
        slider.ValueChanged += value =>
        {
            SystemStatus.SetVolume((float)value);
            VolumeHud.Sync(); // its panel already shows the level
            UpdateStatus();
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(low);
        row.Children.Add(slider);
        row.Children.Add(high);

        List<MenuEntry> entries =
        [
            new("") { Content = title },
            new("") { Content = row },
        ];

        // Each app with sound open, with its own slider (like Windows' volume mixer).
        var apps = AppVolume.List();
        if (apps.Count > 0)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(new("")
            {
                Content = new TextBlock
                {
                    Text = Lang.T("Apps", "Apps"),
                    Foreground = TextBrush,
                    Opacity = 0.6,
                    FontFamily = TextFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 2),
                },
            });
            foreach (var app in apps.Take(8)) entries.Add(new("") { Content = AppVolumeRow.Build(app, 216) });
        }

        entries.Add(MenuEntry.Separator());
        entries.Add(new(Lang.T("Mezclador de volumen…", "Volume Mixer…"), () => OpenUri("ms-settings:apps-volume")));
        entries.Add(new(Lang.T("Configuración de sonido…", "Sound Settings…"), () => OpenUri("ms-settings:sound")));
        ShowMenu(item, entries);
    }
    private void ShowBatteryMenu(Border item)
    {
        var battery = SystemStatus.Battery();
        if (battery is not { } b) return;
        ShowMenu(item,
        [
            new(Lang.T($"Batería: {b.Percent} %", $"Battery: {b.Percent}%")),
            new(b.Charging ? Lang.T("Conectado a la corriente", "Power adapter connected") : Lang.T("Usando la batería", "On battery power")),
            MenuEntry.Separator(),
            new(Lang.T("Configuración de energía…", "Power Settings…"), () => OpenUri("ms-settings:powersleep")),
        ]);
    }

    private static void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    private static void RunHidden(string file, string arguments)
    {
        try { Process.Start(new ProcessStartInfo(file, arguments) { CreateNoWindow = true, UseShellExecute = false }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "CleanDock"); }
    }

    /// <summary>Presses a key combination (such as Win+A for Windows' quick settings).</summary>
    internal static void PressKeys(byte modifier, byte key)
    {
        keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(modifier, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    // ---------------------------------------------------------------- On the desktop layer

    // With this mode on, the bar is part of the desktop: it lives just above the wallpaper, under every
    // window. Windows that reach the top cover it; wherever the desktop shows, the bar shows too.
    private bool _autoHide;
    // Normal priority: at the default (Background) a busy app could starve it.
    private readonly DispatcherTimer _edgeTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };

    private int HeightPx => (int)Math.Round(BarHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);

    private void SetAutoHide(bool on)
    {
        if (on == _autoHide) return;
        _autoHide = on;
        Topmost = !on;
        if (on)
        {
            // Give the space back to the windows: they may cover the bar now.
            RemoveAppBar();
            PositionBar();
        }
        else
        {
            RegisterAppBar();
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    /// <summary>A few times a second: puts the bar back just above the desktop if something moved it.</summary>
    private void WatchTopEdge()
    {
        if (!_autoHide || _hwnd == IntPtr.Zero || _peeking) return;
        var desktop = DesktopWindow();
        if (desktop == IntPtr.Zero) return;
        // Fine while it is among the bars stacked right above the desktop (one per screen). Hidden windows in
        // between don't count: WPF's hidden owner windows sit there, and moving the bar again and again made
        // Windows show the pointer that apps hide while typing (it blinked with every key).
        for (var w = GetWindow(desktop, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            if (w == _hwnd) return;
            if (!IsWindowVisible(w)) continue;
            if (!Bars.Any(b => b._hwnd == w)) break;
        }
        PositionBar();
    }

    private void PositionBar()
    {
        if (_hwnd == IntPtr.Zero) return;
        var (x, y, width) = (_screen.Bounds.X, _screen.Bounds.Y, _screen.Bounds.Width);
        if (!_autoHide)
        {
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, HeightPx, SWP_NOACTIVATE);
            return;
        }

        // Right above the desktop: placed below whatever sits just above it.
        var desktop = DesktopWindow();
        var above = desktop == IntPtr.Zero ? IntPtr.Zero : GetWindow(desktop, GW_HWNDPREV);
        SetWindowPos(_hwnd, HWND_NOTOPMOST, x, y, width, HeightPx, SWP_NOACTIVATE);
        if (above == _hwnd) return; // already there
        // Below the window above the desktop (another screen's bar, maybe): right above the desktop too.
        if (above != IntPtr.Zero) SetWindowPos(_hwnd, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        else if (desktop != IntPtr.Zero) SetWindowPos(_hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>The top-level window that holds the desktop icons (Progman, or a WorkerW on some setups).</summary>
    internal static IntPtr DesktopWindow()
    {
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return progman;
        var worker = IntPtr.Zero;
        while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            if (FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return worker;
        return progman;
    }
    // ---------------------------------------------------------------- App bar (reserving the top of the screen)

    private void RegisterAppBar()
    {
        _callbackMessage = RegisterWindowMessage("CleanDock.TopBar.AppBar");
        var data = NewData();
        data.uCallbackMessage = (uint)_callbackMessage;
        _registered = SHAppBarMessage(ABM_NEW, ref data) != 0;
        PlaceAppBar();
    }

    private void PlaceAppBar()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var height = (int)Math.Round(BarHeight * scale);
        var data = NewData();
        data.uEdge = ABE_TOP;
        var screen = _screen.Bounds; // along the top of its own screen
        data.rc = new RECT { Left = screen.X, Top = screen.Y, Right = screen.X + screen.Width, Bottom = screen.Y + height };

        if (_registered)
        {
            // Windows may move it down below other bars; then it takes exactly its height from there.
            SHAppBarMessage(ABM_QUERYPOS, ref data);
            data.rc.Bottom = data.rc.Top + height;
            SHAppBarMessage(ABM_SETPOS, ref data);
        }
        MoveWindow(_hwnd, data.rc.Left, data.rc.Top, data.rc.Right - data.rc.Left, data.rc.Bottom - data.rc.Top, true);
    }

    private void RemoveAppBar()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_REMOVE, ref data);
        _registered = false;
    }

    private APPBARDATA NewData() => new() { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd };

    private readonly DispatcherTimer _fullScreenTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _steppedAside;

    /// <summary>Hidden while a full-screen app covers this bar's screen; shown again when it no longer does.</summary>
    private void SetStepAside(bool aside)
    {
        if (aside == _steppedAside) return;
        _steppedAside = aside;
        if (_peeking)
        {
            // Slid down over a full-screen app: stays while the pointer is on it; it's put right when it slides away.
            if (!aside && !ForegroundCoversScreen()) EndPeek(slide: false);
            return;
        }
        ShowWindow(_hwnd, aside ? SW_HIDE : SW_SHOWNOACTIVATE);
        if (aside)
        {
            _fullScreenTimer.Tick -= FullScreenCheck;
            _fullScreenTimer.Tick += FullScreenCheck;
            _fullScreenTimer.Start();
        }
        else
        {
            _fullScreenTimer.Stop();
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    private void FullScreenCheck(object? sender, EventArgs e)
    {
        if (!ForegroundCoversScreen()) SetStepAside(false);
    }

    /// <summary>Whether the window in front covers this bar's whole screen (the desktop itself doesn't count).</summary>
    private bool ForegroundCoversScreen()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || AppWindows.IsDesktop(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
        var b = _screen.Bounds;
        return r.Left <= b.X && r.Top <= b.Y && r.Right >= b.X + b.Width && r.Bottom >= b.Y + b.Height;
    }

    // ---------------------------------------------------------------- Over a full-screen app

    // With an app full screen the bar is out of sight (stepped aside, or under the app on the desktop layer).
    // Pushing the pointer against the top edge for a moment slides it down over the app, like the Mac's;
    // moving away slides it back up. Never during a game: not while a mouse button is down, the pointer is
    // hidden or held inside a rectangle (games hold it), or the app in front is one of CleanDock's.
    private readonly DispatcherTimer _peekTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _slideTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
    private bool _peeking;
    private DateTime _atEdgeSince = DateTime.MaxValue;
    private DateTime _awaySince = DateTime.MaxValue;
    private System.Diagnostics.Stopwatch _slideClock = new();
    private bool _slidingIn;

    private void WatchPeek()
    {
        if (_hwnd == IntPtr.Zero || !GetCursorPos(out var p)) return;
        var b = _screen.Bounds;
        var onScreen = p.X >= b.X && p.X < b.X + b.Width && p.Y >= b.Y && p.Y < b.Y + b.Height;

        if (!_peeking)
        {
            var atEdge = onScreen && p.Y <= b.Y + 1 && _config().MenuBarInFullScreen && !_slideTimer.IsEnabled
                         && (_steppedAside || _autoHide) && ForegroundCoversScreen() && MayPeek();
            if (!atEdge) { _atEdgeSince = DateTime.MaxValue; return; }
            if (_atEdgeSince == DateTime.MaxValue) _atEdgeSince = DateTime.Now;
            else if (DateTime.Now - _atEdgeSince > TimeSpan.FromMilliseconds(150)) StartPeek();
            return;
        }

        // Already sliding back up: let it finish (starting it again every tick made it flicker up and down).
        if (_slideTimer.IsEnabled && !_slidingIn) return;

        // Out: once the pointer has been off the bar a moment (and none of its menus is open).
        var over = onScreen && p.Y <= b.Y + HeightPx + 12;
        if (over || DockMenu.IsOpen) { _awaySince = DateTime.MaxValue; return; }
        if (_awaySince == DateTime.MaxValue) _awaySince = DateTime.Now;
        else if (DateTime.Now - _awaySince > TimeSpan.FromMilliseconds(350)) EndPeek(slide: true);
    }

    /// <summary>Not while a game has the mouse: a button held, the pointer hidden or caught in the game's window, or CleanDock in front.</summary>
    private static bool MayPeek()
    {
        if ((GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0) return false;
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (GetCursorInfo(ref info) && (info.flags & 1) == 0) return false; // hidden
        if (GetClipCursor(out var clip))
        {
            var left = GetSystemMetrics(76); var top = GetSystemMetrics(77); // the whole virtual screen
            var width = GetSystemMetrics(78); var height = GetSystemMetrics(79);
            if (clip.Left > left || clip.Top > top || clip.Right < left + width || clip.Bottom < top + height) return false;
        }
        var front = GetForegroundWindow();
        return front == IntPtr.Zero || !AppWindows.IsOwn(front);
    }

    private void StartPeek()
    {
        _peeking = true;
        _awaySince = DateTime.MaxValue;
        _atEdgeSince = DateTime.MaxValue;
        var b = _screen.Bounds;
        SetWindowPos(_hwnd, HWND_TOPMOST, b.X, b.Y - HeightPx, b.Width, HeightPx, SWP_NOACTIVATE);
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        Slide(inward: true);
    }

    /// <summary>Back out of sight: slid up, then hidden again (still full screen) or put back in its place.</summary>
    private void EndPeek(bool slide)
    {
        if (!_peeking) return;
        if (slide)
        {
            Slide(inward: false);
            return;
        }
        FinishPeek();
    }

    private void FinishPeek()
    {
        _peeking = false;
        _slideTimer.Stop();
        var b = _screen.Bounds;
        if (_steppedAside) ShowWindow(_hwnd, SW_HIDE);
        if (_autoHide) PositionBar();
        else
        {
            SetWindowPos(_hwnd, HWND_TOPMOST, b.X, b.Y, b.Width, HeightPx, SWP_NOACTIVATE);
            if (_registered && !_steppedAside) PlaceAppBar();
        }
    }

    private void Slide(bool inward)
    {
        _slidingIn = inward;
        _slideClock = System.Diagnostics.Stopwatch.StartNew();
        _slideTimer.Tick -= SlideStep;
        _slideTimer.Tick += SlideStep;
        _slideTimer.Start();
    }

    private void SlideStep(object? sender, EventArgs e)
    {
        const double duration = 200;
        var t = Math.Min(1, _slideClock.Elapsed.TotalMilliseconds / duration);
        var eased = 1 - Math.Pow(1 - t, 3); // quick, then gentle
        var shown = _slidingIn ? eased : 1 - eased;
        var b = _screen.Bounds;
        SetWindowPos(_hwnd, HWND_TOPMOST, b.X, b.Y - (int)Math.Round(HeightPx * (1 - shown)), 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        if (t < 1) return;
        _slideTimer.Stop();
        if (!_slidingIn) FinishPeek();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetClipCursor(out RECT rect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _callbackMessage && _callbackMessage != 0)
        {
            switch (wParam.ToInt32())
            {
                case ABN_POSCHANGED:
                    PlaceAppBar();
                    break;
                case ABN_FULLSCREENAPP:
                    // A game or video full screen (or the Launchpad): step aside until it ends. Windows sometimes
                    // says so for a window that doesn't cover this screen, and then never says it ended: so the
                    // bar checks for itself (FullScreenCheck), and comes back once nothing covers its screen.
                    // Only what's really in front counts: a bar slid down over the app can make Windows say the
                    // full screen ended while the app still covers the screen.
                    SetStepAside(ForegroundCoversScreen());
                    break;
            }
            handled = true;
        }
        else if (msg == WM_DPICHANGED || msg == WM_DISPLAYCHANGE)
        {
            Dispatcher.BeginInvoke(PlaceAppBar);
        }
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- Win32

    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    private const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
    private const uint ABE_TOP = 1;
    private const int SM_CXSCREEN = 0;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const int WM_DPICHANGED = 0x02E0, WM_DISPLAYCHANGE = 0x007E;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2), HWND_TOP = IntPtr.Zero;
    private const uint GW_HWNDPREV = 3;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    internal const byte VK_LWIN = 0x5B;
    private const uint KEYEVENTF_KEYUP = 0x2;
    private const uint EWX_LOGOFF = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("powrprof.dll")]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
