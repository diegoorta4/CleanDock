using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// The Mac's "Force Quit Applications" window: the open apps in a list, with the ones that stopped responding
/// marked. Pick one and force it to quit (after a question, since unsaved work is lost). File Explorer is
/// restarted instead, like the Finder. From the logo menu of the menu bar, or with Ctrl+Alt+Esc.
/// </summary>
internal sealed class ForceQuit : Window
{
    private static ForceQuit? _current;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    private readonly StackPanel _list = new();
    private readonly Border _button;
    private readonly TextBlock _buttonText;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    private List<App> _apps = [];
    private string? _selected;
    private string _shown = "";

    private sealed record App(string Key, string Name, string Target, List<IntPtr> Windows, bool NotResponding, bool IsExplorer);

    /// <summary>Opens the window, or brings it forward if it's open.</summary>
    public static void Open()
    {
        DockMenu.CloseAll();
        if (_current is not null)
        {
            Native.ForceForeground(new WindowInteropHelper(_current).Handle);
            _current.Activate();
            return;
        }
        _current = new ForceQuit();
        _current.Show();
    }

    private ForceQuit()
    {
        Title = Lang.T("Forzar salida", "Force Quit");
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        UseLayoutRounding = true;

        var light = Theme.IsLight;
        var text = Theme.Brush(Theme.TextColor);
        var dim = Theme.Brush(light ? Color.FromArgb(0xA6, 0, 0, 0) : Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
        var content = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };

        // The title, with the red dot that closes the window on its right; its cross shows with the pointer over it.
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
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
        var close = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x57)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
            BorderThickness = new Thickness(0.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Arrow,
            Child = cross,
        };
        close.MouseEnter += (_, _) => cross.Visibility = Visibility.Visible;
        close.MouseLeave += (_, _) => cross.Visibility = Visibility.Hidden;
        close.MouseLeftButtonDown += (_, e) => e.Handled = true;
        close.MouseLeftButtonUp += (_, _) => Close();
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = Lang.T("Forzar salida de las aplicaciones", "Force Quit Applications"),
            FontFamily = TextFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        content.Children.Add(header);

        content.Children.Add(new TextBlock
        {
            Text = Lang.T("Si una aplicación no responde, selecciónala en la lista y haz clic en Forzar salida.",
                "If an app doesn't respond for a while, select its name and click Force Quit."),
            FontFamily = TextFont,
            FontSize = 12,
            Foreground = dim,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10),
        });

        content.Children.Add(new Border
        {
            Height = 250,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush(light ? Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0, 0, 0)),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list },
        });

        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };
        _buttonText = new TextBlock
        {
            Text = Lang.T("Forzar salida", "Force Quit"),
            FontFamily = TextFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _button = new Border
        {
            Height = 28,
            MinWidth = 110,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(7),
            Background = Theme.Brush(Theme.Accent),
            Child = _buttonText,
            Cursor = Cursors.Hand,
        };
        _button.MouseEnter += (_, _) => { if (_selected is not null) _button.Background = Theme.Brush(Color.FromRgb(0x1A, 0x74, 0xE8)); };
        _button.MouseLeave += (_, _) => _button.Background = Theme.Brush(Theme.Accent);
        _button.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            AskToQuit();
        };
        DockPanel.SetDock(_button, Dock.Right);
        footer.Children.Add(_button);
        footer.Children.Add(new TextBlock
        {
            Text = Lang.T("También con Ctrl + Alt + Esc", "Also with Ctrl + Alt + Esc"),
            FontFamily = TextFont,
            FontSize = 11,
            Foreground = dim,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(footer);

        var zoom = new ScaleTransform(0.96, 0.96);
        content.RenderTransform = zoom;
        content.RenderTransformOrigin = new Point(0.5, 0.5);
        content.Opacity = 0;
        Content = new Border
        {
            Background = Theme.Brush(light ? Color.FromArgb(0xE0, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xD8, 0x28, 0x28, 0x2C)),
            Child = content,
        };

        SourceInitialized += (_, _) => Native.MakeFrostedGlass(new WindowInteropHelper(this).Handle, roundCorners: true, blur: true);
        Loaded += (_, _) =>
        {
            Native.ForceForeground(new WindowInteropHelper(this).Handle);
            Activate();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(180);
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        PreviewKeyDown += OnKey;
        _timer.Tick += (_, _) => Refresh(); // apps open, close or stop responding while it's open
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (_current == this) _current = null;
        };

        Refresh();
        _timer.Start();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Enter:
                AskToQuit();
                break;
            case Key.Up or Key.Down when _apps.Count > 0:
                var index = _apps.FindIndex(a => a.Key == _selected);
                index = Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, _apps.Count - 1);
                Select(_apps[index].Key);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---------------------------------------------------------------- The list

    /// <summary>The open apps, by name, as the dock groups them; drawn again only if something changed.</summary>
    private void Refresh()
    {
        var own = Environment.ProcessId;
        _apps = AppWindows.Enumerate()
            .Where(w => ProcessOf(w.Hwnd) != own)
            .GroupBy(w => w.AppId is not null ? "id:" + w.AppId.ToLowerInvariant() : "exe:" + w.ExePath.ToLowerInvariant())
            .Select(g =>
            {
                var first = g.First();
                var target = first.AppId is not null ? Shell.AppsFolderPrefix + first.AppId : first.ExePath;
                var explorer = first.AppId is null && Path.GetFileName(first.ExePath).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
                var windows = g.Select(w => w.Hwnd).ToList();
                return new App(g.Key, DockItems.NameFor(target), target, windows, windows.Any(IsHungAppWindow), explorer);
            })
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (_selected is not null && _apps.All(a => a.Key != _selected)) _selected = null;
        var shown = string.Join("|", _apps.Select(a => a.Key + a.NotResponding)) + "#" + _selected;
        if (shown == _shown) return;
        _shown = shown;

        _list.Children.Clear();
        foreach (var app in _apps) _list.Children.Add(Row(app));
        UpdateButton();
    }

    private FrameworkElement Row(App app)
    {
        var selected = app.Key == _selected;
        var text = selected ? Brushes.White : Theme.Brush(Theme.TextColor);
        if (!Icons.TryGetValue(app.Target, out var icon)) Icons[app.Target] = icon = Shell.GetIcon(app.Target, 64);
        var image = new Image { Source = icon, Width = 20, Height = 20, Margin = new Thickness(4, 0, 8, 0) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(image);
        line.Children.Add(new TextBlock
        {
            Text = app.Name,
            FontFamily = TextFont,
            FontSize = 13,
            Foreground = text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (app.NotResponding)
            line.Children.Add(new TextBlock
            {
                Text = Lang.T(" (no responde)", " (not responding)"),
                FontFamily = TextFont,
                FontSize = 13,
                Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)),
                VerticalAlignment = VerticalAlignment.Center,
            });

        var row = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(5),
            Background = selected ? Theme.Brush(Theme.Accent) : Brushes.Transparent,
            Child = line,
        };
        row.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true; // a click on a row picks it, it doesn't drag the window
            Select(app.Key);
            if (e.ClickCount == 2) AskToQuit();
        };
        return row;
    }

    private void Select(string key)
    {
        _selected = key;
        _shown = "";
        Refresh();
    }

    private void UpdateButton()
    {
        var app = _apps.FirstOrDefault(a => a.Key == _selected);
        _buttonText.Text = app?.IsExplorer == true ? Lang.T("Reiniciar", "Relaunch") : Lang.T("Forzar salida", "Force Quit");
        _button.Opacity = app is null ? 0.45 : 1;
    }

    // ---------------------------------------------------------------- Quitting

    private void AskToQuit()
    {
        if (_apps.FirstOrDefault(a => a.Key == _selected) is not { } app) return;
        if (app.IsExplorer)
        {
            ConfirmDialog.Ask(Lang.T("¿Quieres reiniciar el Explorador de archivos?", "Do you want to relaunch File Explorer?"),
                _ => Lang.T("Se cerrarán sus ventanas y el escritorio se volverá a cargar.", "Its windows will close and the desktop will load again."),
                Lang.T("Reiniciar", "Relaunch"), "\uE72C", 0, RestartExplorer);
            return;
        }
        ConfirmDialog.Ask(Lang.T($"¿Seguro que quieres forzar la salida de «{app.Name}»?", $"Do you want to force “{app.Name}” to quit?"),
            _ => Lang.T("Perderás los cambios que no hayas guardado.", "You will lose any unsaved changes."),
            Lang.T("Forzar salida", "Force Quit"), "\uE711", 0, () => Kill(app));
    }

    /// <summary>Ends the app's processes at once. Store apps run in their own process, not in the frame around them.</summary>
    private void Kill(App app)
    {
        var failed = false;
        foreach (var pid in app.Windows.Select(RealProcessOf).Where(p => p > 0).Distinct())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill(entireProcessTree: true); // browsers and the like: their helper processes too
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
            catch (Exception)
            {
                failed = true; // run as administrator, most likely: CleanDock isn't allowed to end it
            }
        }
        _shown = "";
        Refresh();
        if (failed)
            ConfirmDialog.Ask(Lang.T($"No se pudo forzar la salida de «{app.Name}».", $"“{app.Name}” couldn't be forced to quit."),
                _ => Lang.T("Puede que se abriera como administrador. Prueba con el Administrador de tareas (Ctrl + Mayús + Esc).",
                    "It may be running as administrator. Try Task Manager (Ctrl + Shift + Esc)."),
                Lang.T("Abrir el Administrador", "Open Task Manager"), "\uE7BA", 0,
                () => Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }));
    }

    /// <summary>Like relaunching the Finder: Explorer closes and Windows starts it again (or CleanDock does).</summary>
    private static void RestartExplorer()
    {
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            try { process.Kill(); }
            catch (Exception) { }
            finally { process.Dispose(); }
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Process.GetProcessesByName("explorer").Length == 0)
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        };
        timer.Start();
    }

    private static int ProcessOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    /// <summary>
    /// The process behind a window. For a Store app, the window belongs to ApplicationFrameHost, which frames every
    /// Store app: the app's own process is the one with the window inside the frame.
    /// </summary>
    private static int RealProcessOf(IntPtr hwnd)
    {
        var pid = ProcessOf(hwnd);
        // Only Store apps are framed. Other apps' windows hold windows of their own helper processes too (a
        // Chromium browser's graphics process): ending that one instead of the app did nothing visible.
        if (!IsFrameHost(pid)) return pid;
        var inner = 0;
        EnumChildWindows(hwnd, (child, _) =>
        {
            var childPid = ProcessOf(child);
            if (childPid == pid) return true;
            inner = childPid;
            return false;
        }, IntPtr.Zero);
        if (inner > 0) return inner;
        try
        {
            using var process = Process.GetProcessById(pid);
            // A frame with nothing inside (the app suspended or gone): never end the frame host itself.
            if (process.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return 0;
        }
        catch (Exception)
        {
            return 0;
        }
        return pid;
    }

    private static bool IsFrameHost(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);
}
