using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace CleanDock;

/// <summary>
/// Full-screen app grid over the blurred desktop, opened with the Windows key: a search box at the top,
/// pages of icons (mouse wheel, arrow keys or the dots to change page). Click an app to open it;
/// click empty space, press Esc or the Windows key to close.
/// </summary>
internal sealed class Launchpad : Window
{
    private const int Columns = 7;
    private const int Rows = 5;
    private const double CellWidth = 177;
    private const double CellHeight = 160;
    private const double PageWidth = Columns * CellWidth;
    private const double PageHeight = Rows * CellHeight;

    private static Launchpad? _current;

    private readonly DockConfig _config;
    private readonly Action _onConfigChanged;
    private readonly TextBox _search;
    private readonly TextBlock _placeholder;
    private readonly StackPanel _pages = new() { Orientation = Orientation.Horizontal };
    private readonly TranslateTransform _slide = new();
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Grid _content;
    private readonly ScaleTransform _zoom = new(1.06, 1.06);

    private List<LaunchApp> _shown = [];
    private int _page;
    private int _pageCount;
    private DateTime _lastWheel;
    private bool _closing;
    private bool _confirming; // a question of ours is showing: losing the focus to it doesn't close the Launchpad

    public static bool IsOpen => _current is not null;

    private static IntPtr _returnTo;
    private static bool _returnToWasMinimized;

    /// <summary>Opens the Launchpad, or closes it if it's already open.</summary>
    public static void Toggle(DockConfig config, Action onConfigChanged)
    {
        if (_current is not null)
        {
            _current.FadeOutAndClose();
            return;
        }

        // The window in front now gets the focus back when the Launchpad closes. Otherwise Windows picks
        // whichever window it likes (another app came forward, or the one in front got minimized).
        var front = AppWindows.Foreground();
        _returnTo = front != IntPtr.Zero && !AppWindows.IsOwn(front) && !AppWindows.IsDesktop(front) ? front : IntPtr.Zero;
        _returnToWasMinimized = _returnTo != IntPtr.Zero && AppWindows.IsMinimized(_returnTo);

        _current = new Launchpad(config, onConfigChanged);
        _current.Show();
    }

    private Launchpad(DockConfig config, Action onConfigChanged)
    {
        _config = config;
        _onConfigChanged = onConfigChanged;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        // Full screen, on the screen the mouse is on.
        var screen = Screens.AtCursor().BoundsDip;
        Left = screen.Left;
        Top = screen.Top;
        Width = screen.Width;
        Height = screen.Height;
        UseLayoutRounding = true;

        // Search box
        _search = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 15,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(30, 0, 10, 0),
        };
        _placeholder = new TextBlock
        {
            Text = Lang.T("Buscar", "Search"),
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            FontFamily = _search.FontFamily,
            FontSize = 15,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var glass = new TextBlock
        {
            Text = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13,
            Foreground = _placeholder.Foreground,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 1, 0, 0),
        };
        var searchBox = new Grid();
        searchBox.Children.Add(_placeholder);
        searchBox.Children.Add(_search);
        searchBox.Children.Add(glass);
        var searchPill = new Border
        {
            Width = 300,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = searchBox,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 30),
        };
        _search.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            glass.Visibility = _placeholder.Visibility;
            _search.Padding = new Thickness(_search.Text.Length == 0 ? 30 : 12, 0, 10, 0);
            ShowApps();
        };

        // Pages of icons, slid sideways inside a clipped viewport.
        _pages.RenderTransform = _slide;
        // A Canvas, not a Grid: a Grid gives the row of pages only one page's width and WPF cuts off the rest.
        var viewport = new Canvas { Width = PageWidth, Height = PageHeight, ClipToBounds = true, Background = Brushes.Transparent };
        viewport.Children.Add(_pages);
        MouseMove += (_, _) => StartMagnifying();
        MouseLeave += (_, _) => StartMagnifying();

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(130) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PageHeight) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });
        layout.Children.Add(searchPill);
        Grid.SetRow(viewport, 1);
        layout.Children.Add(viewport);
        Grid.SetRow(_dots, 2);
        _dots.VerticalAlignment = VerticalAlignment.Center;
        layout.Children.Add(_dots);

        // Scales down on smaller screens, never up.
        var fit = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = layout, VerticalAlignment = VerticalAlignment.Top };

        _content = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x59, 0x00, 0x00, 0x00)),
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _zoom,
        };
        _content.Children.Add(fit);
        Content = _content;

        // Clicking anything that isn't an icon or the search box closes it, like the Mac.
        _content.MouseLeftButtonUp += (_, e) =>
        {
            if (!searchPill.IsMouseOver) FadeOutAndClose();
        };
        MouseWheel += (_, e) => ChangePageBy(e.Delta < 0 ? 1 : -1, fromWheel: true);
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) =>
        {
            // Another app took over (Alt+Tab, a click elsewhere): get out of the way. Not for our own menus.
            if (!DockMenu.IsOpen && !_confirming) FadeOutAndClose(giveFocusBack: false);
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.HideFromAltTab(hwnd);
            Native.MakeFrostedGlass(hwnd, roundCorners: false);
        };
        Loaded += (_, _) =>
        {
            Native.ForceForeground(new WindowInteropHelper(this).Handle);
            Activate();
            _search.Focus();
            Keyboard.Focus(_search);
            Animate(_content, OpacityProperty, 1, 160);
            Animate(_zoom, ScaleTransform.ScaleXProperty, 1, 220);
            Animate(_zoom, ScaleTransform.ScaleYProperty, 1, 220);
        };
        Closed += (_, _) =>
        {
            StopMagnifying();
            if (_current == this) _current = null;
        };

        ShowApps();
    }

    // ---------------------------------------------------------------- Content

    /// <summary>All apps in pages, or, while searching, the matches on one page (best first).</summary>
    private void ShowApps()
    {
        var all = AppCatalog.Apps(_config.HiddenApps);
        var text = _search.Text.Trim();
        _shown = text.Length == 0
            ? all.ToList()
            : all.Where(a => AppCatalog.Matches(a, text)).OrderByDescending(a => AppCatalog.StartsWith(a, text)).Take(Columns * Rows).ToList();

        _pages.Children.Clear();
        _icons.Clear();
        _pageCount = Math.Max(1, (int)Math.Ceiling(_shown.Count / (double)(Columns * Rows)));
        for (var p = 0; p < _pageCount; p++)
        {
            var page = new Grid { Width = PageWidth, Height = PageHeight, Background = Brushes.Transparent };
            for (var c = 0; c < Columns; c++) page.ColumnDefinitions.Add(new ColumnDefinition());
            for (var r = 0; r < Rows; r++) page.RowDefinitions.Add(new RowDefinition());

            var slice = _shown.Skip(p * Columns * Rows).Take(Columns * Rows).ToList();
            for (var i = 0; i < slice.Count; i++)
            {
                var cell = CreateCell(slice[i], highlighted: text.Length > 0 && p == 0 && i == 0, page: p);
                Grid.SetColumn(cell, i % Columns);
                Grid.SetRow(cell, i / Columns);
                page.Children.Add(cell);
            }
            _pages.Children.Add(page);
        }

        if (text.Length > 0 && _shown.Count == 0)
        {
            ((Grid)_pages.Children[0]).Children.Add(new TextBlock
            {
                Text = Lang.T("Sin resultados", "No results"),
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumnSpan(((Grid)_pages.Children[0]).Children[^1], Columns);
            Grid.SetRowSpan(((Grid)_pages.Children[0]).Children[^1], Rows);
        }

        GoToPage(0, animate: false);
    }

    private FrameworkElement CreateCell(LaunchApp app, bool highlighted, int page)
    {
        // Scaled around its centre, so the centre never moves and the magnifier can measure from it.
        var zoom = new ScaleTransform(1, 1);
        var icon = new Image
        {
            Source = AppCatalog.Icon(app),
            Width = IconSize,
            Height = IconSize,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35 },
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = zoom,
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);

        var name = new TextBlock
        {
            Text = app.Name,
            Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 14,
            MaxWidth = CellWidth - 20,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.6 },
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(name);

        var cell = new Border
        {
            Width = CellWidth - 14,
            Height = CellHeight - 14,
            CornerRadius = new CornerRadius(14),
            Background = highlighted ? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
            Child = stack,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };

        // Press: shrink a little, like the Mac. Release on the icon: open it.
        cell.MouseLeftButtonDown += (_, e) =>
        {
            cell.RenderTransform = new ScaleTransform(0.92, 0.92);
            e.Handled = true;
        };
        cell.MouseLeave += (_, _) => cell.RenderTransform = new ScaleTransform(1, 1);
        cell.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Open(app);
        };
        cell.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowAppMenu(app, cell);
        };
        _icons.Add(new MagnifiedIcon(icon, zoom, cell, page));
        return cell;
    }

    // ---------------------------------------------------------------- Magnifier

    private const double IconSize = 96;
    /// <summary>How far (in px) from the mouse an icon still grows a little.</summary>
    private const double MagnifyRadius = 240;

    private sealed record MagnifiedIcon(Image Icon, ScaleTransform Zoom, Border Cell, int Page);

    private readonly List<MagnifiedIcon> _icons = [];
    private bool _magnifying;

    /// <summary>Largest icon size, from the dock's magnification but milder: the Launchpad icons are already big.</summary>
    private double MaxScale => 1 + Math.Max(0, _config.Magnification - 1) * 0.45;

    private void StartMagnifying()
    {
        if (_magnifying || _closing) return;
        _magnifying = true;
        CompositionTarget.Rendering += MagnifyFrame;
    }

    private void StopMagnifying()
    {
        if (!_magnifying) return;
        _magnifying = false;
        CompositionTarget.Rendering -= MagnifyFrame;
    }

    private void MagnifyFrame(object? sender, EventArgs e)
    {
        Point? mouse = null;
        // While the page slides nothing grows; keep running so the new page's icons grow when it stops.
        var sliding = Math.Abs(_slide.X + _page * PageWidth) > 1;
        if (_page < _pages.Children.Count && IsMouseOver && !_closing && !sliding)
        {
            var pageGrid = (FrameworkElement)_pages.Children[_page];
            var p = Mouse.GetPosition(pageGrid);
            // Only over the grid, with a small margin.
            if (p.X > -30 && p.Y > -30 && p.X < PageWidth + 30 && p.Y < PageHeight + 30) mouse = p;
        }

        var settled = !sliding;
        foreach (var item in _icons)
        {
            var target = 1.0;
            if (DockMenu.IsOpen) target = item.Zoom.ScaleX; // hold still while a menu is open
            else if (mouse is { } m && item.Page == _page)
            {
                var pageGrid = (FrameworkElement)_pages.Children[_page];
                var centre = item.Icon.TranslatePoint(new Point(IconSize / 2, IconSize / 2), pageGrid);
                var distance = (centre - m).Length;
                if (distance < MagnifyRadius)
                {
                    // Smooth bump: full size right under the mouse, fading to nothing at the radius.
                    var t = (Math.Cos(Math.PI * distance / MagnifyRadius) + 1) / 2;
                    target = 1 + (MaxScale - 1) * t;
                }
            }

            var current = item.Zoom.ScaleX;
            var next = Math.Abs(target - current) < 0.002 ? target : current + (target - current) * 0.3;
            if (next != target) settled = false;
            if (next != current)
            {
                item.Zoom.ScaleX = next;
                item.Zoom.ScaleY = next;
                // The bigger one goes on top, so it isn't hidden behind its neighbours.
                Panel.SetZIndex(item.Cell, (int)(next * 100));
            }
        }

        if (settled) StopMagnifying();
    }

    private void ShowAppMenu(LaunchApp app, FrameworkElement cell)
    {
        var pinned = _config.Apps.Any(p => string.Equals(Environment.ExpandEnvironmentVariables(p.Path), app.Target, StringComparison.OrdinalIgnoreCase));
        var entries = new List<MenuEntry>
        {
            new(Lang.T("Abrir", "Open"), () => Open(app)),
            new(Lang.T("Mantener en el Dock", "Keep in Dock"), () =>
            {
                if (pinned) _config.Apps.RemoveAll(p => string.Equals(Environment.ExpandEnvironmentVariables(p.Path), app.Target, StringComparison.OrdinalIgnoreCase));
                else _config.Apps.Add(new PinnedApp { Name = app.Name, Path = app.Target });
                _config.Save();
                _onConfigChanged();
            }) { IsChecked = pinned },
            MenuEntry.Separator(),
            new(Lang.T("Ocultar del Launchpad", "Hide from Launchpad"), () =>
            {
                _config.HiddenApps.Add(app.Id);
                _config.Save();
                ShowApps();
            }),
            new(Lang.T("Desinstalar…", "Uninstall…"), () => Uninstall(app)),
        };

        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var origin = cell.PointToScreen(new Point(0, 0));
        var size = cell.RenderSize;
        // Below the icon looks more natural here than above.
        var anchor = new Rect(origin.X / scale, origin.Y / scale + size.Height * 0.75, size.Width * cell.RenderTransform.Value.M11, 0);
        DockMenu.Show(entries, anchor, below: true);
    }

    /// <summary>Asks first; then removes a Store app, or runs a program's own uninstaller.</summary>
    private void Uninstall(LaunchApp app)
    {
        var (kind, command) = Uninstaller.Find(app);
        if (kind == Uninstaller.Kind.Unknown)
        {
            _confirming = true;
            var openSettings = MessageBox.Show(this,
                Lang.T($"No he encontrado el desinstalador de «{app.Name}».\n\n¿Quieres abrir la lista de apps instaladas de Windows para desinstalarla desde ahí?",
                       $"I couldn't find the uninstaller for “{app.Name}”.\n\nDo you want to open Windows' list of installed apps to uninstall it from there?"),
                Lang.T("Desinstalar", "Uninstall"), MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;
            _confirming = false;
            if (!openSettings) return;
            FadeOutAndClose(giveFocusBack: false);
            Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
            return;
        }

        var question = kind == Uninstaller.Kind.Store
            ? Lang.T($"¿Quieres desinstalar «{app.Name}»?\n\nSe borrará del equipo con sus datos.", $"Do you want to uninstall “{app.Name}”?\n\nIt will be removed from this computer with its data.")
            : Lang.T($"¿Quieres desinstalar «{app.Name}»?\n\nSe abrirá su desinstalador.", $"Do you want to uninstall “{app.Name}”?\n\nIts uninstaller will open.");
        _confirming = true;
        var yes = MessageBox.Show(this, question, Lang.T("Desinstalar", "Uninstall"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        _confirming = false;
        if (!yes) return;

        FadeOutAndClose(giveFocusBack: false);
        AppCatalog.Forget(); // the list is read again next time
        if (kind == Uninstaller.Kind.Program)
        {
            try { Uninstaller.RunUninstaller(command!); }
            catch (Exception ex) { MessageBox.Show(Lang.T($"No se pudo abrir el desinstalador de «{app.Name}».", $"Couldn't open the uninstaller for “{app.Name}”.") + $"\n\n{ex.Message}", "CleanDock", MessageBoxButton.OK, MessageBoxImage.Warning); }
            return;
        }

        var dispatcher = Dispatcher;
        Task.Run(() =>
        {
            var error = Uninstaller.RemoveStoreApp(app);
            AppCatalog.Forget();
            if (error is not null)
                dispatcher.BeginInvoke(() => MessageBox.Show(Lang.T($"No se pudo desinstalar «{app.Name}».", $"Couldn't uninstall “{app.Name}”.") + $"\n\n{error}", "CleanDock", MessageBoxButton.OK, MessageBoxImage.Warning));
        });
    }

    private void Open(LaunchApp app)
    {
        try
        {
            Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(Lang.T($"No se pudo abrir «{app.Name}».", $"Couldn't open “{app.Name}”.") + $"\n\n{ex.Message}", "CleanDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        FadeOutAndClose(giveFocusBack: false);
    }

    // ---------------------------------------------------------------- Pages and keys

    private void ChangePageBy(int delta, bool fromWheel = false)
    {
        // One wheel "flick" sends several notches; turn only one page per flick.
        if (fromWheel)
        {
            if (DateTime.Now - _lastWheel < TimeSpan.FromMilliseconds(350)) return;
            _lastWheel = DateTime.Now;
        }
        GoToPage(Math.Clamp(_page + delta, 0, _pageCount - 1), animate: true);
    }

    private void GoToPage(int page, bool animate)
    {
        _page = page;
        StartMagnifying();
        if (animate) Animate(_slide, TranslateTransform.XProperty, -page * PageWidth, 320);
        else
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = -page * PageWidth;
        }

        _dots.Children.Clear();
        if (_pageCount < 2) return;
        for (var i = 0; i < _pageCount; i++)
        {
            var target = i;
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(5),
                Fill = new SolidColorBrush(Color.FromArgb(i == page ? (byte)0xF0 : (byte)0x60, 0xFF, 0xFF, 0xFF)),
                Cursor = Cursors.Hand,
            };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                GoToPage(target, animate: true);
            };
            _dots.Children.Add(dot);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                FadeOutAndClose();
                e.Handled = true;
                break;
            case Key.Enter when _shown.Count > 0 && _search.Text.Trim().Length > 0:
                Open(_shown[0]);
                e.Handled = true;
                break;
            case Key.Right or Key.PageDown when _search.Text.Length == 0:
                ChangePageBy(1);
                e.Handled = true;
                break;
            case Key.Left or Key.PageUp when _search.Text.Length == 0:
                ChangePageBy(-1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Closes it; giveFocusBack: the window that was in front before comes back to the front.</summary>
    private void FadeOutAndClose(bool giveFocusBack = true)
    {
        if (_closing) return;
        _closing = true;
        DockMenu.CloseAll();
        _current = null;

        var back = _returnTo;
        _returnTo = IntPtr.Zero;
        if (giveFocusBack && back != IntPtr.Zero && AppWindows.Exists(back))
        {
            if (AppWindows.IsMinimized(back) && !_returnToWasMinimized) AppWindows.Activate(back);
            Native.ForceForeground(back);
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130));
        fade.Completed += (_, _) => Close();
        _content.BeginAnimation(OpacityProperty, fade);
        Animate(_zoom, ScaleTransform.ScaleXProperty, 1.04, 130);
        Animate(_zoom, ScaleTransform.ScaleYProperty, 1.04, 130);
    }

    private static void Animate(Animatable target, DependencyProperty property, double to, int milliseconds) =>
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

    private static void Animate(UIElement target, DependencyProperty property, double to, int milliseconds) =>
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
}
