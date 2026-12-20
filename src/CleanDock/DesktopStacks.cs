using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace CleanDock;

/// <summary>
/// The Mac's desktop stacks: the files on the desktop gathered into piles by kind (or by date), down the right
/// side of the main screen. Nothing is moved: the files stay where they are, CleanDock only draws them grouped.
/// While stacks are on, Windows' own desktop icons are hidden and a layer of CleanDock's, right above the
/// wallpaper and under every window, shows the stacks instead. A click opens a stack in place; double-click opens
/// a file; files can be dragged out and dropped in. Turned off, Windows' desktop is back exactly as it was.
/// </summary>
internal static class DesktopStacks
{
    private static Func<DockConfig>? _config;
    private static DesktopLayer? _layer;
    private static readonly List<FileSystemWatcher> Watchers = [];
    private static DispatcherTimer? _refreshSoon;

    public static bool IsOn => _layer is not null;

    public static void Init(Func<DockConfig> config) => _config = config;

    /// <summary>Turns the stacks on or off as the settings say (and regroups them).</summary>
    public static void Apply(DockConfig config)
    {
        if (config.DesktopStacks != IsOn) DesktopHide.Reveal(); // the desktop changes hands: show it as it is first
        if (!config.DesktopStacks)
        {
            if (_layer is not null)
            {
                _layer.Close();
                _layer = null;
            }
            foreach (var watcher in Watchers) watcher.Dispose();
            Watchers.Clear();
            DesktopIcons.Restore();
            return;
        }

        if (_layer is null)
        {
            _layer = new DesktopLayer(config);
            _layer.Show();
            Watch();
        }
        else _layer.Regroup(config);
        DesktopIcons.Hide();
    }

    /// <summary>Saves a change made from a menu and shows it.</summary>
    public static void Change(Action<DockConfig> change)
    {
        if (_config is null) return;
        var config = _config();
        change(config);
        config.Save();
        Apply(config);
    }

    /// <summary>The folders whose files are on the desktop: the user's own and the one shared by everyone.</summary>
    public static IEnumerable<string> Folders()
    {
        if (FoldersForTests is { } test)
        {
            foreach (var folder in test) yield return folder;
            yield break;
        }
        foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) yield return folder;
    }

    /// <summary>Other folders in place of the desktop's, to draw the stacks off screen for a test.</summary>
    internal static IReadOnlyList<string>? FoldersForTests { get; set; }
#if DEBUG
        // Development builds only: a demo folder in place of the real desktop (for recordings), never the user's files.
        = Environment.GetEnvironmentVariable("CLEANDOCK_DEMO_DESKTOP") is { Length: > 0 } demo && Directory.Exists(demo) ? [demo] : null;
#endif

    public static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    private static void Watch()
    {
        foreach (var folder in Folders())
        {
            try
            {
                var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                FileSystemEventHandler changed = (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshSoon);
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Changed += changed;
                watcher.Renamed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshSoon);
                watcher.EnableRaisingEvents = true;
                Watchers.Add(watcher);
            }
            catch (Exception)
            {
                // A folder that can't be watched: it still shows, it just won't update on its own.
            }
        }
    }

    private static void RefreshSoon()
    {
        _refreshSoon ??= new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) =>
        {
            _refreshSoon!.Stop();
            _layer?.Reload();
        }, Dispatcher.CurrentDispatcher);
        _refreshSoon.Stop();
        _refreshSoon.Start();
    }

    /// <summary>Starts renaming a file that just appeared (a new folder made from the desktop menu).</summary>
    public static void RenameWhenShown(string path) => _layer?.RenameWhenShown(path);

    /// <summary>Hides the stacks (the layer stays, to take the click that brings them back), or shows them.</summary>
    public static void SetHidden(bool hidden) => _layer?.SetHidden(hidden);

    /// <summary>The one file (not a stack) chosen on the stacks' desktop, for Quick Look.</summary>
    public static string? SelectedFile => _layer?.SelectedFile;

    // ---------------------------------------------------------------- Grouping

    internal sealed record Group(string Key, string Title, List<StackFile> Files);

    private static readonly (string Key, string[] Extensions)[] Kinds =
    [
        ("documents", [".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".pages", ".epub", ".tex"]),
        ("images", [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff", ".svg", ".ico", ".avif", ".raw", ".cr2", ".nef", ".psd"]),
        ("screenshots", []),
        ("pdf", [".pdf"]),
        ("spreadsheets", [".xls", ".xlsx", ".xlsm", ".csv", ".ods", ".numbers"]),
        ("presentations", [".ppt", ".pptx", ".odp", ".key"]),
        ("movies", [".mp4", ".mov", ".avi", ".mkv", ".webm", ".wmv", ".m4v", ".mpg", ".mpeg"]),
        ("music", [".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma", ".opus"]),
        ("code", [".cs", ".py", ".js", ".ts", ".html", ".htm", ".css", ".json", ".xml", ".java", ".c", ".cpp", ".h", ".go", ".rs", ".ps1", ".sh", ".bat", ".cmd", ".yml", ".yaml", ".sql", ".ipynb"]),
        ("archives", [".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab"]),
        ("apps", [".lnk", ".url", ".exe", ".msi", ".appref-ms", ".msix", ".appx"]),
        ("other", []),
    ];

    private static string KindOf(StackFile file)
    {
        var name = Path.GetFileName(file.Path);
        var ext = Path.GetExtension(file.Path).ToLowerInvariant();
        if ((name.StartsWith("Captura de pantalla", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Screenshot", StringComparison.OrdinalIgnoreCase))
            && ext is ".png" or ".jpg" or ".jpeg")
            return "screenshots";
        foreach (var (key, extensions) in Kinds)
            if (extensions.Contains(ext)) return key;
        return "other";
    }

    private static string KindName(string key) => key switch
    {
        "documents" => Lang.T("Documentos", "Documents"),
        "images" => Lang.T("Imágenes", "Images"),
        "screenshots" => Lang.T("Capturas de pantalla", "Screenshots"),
        "pdf" => Lang.T("Documentos PDF", "PDF Documents"),
        "spreadsheets" => Lang.T("Hojas de cálculo", "Spreadsheets"),
        "presentations" => Lang.T("Presentaciones", "Presentations"),
        "movies" => Lang.T("Películas", "Movies"),
        "music" => Lang.T("Música", "Music"),
        "code" => Lang.T("Código", "Developer"),
        "archives" => Lang.T("Archivos comprimidos", "Archives"),
        "apps" => "Apps",
        _ => Lang.T("Otros", "Other"),
    };

    /// <summary>The groups, in order, of the desktop's files (folders aren't grouped: they stay on their own).</summary>
    public static List<Group> GroupFiles(List<StackFile> files, string by)
    {
        if (by is "modified" or "added")
        {
            DateTime When(StackFile f) => by == "added" ? f.Added : f.Modified;
            var culture = new CultureInfo(Lang.T("es-ES", "en-GB"));
            var today = DateTime.Today;
            string Bucket(DateTime d) =>
                d.Date == today ? "0|" + Lang.T("Hoy", "Today")
                : d.Date == today.AddDays(-1) ? "1|" + Lang.T("Ayer", "Yesterday")
                : d.Date > today.AddDays(-7) ? "2|" + Lang.T("Últimos 7 días", "Previous 7 Days")
                : d.Date > today.AddDays(-30) ? "3|" + Lang.T("Últimos 30 días", "Previous 30 Days")
                : d.Year == today.Year ? $"4{12 - d.Month:00}|" + culture.TextInfo.ToTitleCase(culture.DateTimeFormat.GetMonthName(d.Month))
                : $"5{9999 - d.Year:0000}|" + d.Year;
            return files.GroupBy(f => Bucket(When(f)))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Group(g.Key, g.Key[(g.Key.IndexOf('|') + 1)..], g.OrderByDescending(When).ToList()))
                .ToList();
        }

        var order = Kinds.Select(k => k.Key).ToList();
        return files.GroupBy(KindOf)
            .OrderBy(g => order.IndexOf(g.Key))
            .Select(g => new Group(g.Key, KindName(g.Key), g.OrderByDescending(f => f.Modified).ToList()))
            .ToList();
    }

    // ---------------------------------------------------------------- Pictures of the stacks

    private static readonly BlockingCollection<(List<StackFile> Files, Action<ImageSource?> Done, Dispatcher Back)> PileQueue = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> Piles = new();
    private static Thread? _pileWorker;

    /// <summary>A stack's picture (its first files piled up), made on a thread of its own and handed back.</summary>
    public static void LoadPile(List<StackFile> files, Action<ImageSource?> done)
    {
        var top = files.Take(3).ToList();
        var key = string.Join("|", top.Select(f => f.Path + f.Modified.Ticks));
        if (Piles.TryGetValue(key, out var cached))
        {
            done(cached);
            return;
        }
        if (_pileWorker is null)
        {
            _pileWorker = new Thread(() =>
            {
                foreach (var (list, callback, back) in PileQueue.GetConsumingEnumerable())
                {
                    var k = string.Join("|", list.Select(f => f.Path + f.Modified.Ticks));
                    if (!Piles.TryGetValue(k, out var pile))
                    {
                        try { pile = Stacks.Pile(list); }
                        catch (Exception) { pile = null; }
                        if (Piles.Count > 200) Piles.Clear();
                        Piles[k] = pile;
                    }
                    back.BeginInvoke(() => callback(pile));
                }
            }) { IsBackground = true, Name = "Desktop stacks" };
            _pileWorker.SetApartmentState(ApartmentState.STA);
            _pileWorker.Start();
        }
        PileQueue.Add((top, done, Dispatcher.CurrentDispatcher));
    }

    // ---------------------------------------------------------------- Moving files about

    /// <summary>Moves (or copies) files into a folder the way File Explorer does, with its progress and undo.</summary>
    public static void MoveInto(string[] paths, string folder, bool copy)
    {
        var thread = new Thread(() =>
        {
            try
            {
                var operation = new SHFILEOPSTRUCT
                {
                    wFunc = copy ? FO_COPY : FO_MOVE,
                    pFrom = string.Join("\0", paths) + "\0\0",
                    pTo = folder + "\0\0",
                    fFlags = FOF_ALLOWUNDO,
                };
                SHFileOperation(ref operation);
            }
            catch (Exception) { /* nothing moved */ }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private const uint FO_MOVE = 1, FO_COPY = 2;
    private const ushort FOF_ALLOWUNDO = 0x40;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);
}

/// <summary>
/// Windows' own desktop icons, hidden while the stacks show them instead. A note on disk says they're hidden by
/// CleanDock, so they come back however CleanDock ends (the watchdog reads it), and never when the user hid them.
/// </summary>
internal static class DesktopIcons
{
    internal static string MarkerFile => Path.Combine(Path.GetDirectoryName(DockConfig.FilePath)!, "desktop-icons-hidden.txt");

    /// <summary>The list of icons on the desktop (File Explorer's "FolderView").</summary>
    public static IntPtr ListView()
    {
        var view = FindWindowEx(TopBar.DesktopWindow(), IntPtr.Zero, "SHELLDLL_DefView", null);
        return view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    }

    public static void Hide()
    {
        if (DesktopStacks.FoldersForTests is not null) return; // a test draws the stacks off screen: the real desktop stays as it is
        var list = ListView();
        if (list == IntPtr.Zero || !IsWindowVisible(list)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerFile)!);
            File.WriteAllText(MarkerFile, "1");
        }
        catch (Exception) { }
        ShowWindow(list, SW_HIDE);
    }

    /// <summary>Shows them again, if CleanDock is the one that hid them.</summary>
    public static void Restore()
    {
        if (!File.Exists(MarkerFile)) return;
        var list = ListView();
        if (list != IntPtr.Zero) ShowWindow(list, SW_SHOWNA);
        try { File.Delete(MarkerFile); } catch (Exception) { }
    }

    private const int SW_HIDE = 0, SW_SHOWNA = 8;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);
}

/// <summary>
/// CleanDock's desktop while the stacks are on: a see-through window the size of the main screen's work area,
/// right above the wallpaper and under every window, with the stacks and loose items down its right side.
/// </summary>
internal sealed class DesktopLayer : Window
{
    private const double CellWidth = 94, CellHeight = 104, IconSide = 56;
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    private DockConfig _config;
    private readonly Canvas _canvas = new();
    private readonly DispatcherTimer _keepPlace = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<string, Cell> _cells = [];
    private readonly HashSet<string> _open = [];       // the stacks opened out
    private readonly HashSet<string> _selected = [];   // keys of the chosen cells
    private List<StackFile> _files = [];
    private List<DesktopStacks.Group> _groups = [];
    private IntPtr _hwnd;
    private Point? _pressAt;
    private Cell? _pressed;
    private bool _emptyPress;
    private string? _renameWhenShown;

    private sealed class Cell
    {
        public required string Key;
        public required FrameworkElement Element;
        public required Border IconBack;
        public required Image Icon;
        public required Border LabelBack;
        public required TextBlock Label;
        public StackFile? File;              // a file or folder
        public DesktopStacks.Group? Group;   // a stack
        public bool Placed;
        public bool Seen;
    }

    public DesktopLayer(DockConfig config)
    {
        _config = config;
        Title = "CleanDock desktop";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        // Almost clear, but not quite: the whole desktop takes clicks and drops, since Windows' icons are hidden.
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        AllowDrop = true;
        UseLayoutRounding = true;
        Content = _canvas;
        TextOptions.SetTextFormattingMode(_canvas, TextFormattingMode.Display);
        Place();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
            KeepAboveDesktop();
        };
        _keepPlace.Tick += (_, _) =>
        {
            KeepAboveDesktop();
            DesktopIcons.Hide(); // File Explorer shows them again after a refresh or a restart
        };
        _keepPlace.Start();
        Closed += (_, _) => _keepPlace.Stop();

        MouseLeftButtonDown += Press;
        MouseMove += Drag;
        MouseLeftButtonUp += (_, e) =>
        {
            if (_emptyPress && _pressAt is { } at)
            {
                var now = e.GetPosition(this);
                if (Math.Abs(now.X - at.X) + Math.Abs(now.Y - at.Y) < 6) DesktopHide.ClickedEmpty();
            }
            _emptyPress = false;
            _pressAt = null;
        };
        MouseRightButtonUp += RightClick;
        DragOver += (_, e) => { e.Effects = DropEffect(e); e.Handled = true; };
        Drop += Dropped;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        Theme.Changed += Reload;
        Lang.Changed += Reload;
        Closed += (_, _) =>
        {
            Theme.Changed -= Reload;
            Lang.Changed -= Reload;
        };

        Reload();
    }

    private void DisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        Place();
        Layout(animate: false);
    });

    /// <summary>The main screen's work area, below a menu bar that doesn't keep its own room.</summary>
    private void Place()
    {
        var work = Screens.Primary.WorkDip;
        var top = _config.ShowMenuBar && _config.MenuBarOnlyOnDesktop ? 28 : 0;
        Left = work.Left;
        Top = work.Top + top;
        Width = work.Width;
        Height = Math.Max(200, work.Height - top);
    }

    /// <summary>Right above the desktop, under every window (among CleanDock's other desktop windows, the menu bars).</summary>
    private void KeepAboveDesktop()
    {
        if (_hwnd == IntPtr.Zero) return;
        var desktop = TopBar.DesktopWindow();
        if (desktop == IntPtr.Zero) return;
        var ours = Environment.ProcessId;
        for (var w = GetWindow(desktop, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            if (w == _hwnd) return;
            if (!IsWindowVisible(w)) continue; // hidden windows in between don't count (moving it again and again made the pointer blink)
            GetWindowThreadProcessId(w, out var pid);
            if (pid != ours) break;
        }
        var above = GetWindow(desktop, GW_HWNDPREV);
        SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (above != IntPtr.Zero && above != _hwnd) SetWindowPos(_hwnd, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public void Regroup(DockConfig config)
    {
        _config = config;
        Place();
        Reload();
    }

    /// <summary>Reads the desktop folders again and lays out what changed.</summary>
    public void Reload()
    {
        var files = new List<StackFile>();
        foreach (var folder in DesktopStacks.Folders())
            files.AddRange(Stacks.Files(folder, "modified").Where(f => !Path.GetFileName(f.Path).StartsWith("~$", StringComparison.Ordinal)
                                                                     && !string.Equals(Path.GetFileName(f.Path), "desktop.ini", StringComparison.OrdinalIgnoreCase)));
        _files = files;
        _groups = DesktopStacks.GroupFiles(files.Where(f => !f.IsFolder).ToList(), _config.DesktopStacksGroupBy);
        _open.RemoveWhere(key => _groups.All(g => "stack:" + g.Key != key || g.Files.Count < 2));
        Layout(animate: _cells.Count > 0);

        if (_renameWhenShown is { } path && _cells.TryGetValue(path, out var cell))
        {
            _renameWhenShown = null;
            Rename(cell);
        }
    }

    public void RenameWhenShown(string path)
    {
        _renameWhenShown = path;
        Reload();
    }

    // ---------------------------------------------------------------- Laying out

    /// <summary>What goes down the side, in order: each stack (and, opened, its files), lone files, then folders.</summary>
    private List<(string Key, StackFile? File, DesktopStacks.Group? Group)> Sequence()
    {
        var list = new List<(string, StackFile?, DesktopStacks.Group?)>();
        foreach (var group in _groups)
        {
            if (group.Files.Count == 1)
            {
                list.Add((group.Files[0].Path, group.Files[0], null));
                continue;
            }
            var key = "stack:" + group.Key;
            list.Add((key, null, group));
            if (_open.Contains(key))
                foreach (var file in group.Files) list.Add((file.Path, file, null));
        }
        foreach (var folder in _files.Where(f => f.IsFolder).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            list.Add((folder.Path, folder, null));
        return list;
    }

    private void Layout(bool animate)
    {
        var sequence = Sequence();
        var bottomRoom = _config.Edge == DockEdge.Bottom ? 96 : 16;
        var rightRoom = _config.Edge == DockEdge.Right ? 96 : 10;
        var rows = Math.Max(1, (int)((Height - 10 - bottomRoom) / CellHeight));

        foreach (var cell in _cells.Values) cell.Seen = false;
        for (var i = 0; i < sequence.Count; i++)
        {
            var (key, file, group) = sequence[i];
            if (!_cells.TryGetValue(key, out var cell) || (cell.Group is null) != (group is null))
            {
                if (cell is not null) _canvas.Children.Remove(cell.Element);
                cell = MakeCell(key, file, group);
                _cells[key] = cell;
                _canvas.Children.Add(cell.Element);
            }
            else Update(cell, file, group);
            cell.Seen = true;

            var column = i / rows;
            var row = i % rows;
            var x = Width - rightRoom - (column + 1) * CellWidth;
            var y = 10 + row * CellHeight;
            Move(cell, x, y, animate);
        }

        foreach (var gone in _cells.Values.Where(c => !c.Seen).ToList())
        {
            _cells.Remove(gone.Key);
            _selected.Remove(gone.Key);
            if (!animate)
            {
                _canvas.Children.Remove(gone.Element);
                continue;
            }
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (_, _) => _canvas.Children.Remove(gone.Element);
            gone.Element.BeginAnimation(OpacityProperty, fade);
        }
        ShowSelection();
    }

    private static void Move(Cell cell, double x, double y, bool animate)
    {
        if (!cell.Placed || !animate)
        {
            cell.Element.BeginAnimation(Canvas.LeftProperty, null);
            cell.Element.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(cell.Element, x);
            Canvas.SetTop(cell.Element, y);
            if (!cell.Placed && animate)
            {
                cell.Element.Opacity = 0;
                cell.Element.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
            }
            cell.Placed = true;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        cell.Element.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        cell.Element.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    private Cell MakeCell(string key, StackFile? file, DesktopStacks.Group? group)
    {
        var icon = new Image { Width = IconSide, Height = IconSide, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var iconBack = new Border { Width = IconSide + 12, Height = IconSide + 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Center, Child = icon };
        var label = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32,
            MaxWidth = CellWidth - 8,
        };
        var labelBack = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = label,
            Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 270, Opacity = 0.85, Color = Colors.Black },
        };
        var stack = new StackPanel { Width = CellWidth, Background = Brushes.Transparent };
        stack.Children.Add(iconBack);
        stack.Children.Add(labelBack);
        var cell = new Cell { Key = key, Element = stack, IconBack = iconBack, Icon = icon, LabelBack = labelBack, Label = label };
        stack.Tag = cell;
        Update(cell, file, group);
        return cell;
    }

    private void Update(Cell cell, StackFile? file, DesktopStacks.Group? group)
    {
        var changed = cell.File?.Modified != file?.Modified || cell.Group?.Files.Count != group?.Files.Count
                      || (cell.Group is { } old && group is not null && old.Files.FirstOrDefault()?.Path != group.Files.FirstOrDefault()?.Path);
        cell.File = file;
        cell.Group = group;
        cell.Label.Text = group?.Title ?? file?.Name ?? "";
        if (!changed && cell.Icon.Source is not null) return;
        if (group is not null) DesktopStacks.LoadPile(group.Files, image => cell.Icon.Source = image);
        else if (file is not null) Stacks.LoadIcon(file.Path, 128, image => cell.Icon.Source = image);
    }

    private void ShowSelection()
    {
        foreach (var cell in _cells.Values)
        {
            var on = _selected.Contains(cell.Key);
            var open = cell.Group is not null && _open.Contains(cell.Key);
            cell.IconBack.Background = on ? new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x10, 0x14)) : open ? new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent;
            cell.LabelBack.Background = on ? Theme.Brush(Theme.Accent) : Brushes.Transparent;
        }
    }

    // ---------------------------------------------------------------- Mouse

    public string? SelectedFile =>
        _selected.Count == 1 && _cells.TryGetValue(_selected.First(), out var cell) && cell.File is { } file && System.IO.File.Exists(file.Path) ? file.Path : null;

    public void SetHidden(bool hidden)
    {
        if (hidden)
        {
            _open.Clear();
            _selected.Clear();
        }
        _canvas.IsHitTestVisible = !hidden;
        var fade = new DoubleAnimation(hidden ? 0 : 1, TimeSpan.FromMilliseconds(hidden ? 180 : 220)) { EasingFunction = new QuadraticEase() };
        if (hidden) fade.Completed += (_, _) => Layout(animate: false); // stacks opened out close while out of sight
        _canvas.BeginAnimation(OpacityProperty, fade);
    }

    private Cell? CellAt(Point p)
    {
        var hit = InputHitTest(p) as DependencyObject;
        while (hit is not null and not Window)
        {
            if (hit is FrameworkElement { Tag: Cell cell }) return cell;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void Press(object sender, MouseButtonEventArgs e)
    {
        // The layer never takes the keyboard: a click on it puts the desktop in front, as a click on Windows'
        // desktop does (the app before stops being the active one, and Space opens Quick Look on the file chosen).
        var desktop = TopBar.DesktopWindow();
        if (desktop != IntPtr.Zero && GetForegroundWindow() != desktop) SetForegroundWindow(desktop);
        var cell = CellAt(e.GetPosition(this));
        _pressAt = e.GetPosition(this);
        _pressed = cell;
        _emptyPress = cell is null && e.ClickCount == 1;
        if (cell is null)
        {
            _selected.Clear();
            ShowSelection();
            return;
        }

        if (e.ClickCount >= 2 && cell.File is { } file)
        {
            Open(SelectedFiles(cell));
            return;
        }

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl)
        {
            if (!_selected.Remove(cell.Key)) _selected.Add(cell.Key);
        }
        else if (!_selected.Contains(cell.Key))
        {
            _selected.Clear();
            _selected.Add(cell.Key);
        }

        if (cell.Group is not null && e.ClickCount == 1 && !ctrl)
        {
            // A click on a stack opens it out in place, or closes it, like the Mac.
            if (!_open.Remove(cell.Key)) _open.Add(cell.Key);
            Layout(animate: true);
            return;
        }
        ShowSelection();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_pressAt is not { } at || _pressed is not { } cell || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - at.X) + Math.Abs(now.Y - at.Y) < 6) return;
        _pressAt = null;
        var paths = SelectedFiles(cell).Select(f => f.Path).ToArray();
        if (paths.Length == 0) return;
        try
        {
            DragDrop.DoDragDrop(cell.Element, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception) { /* refused by the target */ }
    }

    /// <summary>The files of the chosen cells (a stack counts as all its files), or of the one given if it isn't chosen.</summary>
    private List<StackFile> SelectedFiles(Cell around)
    {
        var cells = _selected.Contains(around.Key) ? _cells.Values.Where(c => _selected.Contains(c.Key)).ToList() : [around];
        return cells.SelectMany(c => c.Group?.Files ?? (c.File is { } f ? [f] : [])).DistinctBy(f => f.Path).ToList();
    }

    private static void Open(IEnumerable<StackFile> files)
    {
        foreach (var file in files.Take(12))
        {
            try { Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true }); }
            catch (Exception) { /* nothing opens it */ }
        }
    }

    private void RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var point = e.GetPosition(this);
        var screen = PointToScreen(point);
        var cell = CellAt(point);
        if (cell is null)
        {
            DesktopMenu.Show((int)screen.X, (int)screen.Y);
            return;
        }
        if (!_selected.Contains(cell.Key))
        {
            _selected.Clear();
            _selected.Add(cell.Key);
            ShowSelection();
        }

        var scale = Screens.Scale;
        var anchor = new Rect(screen.X / scale, screen.Y / scale, 0, 0);
        var files = SelectedFiles(cell);
        var entries = new List<MenuEntry>();
        if (cell.Group is not null && _selected.Count == 1)
        {
            var open = _open.Contains(cell.Key);
            entries.Add(new MenuEntry(open ? Lang.T("Contraer agrupación", "Collapse Stack") : Lang.T("Expandir agrupación", "Expand Stack"), () =>
            {
                if (!_open.Remove(cell.Key)) _open.Add(cell.Key);
                Layout(animate: true);
            }));
            entries.Add(new MenuEntry(Lang.T($"Abrir los {files.Count}", $"Open All {files.Count}"), () => Open(files)));
        }
        else
        {
            entries.Add(new MenuEntry(Lang.T("Abrir", "Open"), () => Open(files)));
            if (files.Count == 1)
            {
                var only = files[0];
                entries.Add(new MenuEntry(Lang.T("Mostrar en el Explorador", "Show in File Explorer"), () =>
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{only.Path}\"") { UseShellExecute = true })));
                entries.Add(new MenuEntry(Lang.T("Cambiar nombre", "Rename"), () => Rename(cell)));
            }
        }
        entries.Add(new MenuEntry(Lang.T("Copiar", "Copy"), () =>
        {
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(files.Select(f => f.Path).ToArray());
            try { Clipboard.SetFileDropList(list); } catch (Exception) { }
        }));
        entries.Add(MenuEntry.Separator());
        entries.Add(new MenuEntry(Lang.T("Mover a la papelera", "Move to Trash"), () => RecycleBin.Send(files.Select(f => f.Path).ToArray(), () => { })));
        entries.Add(MenuEntry.Separator());
        if (files.Count == 1)
        {
            var only = files[0];
            entries.Add(new MenuEntry(Lang.T("Propiedades", "Properties"), () => ShellMenu.Properties(only.Path)));
        }
        entries.Add(new MenuEntry(Lang.T("Mostrar más opciones", "Show more options"), () =>
            ShellMenu.ForFiles(files.Select(f => f.Path).ToList(), (int)screen.X, (int)screen.Y)));
        if (cell.Group is not null)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(DesktopMenu.GroupByEntry());
            entries.Add(new MenuEntry(Lang.T("Dejar de apilar", "Stop Using Stacks"), () => DesktopStacks.Change(c => c.DesktopStacks = false)));
        }
        DockMenu.Show(entries, anchor, below: true, alignLeft: true);
    }

    // ---------------------------------------------------------------- Dropping files on the desktop

    private string TargetFolder(DragEventArgs e) =>
        CellAt(e.GetPosition(this)) is { File: { IsFolder: true } folder } ? folder.Path : DesktopStacks.UserDesktop;

    private DragDropEffects DropEffect(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return DragDropEffects.None;
        var target = TargetFolder(e);
        if (paths.All(p => string.Equals(Path.GetDirectoryName(p), target, StringComparison.OrdinalIgnoreCase) || string.Equals(p, target, StringComparison.OrdinalIgnoreCase)))
            return DragDropEffects.None; // already there
        var copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0
                   || !string.Equals(Path.GetPathRoot(paths[0]), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        return copy ? DragDropEffects.Copy : DragDropEffects.Move;
    }

    private void Dropped(object sender, DragEventArgs e)
    {
        var effect = DropEffect(e);
        if (effect == DragDropEffects.None || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        DesktopStacks.MoveInto(paths, TargetFolder(e), copy: effect == DragDropEffects.Copy);
        e.Effects = effect;
        e.Handled = true;
    }

    // ---------------------------------------------------------------- Renaming

    private void Rename(Cell cell)
    {
        if (cell.File is not { } file) return;
        var origin = cell.LabelBack.PointToScreen(new Point(0, 0));
        var scale = Screens.Scale;
        var center = origin.X / scale + cell.LabelBack.ActualWidth / 2;
        RenameBox.Open(file.Path, new Point(center, origin.Y / scale), Reload);
    }

    // ---------------------------------------------------------------- Windows

    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint GW_HWNDPREV = 3;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}

/// <summary>A small box over a desktop item's name to type a new one: Enter keeps it, Esc leaves it as it was.</summary>
internal sealed class RenameBox : Window
{
    private readonly string _path;
    private readonly Action _done;
    private readonly TextBox _text;
    private bool _finished;

    public static void Open(string path, Point topCenter, Action done)
    {
        var box = new RenameBox(path, done);
        box.Left = topCenter.X - box.Width / 2;
        box.Top = topCenter.Y - 2;
        box.Show();
        Native.ForceForeground(new WindowInteropHelper(box).Handle);
        box.Activate();
        box._text.Focus();
    }

    private RenameBox(string path, Action done)
    {
        _path = path;
        _done = done;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 150;
        SizeToContent = SizeToContent.Height;

        var isFolder = Directory.Exists(path);
        var name = Path.GetFileName(path);
        _text = new TextBox
        {
            Text = name,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(2, 1, 2, 2),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.Brush(Theme.Accent),
        };
        Content = new Border { CornerRadius = new CornerRadius(4), Background = Brushes.White, Child = _text };

        Loaded += (_, _) =>
        {
            // The name without its extension is chosen, as File Explorer does.
            var stem = isFolder ? name.Length : Path.GetFileNameWithoutExtension(name).Length;
            _text.Select(0, stem);
        };
        _text.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Finish(keep: true);
            else if (e.Key == Key.Escape) Finish(keep: false);
        };
        Deactivated += (_, _) => Finish(keep: true);
    }

    private void Finish(bool keep)
    {
        if (_finished) return;
        _finished = true;
        var name = _text.Text.Trim();
        if (keep && name.Length > 0 && name != Path.GetFileName(_path) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            var target = Path.Combine(Path.GetDirectoryName(_path)!, name);
            try
            {
                if (Directory.Exists(_path)) Directory.Move(_path, target);
                else File.Move(_path, target);
            }
            catch (Exception)
            {
                // A name that's taken or not allowed: it stays as it was.
            }
        }
        Close();
        _done();
    }
}
