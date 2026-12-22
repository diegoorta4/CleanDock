using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// click empty space, press Esc or the Windows key to close. Drag an icon to move it (the others make room;
/// hold it at a page edge to turn the page), or onto another app to make a folder; drag it out of an open
/// folder to take it out. The order and the folders are kept in the config.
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
    private readonly Canvas _strip = new() { Background = Brushes.Transparent }; // every page side by side
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };
    private readonly Grid _folderLayer = new() { Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
    private readonly Canvas _viewport;
    private readonly Border _searchPill;
    private readonly TranslateTransform _slide = new();
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Grid _content;
    private readonly ScaleTransform _zoom = new(1.06, 1.06);

    private List<LaunchItem> _shown = [];
    private int _page;
    private int _pageCount;
    private DateTime _lastWheel;
    private bool _closing;
    private bool _closed;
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

        var built = Stopwatch.StartNew();
        _current = new Launchpad(config, onConfigChanged);
        Log($"open over {Describe(front)}, built in {built.ElapsedMilliseconds} ms");
        _current.Show();
    }

    private readonly Stopwatch _shownFor = new();
    private int _takenBack; // times the focus was taken back right after opening

    /// <summary>Which app a window belongs to, for the log.</summary>
    private static string Describe(IntPtr hwnd) =>
        hwnd == IntPtr.Zero ? "nothing" : System.IO.Path.GetFileNameWithoutExtension(AppWindows.ExePathOf(hwnd) ?? "?");

    /// <summary>What happened when it opened and closed, in %AppData%\CleanDock\launchpad.log (kept short).</summary>
    private static void Log(string what)
    {
        try
        {
            var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDock", "launchpad.log");
            if (System.IO.File.Exists(file) && new System.IO.FileInfo(file).Length > 64_000) System.IO.File.Delete(file);
            System.IO.File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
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
        var searchPill = _searchPill = new Border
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

        // Pages of icons, slid sideways inside a clipped viewport. One Canvas for all of them, so an icon
        // dragged to another place (even another page) just slides there.
        _strip.RenderTransform = _slide;
        var viewport = _viewport = new Canvas { Width = PageWidth, Height = PageHeight, ClipToBounds = true, Background = Brushes.Transparent };
        viewport.Children.Add(_strip);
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
        // An open folder, and the icon being dragged, over everything.
        Grid.SetRowSpan(_folderLayer, 3);
        layout.Children.Add(_folderLayer);
        Grid.SetRowSpan(_dragLayer, 3);
        layout.Children.Add(_dragLayer);
        _folderLayer.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CloseFolder();
        };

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
            if (_folder is not null) CloseFolder();
            else if (!searchPill.IsMouseOver) FadeOutAndClose();
        };
        MouseWheel += (_, e) =>
        {
            if (_folder is null && _press is not { Active: true }) ChangePageBy(e.Delta < 0 ? 1 : -1, fromWheel: true);
        };
        _dragTimer.Tick += (_, _) => TrackDrag();
        PreviewKeyDown += OnKey;
        Activated += (_, _) =>
        {
            // The keys go to the search box, so Esc, the arrows and typing always work.
            if (_folder is null && !_closing) Keyboard.Focus(_search);
        };
        Deactivated += (_, _) =>
        {
            if (DockMenu.IsOpen || _confirming || _closing) return;
            var now = AppWindows.Foreground();
            // Right after opening, Windows sometimes hands the focus to Start, the search or the window that was in
            // front, for an instant (the Launchpad then closed by itself, the first time). Take it back instead.
            if (_shownFor.ElapsedMilliseconds < 900 && _takenBack < 3)
            {
                _takenBack++;
                Log($"lost the focus to {Describe(now)} after {_shownFor.ElapsedMilliseconds} ms: taking it back");
                Dispatcher.BeginInvoke(TakeFocus);
                return;
            }
            // Another app took over (Alt+Tab, a click elsewhere): get out of the way. Not for our own menus.
            Log($"closed: {Describe(now)} came to the front");
            FadeOutAndClose(giveFocusBack: false);
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.HideFromAltTab(hwnd);
            Native.MakeFrostedGlass(hwnd, roundCorners: false);
        };
        Loaded += (_, _) =>
        {
            _shownFor.Start();
            TakeFocus();
            // If Windows refused the focus (the window in front keeps it), the keys would go there and the
            // Launchpad couldn't be closed with Esc: try again a moment later.
            var check = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            check.Tick += (_, _) =>
            {
                check.Stop();
                if (_closing || IsActive) return;
                Log($"not in front after 250 ms ({Describe(AppWindows.Foreground())} is): taking the focus");
                TakeFocus();
            };
            check.Start();
            Animate(_content, OpacityProperty, 1, 160);
            Animate(_zoom, ScaleTransform.ScaleXProperty, 1, 220);
            Animate(_zoom, ScaleTransform.ScaleYProperty, 1, 220);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            StopMagnifying();
            _dragTimer.Stop();
            if (_current == this) _current = null;
        };

        ShowApps();
    }

    // ---------------------------------------------------------------- Content

    /// <summary>One place in the Launchpad: an app, or a folder of apps.</summary>
    private sealed class LaunchItem
    {
        public LaunchApp? App { get; init; }
        public LaunchpadFolder? Folder { get; init; }
        public List<LaunchApp> FolderApps { get; init; } = [];

        public string Key => App?.Id ?? FolderKey(Folder!);
        public string Name => App?.Name ?? (Folder!.Name.Length > 0 ? Folder.Name : Lang.T("Carpeta", "Folder"));
    }

    private static string FolderKey(LaunchpadFolder folder) => "folder:" + folder.Id;

    /// <summary>A cell on screen: where it is (its index) and the parts the magnifier and the dragging move.</summary>
    private sealed class LaunchCell(LaunchItem item, Border cell, FrameworkElement icon, ScaleTransform zoom)
    {
        public LaunchItem Item { get; } = item;
        public Border Cell { get; } = cell;
        public FrameworkElement Icon { get; } = icon;
        public ScaleTransform Zoom { get; } = zoom;
        public int Index { get; set; } = -1; // -1: inside an open folder
    }

    private readonly List<LaunchCell> _cells = []; // the main pages, in order

    private bool Searching => _search.Text.Trim().Length > 0;

    /// <summary>The Launchpad's places in the user's order: folders, then apps not in a folder; new apps at the end, by name.</summary>
    private List<LaunchItem> BuildItems()
    {
        var all = AppCatalog.Apps(_config.HiddenApps);
        var byId = new Dictionary<string, LaunchApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in all) byId.TryAdd(app.Id, app);

        var folders = new Dictionary<string, LaunchItem>(StringComparer.OrdinalIgnoreCase);
        var inFolder = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in _config.LaunchpadFolders)
        {
            var apps = folder.Apps.Where(byId.ContainsKey).Where(inFolder.Add).Select(id => byId[id]).ToList();
            if (apps.Count > 0) folders[FolderKey(folder)] = new LaunchItem { Folder = folder, FolderApps = apps };
        }

        var items = new List<LaunchItem>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _config.LaunchpadOrder)
        {
            if (!placed.Add(key)) continue;
            if (folders.TryGetValue(key, out var f)) items.Add(f);
            else if (byId.TryGetValue(key, out var app) && !inFolder.Contains(key)) items.Add(new LaunchItem { App = app });
        }
        foreach (var f in folders.Values.Where(f => placed.Add(f.Key))) items.Add(f);
        foreach (var app in all.Where(a => !inFolder.Contains(a.Id) && placed.Add(a.Id))) items.Add(new LaunchItem { App = app });
        return items;
    }

    /// <summary>All places in pages, or, while searching, the matching apps (folders' too) on one page, best first.</summary>
    private void ShowApps() => ShowApps(keepPage: false);

    private void ShowApps(bool keepPage)
    {
        var text = _search.Text.Trim();
        _shown = text.Length == 0
            ? BuildItems()
            : AppCatalog.Apps(_config.HiddenApps).Where(a => AppCatalog.Matches(a, text)).OrderByDescending(a => AppCatalog.StartsWith(a, text))
                .Take(Columns * Rows).Select(a => new LaunchItem { App = a }).ToList();

        _strip.Children.Clear();
        _cells.Clear();
        _pageCount = Math.Max(1, (int)Math.Ceiling(_shown.Count / (double)(Columns * Rows)));
        _strip.Width = _pageCount * PageWidth;
        _strip.Height = PageHeight;
        for (var i = 0; i < _shown.Count; i++)
        {
            var cell = CreateCell(_shown[i], highlighted: text.Length > 0 && i == 0);
            cell.Index = i;
            _cells.Add(cell);
            _strip.Children.Add(cell.Cell);
            Place(cell, animate: false);
        }

        if (text.Length > 0 && _shown.Count == 0)
        {
            var none = new Grid { Width = PageWidth, Height = PageHeight };
            none.Children.Add(new TextBlock
            {
                Text = Lang.T("Sin resultados", "No results"),
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            _strip.Children.Add(none);
        }

        GoToPage(keepPage ? Math.Min(_page, _pageCount - 1) : 0, animate: false);
        if (_folder is not null) RefreshFolder();
    }

    private static Point SlotPosition(int index)
    {
        var page = index / (Columns * Rows);
        var onPage = index % (Columns * Rows);
        return new Point(page * PageWidth + onPage % Columns * CellWidth + 7, onPage / Columns * CellHeight + 7);
    }

    /// <summary>Puts a cell at its index's place; animate: it slides there, as the others make room.</summary>
    private static void Place(LaunchCell cell, bool animate)
    {
        var at = SlotPosition(cell.Index);
        if (animate)
        {
            Animate(cell.Cell, Canvas.LeftProperty, at.X, 220);
            Animate(cell.Cell, Canvas.TopProperty, at.Y, 220);
            return;
        }
        cell.Cell.BeginAnimation(Canvas.LeftProperty, null);
        cell.Cell.BeginAnimation(Canvas.TopProperty, null);
        Canvas.SetLeft(cell.Cell, at.X);
        Canvas.SetTop(cell.Cell, at.Y);
    }

    /// <summary>An app's icon, or a folder's: a frosted rounded square with its first nine apps in small.</summary>
    private static FrameworkElement IconFor(LaunchItem item, double size)
    {
        if (item.App is { } app)
        {
            var image = new Image
            {
                Source = AppCatalog.Icon(app),
                Width = size,
                Height = size,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35 },
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        var grid = new UniformGrid { Rows = 3, Columns = 3 };
        foreach (var inside in item.FolderApps.Take(9))
        {
            var mini = new Image { Source = AppCatalog.Icon(inside), Margin = new Thickness(size * 0.025) };
            RenderOptions.SetBitmapScalingMode(mini, BitmapScalingMode.HighQuality);
            grid.Children.Add(mini);
        }
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.24),
            Background = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(size * 0.1),
            Child = grid,
        };
    }

    private LaunchCell CreateCell(LaunchItem item, bool highlighted)
    {
        // Scaled around its centre, so the centre never moves and the magnifier can measure from it.
        var zoom = new ScaleTransform(1, 1);
        var icon = IconFor(item, IconSize);
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        icon.RenderTransform = zoom;

        var name = new TextBlock
        {
            Text = item.Name,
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

        var border = new Border
        {
            Width = CellWidth - 14,
            Height = CellHeight - 14,
            CornerRadius = new CornerRadius(14),
            Background = highlighted ? HighlightBrush : Brushes.Transparent,
            Child = stack,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        var cell = new LaunchCell(item, border, icon, zoom);

        // Press: shrink a little, like the Mac. Release without moving: open it. Move: drag it.
        border.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            border.RenderTransform = new ScaleTransform(0.92, 0.92);
            _press = new Press(cell, e.GetPosition(_dragLayer), FromFolder: cell.Index < 0);
            border.CaptureMouse();
        };
        border.MouseMove += (_, e) =>
        {
            if (_press?.Cell == cell) DragMove(e.GetPosition(_dragLayer));
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_press?.Cell != cell) return;
            var dragged = _press.Active;
            EndPress();
            if (dragged) return;
            if (item.App is { } app) Open(app);
            else OpenFolder(item, rename: false);
        };
        border.LostMouseCapture += (_, _) =>
        {
            if (_press?.Cell == cell && !_handingOver) EndPress();
        };
        border.MouseLeave += (_, _) =>
        {
            if (_press?.Cell != cell) border.RenderTransform = new ScaleTransform(1, 1);
        };
        border.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_press is null) ShowMenu(cell);
        };
        return cell;
    }

    private static readonly Brush HighlightBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    // ---------------------------------------------------------------- Dragging

    /// <summary>A press on a cell; Active once it has moved far enough to be a drag.</summary>
    private sealed record Press(LaunchCell Cell, Point Start, bool FromFolder)
    {
        public bool Active { get; set; }
    }

    private Press? _press;
    private FrameworkElement? _ghost;
    private bool _handingOver; // the drag moves from a cell in a folder to its new cell in the pages
    private readonly System.Windows.Threading.DispatcherTimer _dragTimer = new(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };

    private LaunchCell? _hover;          // the icon the dragged app is held over, to make a folder
    private DateTime _hoverSince;
    private bool _hoverReady;            // held long enough: dropping makes (or fills) a folder
    private int _pendingSlot = -1;       // where it would move to, once the pointer stays there a moment
    private DateTime _pendingSince;
    private int _edge;                   // -1 / 1: held at the left / right edge, to turn the page
    private DateTime _edgeSince;

    private void DragMove(Point at)
    {
        var press = _press!;
        if (!press.Active)
        {
            if ((at - press.Start).Length < 6 || Searching) return;
            press.Active = true;
            press.Cell.Cell.RenderTransform = new ScaleTransform(1, 1);
            press.Cell.Cell.Opacity = 0; // its place stays empty while it's carried
            _ghost = IconFor(press.Cell.Item, IconSize * 1.08);
            _ghost.Opacity = 0.92;
            _dragLayer.Children.Add(_ghost);
            _dragTimer.Start();
        }

        Canvas.SetLeft(_ghost!, at.X - IconSize * 0.54);
        Canvas.SetTop(_ghost!, at.Y - IconSize * 0.54);
        TrackDrag();
    }

    /// <summary>Where the dragged icon is: over another icon (a folder after a moment), between icons (they make room) or at a page edge.</summary>
    private void TrackDrag()
    {
        if (_press is not { Active: true } press) return;

        if (press.FromFolder)
        {
            // Carried out of the open folder: it leaves the folder and goes on being dragged in the pages.
            if (_folderPanel is not null)
            {
                var p = Mouse.GetPosition(_folderPanel);
                if (p.X < -20 || p.Y < -20 || p.X > _folderPanel.ActualWidth + 20 || p.Y > _folderPanel.ActualHeight + 20) TakeOutOfFolder(press);
            }
            return;
        }

        var s = Mouse.GetPosition(_strip);
        var x = s.X - _page * PageWidth;

        // Held at the edge: turn the page.
        var edge = x < 34 && _page > 0 ? -1 : x > PageWidth - 34 && _page < _pageCount - 1 ? 1 : 0;
        if (edge != _edge) { _edge = edge; _edgeSince = DateTime.Now; }
        else if (edge != 0 && DateTime.Now - _edgeSince > TimeSpan.FromMilliseconds(650))
        {
            GoToPage(_page + edge, animate: true);
            _edgeSince = DateTime.Now;
            return;
        }

        if (s.Y < 0 || s.Y >= PageHeight || x < 0 || x >= PageWidth)
        {
            ClearHover();
            return;
        }

        var slot = _page * Columns * Rows + (int)(s.Y / CellHeight) * Columns + (int)(x / CellWidth);
        if (slot < _cells.Count && _cells[slot] != press.Cell && press.Cell.Item.App is not null)
        {
            var target = _cells[slot];
            var centre = target.Icon.TranslatePoint(new Point(target.Icon.ActualWidth / 2, target.Icon.ActualHeight / 2), _strip);
            if ((centre - s).Length < 40)
            {
                // Over another icon: a moment later, dropping it makes a folder (or puts it in that folder).
                if (_hover != target)
                {
                    ClearHover();
                    _hover = target;
                    _hoverSince = DateTime.Now;
                }
                else if (!_hoverReady && DateTime.Now - _hoverSince > TimeSpan.FromMilliseconds(380))
                {
                    _hoverReady = true;
                    target.Cell.Background = HighlightBrush;
                    target.Zoom.ScaleX = target.Zoom.ScaleY = 1.12; // set, not animated: the magnifier sets it again later
                }
                _pendingSlot = -1;
                return;
            }
        }
        ClearHover();

        // Between icons: once the pointer rests there a moment, the others slide over to make room.
        var to = Math.Min(slot, _cells.Count - 1);
        if (to == press.Cell.Index) { _pendingSlot = -1; return; }
        if (to != _pendingSlot) { _pendingSlot = to; _pendingSince = DateTime.Now; return; }
        if (DateTime.Now - _pendingSince < TimeSpan.FromMilliseconds(200)) return;

        _pendingSlot = -1;
        _cells.Remove(press.Cell);
        _cells.Insert(to, press.Cell);
        for (var i = 0; i < _cells.Count; i++)
        {
            if (_cells[i].Index == i) continue;
            _cells[i].Index = i;
            Place(_cells[i], animate: _cells[i] != press.Cell);
        }
    }

    private void ClearHover()
    {
        if (_hover is { } h)
        {
            h.Cell.Background = Brushes.Transparent;
            h.Zoom.ScaleX = h.Zoom.ScaleY = 1;
        }
        _hover = null;
        _hoverReady = false;
    }

    /// <summary>The press ends: a drag is dropped (into a folder, or at its new place) or a click goes on to open.</summary>
    private void EndPress()
    {
        var press = _press;
        _press = null;
        if (press is null) return;
        press.Cell.Cell.ReleaseMouseCapture();
        press.Cell.Cell.RenderTransform = new ScaleTransform(1, 1);
        if (!press.Active) return;

        _dragTimer.Stop();
        if (_ghost is not null) _dragLayer.Children.Remove(_ghost);
        _ghost = null;
        press.Cell.Cell.Opacity = 1;
        _edge = 0;
        _pendingSlot = -1;

        var target = _hoverReady ? _hover : null;
        ClearHover();
        if (press.FromFolder) return; // let go inside the folder: it stays where it was
        if (target is not null) Combine(press.Cell.Item, target.Item);
        else SaveOrder();
    }

    private void SaveOrder()
    {
        if (Searching) return;
        _config.LaunchpadOrder = _cells.Select(c => c.Item.Key).ToList();
        _config.Save();
    }

    /// <summary>An app dropped on an app makes a folder of both, where the second was; dropped on a folder, it goes in.</summary>
    private void Combine(LaunchItem dragged, LaunchItem target)
    {
        if (dragged.App is not { } app) return;
        var keys = _cells.Select(c => c.Item.Key).ToList();
        keys.Remove(app.Id);
        LaunchpadFolder folder;
        var isNew = false;
        if (target.Folder is { } existing)
        {
            folder = existing;
            folder.Apps.Add(app.Id);
        }
        else
        {
            folder = new LaunchpadFolder { Name = SuggestName(target.App!, app), Apps = [target.App!.Id, app.Id] };
            _config.LaunchpadFolders.Add(folder);
            keys[keys.IndexOf(target.Key)] = FolderKey(folder);
            isNew = true;
        }
        _config.LaunchpadOrder = keys;
        _config.Save();
        ShowApps(keepPage: true);
        if (isNew && _shown.FirstOrDefault(i => i.Folder == folder) is { } made) OpenFolder(made, rename: true);
    }

    /// <summary>A name for a new folder from what its two apps are, as the Mac does from their category.</summary>
    private static string SuggestName(LaunchApp a, LaunchApp b)
    {
        (string[] Words, string Es, string En)[] kinds =
        [
            (["steam", "epic games", "riot", "valorant", "league of legends", "xbox", "minecraft", "game", "juego", "solitaire", "solitario", "ubisoft", "ea app", "battle.net", "gog"], "Juegos", "Games"),
            (["word", "excel", "powerpoint", "outlook", "onenote", "office", "acrobat", "pdf", "notion", "libreoffice", "access", "publisher"], "Oficina", "Office"),
            (["visual studio", "code", "git", "terminal", "powershell", "python", "node", "android studio", "intellij", "docker", "wsl", "pycharm", "sql"], "Programación", "Developer Tools"),
            (["edge", "chrome", "firefox", "opera", "brave", "vivaldi", "tor browser"], "Navegadores", "Browsers"),
            (["whatsapp", "telegram", "discord", "teams", "zoom", "slack", "skype", "signal", "messenger"], "Mensajes", "Social"),
            (["spotify", "vlc", "música", "music", "media player", "reproductor", "netflix", "prime video", "disney", "itunes", "audacity", "obs"], "Música y vídeo", "Entertainment"),
            (["fotos", "photos", "paint", "photoshop", "gimp", "lightroom", "clipchamp", "cámara", "camera", "blender", "figma", "canva", "davinci"], "Creatividad", "Creativity"),
        ];
        string Kind(LaunchApp app)
        {
            var name = app.Name.ToLowerInvariant();
            foreach (var kind in kinds)
                if (kind.Words.Any(w => name.Contains(w))) return Lang.T(kind.Es, kind.En);
            return "";
        }
        var first = Kind(a);
        if (first.Length > 0 && (first == Kind(b) || Kind(b).Length == 0)) return first;
        if (first.Length == 0 && Kind(b).Length > 0) return Kind(b);
        return Lang.T("Utilidades", "Utilities");
    }

    // ---------------------------------------------------------------- Folders

    private LaunchItem? _folder;        // the folder open now
    private Border? _folderPanel;
    private TextBox? _folderName;

    /// <summary>Opens a folder over the dimmed pages: its name (click to change it) and its apps.</summary>
    private void OpenFolder(LaunchItem folder, bool rename)
    {
        if (folder.Folder is null) return;
        var wasOpen = _folder is not null;
        _folder = folder;

        var name = _folderName = new TextBox
        {
            Text = folder.Name,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            SelectionBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6)),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 30,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinWidth = 300,
            MaxLength = 40,
            Margin = new Thickness(0, 0, 0, 18),
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.5 },
        };
        name.MouseLeftButtonUp += (_, e) => e.Handled = true;
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            SaveFolderName();
            Keyboard.Focus(_search);
        };

        var count = folder.FolderApps.Count;
        var columns = Math.Clamp(count, 3, 5);
        var wrap = new WrapPanel { Width = columns * CellWidth };
        foreach (var app in folder.FolderApps)
        {
            var cell = CreateCell(new LaunchItem { App = app }, highlighted: false);
            cell.Cell.Margin = new Thickness(7);
            wrap.Children.Add(cell.Cell);
        }
        var scroll = new ScrollViewer
        {
            Content = wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            MaxHeight = 3 * CellHeight,
        };
        var panel = _folderPanel = new Border
        {
            CornerRadius = new CornerRadius(30),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Child = scroll,
        };
        panel.MouseLeftButtonUp += (_, e) => e.Handled = true; // a click on the panel's background doesn't close it

        var column = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        column.Children.Add(name);
        column.Children.Add(panel);
        _folderLayer.Children.Clear();
        _folderLayer.Children.Add(column);
        _folderLayer.Visibility = Visibility.Visible;

        if (!wasOpen)
        {
            var grow = new ScaleTransform(0.86, 0.86);
            column.RenderTransform = grow;
            column.Opacity = 0;
            Animate(column, OpacityProperty, 1, 160);
            Animate(grow, ScaleTransform.ScaleXProperty, 1, 220);
            Animate(grow, ScaleTransform.ScaleYProperty, 1, 220);
            foreach (var behind in new UIElement[] { _viewport, _dots, _searchPill }) Animate(behind, OpacityProperty, 0.18, 180);
            // The pages behind blur away, like the Mac's.
            var blur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian };
            _viewport.Effect = blur;
            blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(22, TimeSpan.FromMilliseconds(200)));
        }

        if (rename)
        {
            Dispatcher.BeginInvoke(() =>
            {
                Keyboard.Focus(name);
                name.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    /// <summary>The open folder again, after its apps changed; closed if it's gone.</summary>
    private void RefreshFolder()
    {
        var id = _folder?.Folder?.Id;
        var again = _shown.FirstOrDefault(i => i.Folder?.Id == id);
        if (again is null) CloseFolder(animate: false);
        else OpenFolder(again, rename: false);
    }

    private void SaveFolderName()
    {
        if (_folder?.Folder is not { } folder || _folderName is null) return;
        var name = _folderName.Text.Trim();
        if (name.Length == 0 || name == folder.Name) return;
        folder.Name = name;
        _config.Save();
        var cell = _cells.FirstOrDefault(c => c.Item.Folder == folder);
        if (cell?.Cell.Child is StackPanel { Children: [_, TextBlock label] }) label.Text = name;
    }

    private void CloseFolder(bool animate = true)
    {
        if (_folder is null) return;
        SaveFolderName();
        _folder = null;
        _folderPanel = null;
        _folderName = null;
        var layer = _folderLayer;
        if (animate && layer.Children.Count > 0 && layer.Children[0] is UIElement column)
        {
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130));
            fade.Completed += (_, _) =>
            {
                if (_folder is not null) return; // opened again meanwhile
                layer.Children.Clear();
                layer.Visibility = Visibility.Collapsed;
            };
            column.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            layer.Children.Clear();
            layer.Visibility = Visibility.Collapsed;
        }
        foreach (var behind in new UIElement[] { _viewport, _dots, _searchPill }) Animate(behind, OpacityProperty, 1, 180);
        if (_viewport.Effect is BlurEffect blur)
        {
            var clear = new DoubleAnimation(0, TimeSpan.FromMilliseconds(animate ? 180 : 0));
            clear.Completed += (_, _) =>
            {
                if (_folder is null) _viewport.Effect = null; // no effect left on the pages: the magnifier stays smooth
            };
            blur.BeginAnimation(BlurEffect.RadiusProperty, clear);
        }
        Keyboard.Focus(_search);
    }

    /// <summary>Takes an app out of a folder and puts it right after it. A folder left with one app goes away.</summary>
    private List<string> RemoveFromFolder(LaunchApp app, LaunchItem folderItem)
    {
        var folder = folderItem.Folder!;
        folder.Apps.RemoveAll(id => string.Equals(id, app.Id, StringComparison.OrdinalIgnoreCase));
        var keys = _cells.Select(c => c.Item.Key).ToList();
        var at = keys.IndexOf(FolderKey(folder));
        if (at < 0) { at = keys.Count - 1; keys.Add(FolderKey(folder)); }
        keys.Insert(at + 1, app.Id);

        var left = folderItem.FolderApps.Where(a => a != app).ToList();
        if (left.Count <= 1)
        {
            _config.LaunchpadFolders.Remove(folder);
            if (left.Count == 1) keys[at] = left[0].Id;
            else keys.RemoveAt(at);
        }
        _config.LaunchpadOrder = keys;
        _config.Save();
        return keys;
    }

    /// <summary>Dragged out of the open folder: the folder closes and the drag goes on with the app's new cell in the pages.</summary>
    private void TakeOutOfFolder(Press press)
    {
        if (_folder is not { } folderItem || press.Cell.Item.App is not { } app) return;
        _handingOver = true; // closing the folder takes its cell (and the mouse capture) away: the drag goes on
        RemoveFromFolder(app, folderItem);
        CloseFolder(animate: false);
        ShowApps(keepPage: true);
        var cell = _cells.FirstOrDefault(c => c.Item.App?.Id == app.Id);
        if (cell is null) { _handingOver = false; EndPress(); return; }

        press.Cell.Cell.ReleaseMouseCapture();
        UpdateLayout();
        cell.Cell.Opacity = 0;
        _press = new Press(cell, press.Start, FromFolder: false) { Active = true };
        cell.Cell.CaptureMouse();
        _handingOver = false;
    }

    /// <summary>Puts a folder's apps back in the pages, where the folder was.</summary>
    private void Ungroup(LaunchItem folderItem)
    {
        var folder = folderItem.Folder!;
        var keys = _cells.Select(c => c.Item.Key).ToList();
        var at = keys.IndexOf(FolderKey(folder));
        _config.LaunchpadFolders.Remove(folder);
        if (at >= 0)
        {
            keys.RemoveAt(at);
            keys.InsertRange(at, folderItem.FolderApps.Select(a => a.Id));
        }
        _config.LaunchpadOrder = keys;
        _config.Save();
        CloseFolder(animate: false);
        ShowApps(keepPage: true);
    }

    // ---------------------------------------------------------------- Magnifier

    private const double IconSize = 96;
    /// <summary>How far (in px) from the mouse an icon still grows a little.</summary>
    private const double MagnifyRadius = 240;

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
        if (IsMouseOver && !_closing && !sliding && _folder is null && _press is not { Active: true })
        {
            var p = Mouse.GetPosition(_strip);
            var x = p.X - _page * PageWidth;
            // Only over the page, with a small margin.
            if (x > -30 && p.Y > -30 && x < PageWidth + 30 && p.Y < PageHeight + 30) mouse = p;
        }

        var settled = !sliding;
        foreach (var item in _cells)
        {
            if (item == _hover) continue; // the folder-to-be keeps its own size
            var target = 1.0;
            if (DockMenu.IsOpen) target = item.Zoom.ScaleX; // hold still while a menu is open
            else if (mouse is { } m && item.Index / (Columns * Rows) == _page)
            {
                var centre = item.Icon.TranslatePoint(new Point(IconSize / 2, IconSize / 2), _strip);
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

    private void ShowMenu(LaunchCell launchCell)
    {
        var cell = launchCell.Cell;
        if (launchCell.Item.Folder is not null)
        {
            var folderItem = launchCell.Item;
            ShowMenuAt(cell, [
                new(Lang.T("Abrir", "Open"), () => OpenFolder(folderItem, rename: false)),
                new(Lang.T("Cambiar nombre", "Rename"), () => OpenFolder(folderItem, rename: true)),
                MenuEntry.Separator(),
                new(Lang.T("Deshacer la carpeta", "Ungroup Folder"), () => Ungroup(folderItem)),
            ]);
            return;
        }

        var app = launchCell.Item.App!;
        var inFolder = launchCell.Index < 0 ? _folder : null;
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
                ShowApps(keepPage: true);
            }),
            new(Lang.T("Desinstalar…", "Uninstall…"), () => Uninstall(app)),
        };
        if (inFolder is not null)
            entries.Insert(2, new(Lang.T("Sacar de la carpeta", "Remove from Folder"), () =>
            {
                RemoveFromFolder(app, inFolder);
                ShowApps(keepPage: true);
            }));
        ShowMenuAt(cell, entries);
    }

    private void ShowMenuAt(FrameworkElement cell, IReadOnlyList<MenuEntry> entries)
    {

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
            case Key.Escape when _folder is not null:
                CloseFolder();
                e.Handled = true;
                break;
            case Key.Escape:
                FadeOutAndClose();
                e.Handled = true;
                break;
            case Key.Enter when _folder is null && _shown.Count > 0 && Searching && _shown[0].App is { } first:
                Open(first);
                e.Handled = true;
                break;
            case Key.Right or Key.PageDown when _search.Text.Length == 0 && _folder is null:
                ChangePageBy(1);
                e.Handled = true;
                break;
            case Key.Left or Key.PageUp when _search.Text.Length == 0 && _folder is null:
                ChangePageBy(-1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Brings the Launchpad to the front with the keys in its search box.</summary>
    private void TakeFocus()
    {
        if (_closing) return;
        Native.ForceForeground(new WindowInteropHelper(this).Handle);
        Activate();
        if (_folder is null)
        {
            _search.Focus();
            Keyboard.Focus(_search);
        }
    }

    /// <summary>Closes it; giveFocusBack: the window that was in front before comes back to the front.</summary>
    private void FadeOutAndClose(bool giveFocusBack = true)
    {
        if (_closing) return;
        _closing = true;
        Log($"closing after {_shownFor.ElapsedMilliseconds} ms");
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
        // If the fade never ends (nothing is being drawn, for example under a full-screen game), close anyway.
        var fallback = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        fallback.Tick += (_, _) => { fallback.Stop(); if (!_closed) { Log("the fade didn't end: closed anyway"); Close(); } };
        fallback.Start();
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
