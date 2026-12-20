using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// Quick Look, like the Mac's: select a file in File Explorer (or on the desktop) and press Space to see it large (pictures, PDFs,
/// videos and music, text and code; anything else as its big icon and details). Space or Esc closes it;
/// the arrow keys move the selection in File Explorer and the preview follows.
/// </summary>
/// <remarks>
/// File Explorer keeps the keyboard the whole time (the preview never takes focus), so Space is watched with a
/// low-level keyboard hook, and only taken when File Explorer is in front with its file list focused (not
/// while a name is being typed in the address bar, the search box or a rename).
/// </remarks>
internal static class QuickLook
{
    private static IntPtr _hook;
    private static HookProc? _proc;
    private static QuickLookWindow? _window;
    private static IntPtr _explorer;    // the File Explorer window the preview belongs to
    private static readonly UIntPtr OwnSpace = new(0xC1EA); // a Space sent back by CleanDock itself

    public static bool IsOpen => _window is not null;

    /// <summary>Space in File Explorer opens Quick Look (or not).</summary>
    public static void Enable(bool on)
    {
        if (on && _hook == IntPtr.Zero)
        {
            _proc = Hook;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
        }
        else if (!on && _hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            Close();
        }
    }

    public static void Close()
    {
        var window = _window;
        _window = null;
        window?.Close();
    }

    private static IntPtr Hook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && (int)message is WM_KEYDOWN)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            if (key.dwExtraInfo != OwnSpace)
            {
                if (key.vkCode == VK_SPACE && !Modifiers() && ExplorerListFocused(out var explorer))
                {
                    Application.Current.Dispatcher.BeginInvoke(() => SpacePressed(explorer));
                    return 1; // File Explorer doesn't get it (it's handed back if there's nothing to show)
                }
                if (key.vkCode == VK_ESCAPE && _window is not null && GetForegroundWindow() == _explorer)
                {
                    Application.Current.Dispatcher.BeginInvoke(Close);
                    return 1;
                }
                if (_window is not null && key.vkCode is VK_LEFT or VK_UP or VK_RIGHT or VK_DOWN or VK_HOME or VK_END)
                    Application.Current.Dispatcher.BeginInvoke(FollowSelectionSoon); // File Explorer moves the selection first
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static void SpacePressed(IntPtr explorer)
    {
        if (_window is not null)
        {
            Close(); // Space again: closed, like the Mac's
            return;
        }

        var path = SelectedPath(explorer);
        if (path is null)
        {
            // Nothing to show: File Explorer gets its Space after all.
            keybd_event((byte)VK_SPACE, 0, 0, OwnSpace);
            keybd_event((byte)VK_SPACE, 0, KEYEVENTF_KEYUP, OwnSpace);
            return;
        }

        _explorer = explorer;
        _window = new QuickLookWindow(explorer, () =>
        {
            _window = null;
        });
        _window.ShowFile(path, first: true);
    }

    private static DispatcherTimer? _follow;

    private static void FollowSelectionSoon()
    {
        _follow ??= new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Normal, (_, _) =>
        {
            _follow!.Stop();
            if (_window is null) return;
            if (SelectedPath(_explorer) is { } path) _window.ShowFile(path, first: false);
        }, Dispatcher.CurrentDispatcher);
        _follow.Stop();
        _follow.Start();
    }

    private static bool Modifiers() =>
        (GetAsyncKeyState(0x10) & 0x8000) != 0 || (GetAsyncKeyState(0x11) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x12) & 0x8000) != 0 || (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

    /// <summary>
    /// File Explorer is in front with its list of files focused (not a box being typed in), or the desktop is,
    /// with its icons focused.
    /// </summary>
    private static bool ExplorerListFocused(out IntPtr explorer)
    {
        explorer = GetForegroundWindow();
        var desktop = IsDesktop(explorer);
        // With stacks on, the desktop's files are CleanDock's own: a file chosen there is the one to show.
        if (desktop && DesktopStacks.IsOn) return DesktopStacks.SelectedFile is not null;
        if (!desktop && ClassOf(explorer) != "CabinetWClass") return false;
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        var thread = GetWindowThreadProcessId(explorer, out _);
        if (!GetGUIThreadInfo(thread, ref info) || info.hwndFocus == IntPtr.Zero) return false;
        if (desktop) return ClassOf(info.hwndFocus) == "SysListView32";
        return ClassOf(info.hwndFocus) == "DirectUIHWND" || InModernView(info.hwndFocus, explorer);
    }

    /// <summary>
    /// Home and Gallery are drawn by WinUI inside a FileExplorer_FolderViewIsland; the address bar and the search
    /// box are WinUI too, but outside it. So focus inside the island means the list, never a box being typed in.
    /// </summary>
    private static bool InModernView(IntPtr focus, IntPtr explorer)
    {
        for (var hwnd = focus; hwnd != IntPtr.Zero && hwnd != explorer; hwnd = GetParent(hwnd))
            if (ClassOf(hwnd) == "FileExplorer_FolderViewIsland") return true;
        return false;
    }

    /// <summary>
    /// In Home the shell doesn't always say what's selected; the focused entry's name, found among Home's items
    /// (recent files, Quick access), says it instead.
    /// </summary>
    private static string? FocusedHomeItem(dynamic window)
    {
        try
        {
            var focused = System.Windows.Automation.AutomationElement.FocusedElement;
            var name = focused?.Current.Name;
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (dynamic item in window.Document.Folder.Items())
            {
                string itemName = item.Name;
                if (!string.Equals(itemName, name, StringComparison.CurrentCultureIgnoreCase)
                    && !name.StartsWith(itemName + ",", StringComparison.CurrentCultureIgnoreCase)) continue;
                string path = item.Path;
                if (File.Exists(path) || Directory.Exists(path)) return path;
            }
        }
        catch (Exception ex)
        {
            Log($"home selection: {ex.Message}");
        }
        return null;
    }

    private static bool IsDesktop(IntPtr hwnd) => ClassOf(hwnd) is "Progman" or "WorkerW";

    /// <summary>The first file or folder selected on the desktop, through the shell's own window list.</summary>
    private static string? DesktopSelection()
    {
        try
        {
            dynamic? shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            if (shell is null) return null;
            object windows = shell.Windows();
            // FindWindowSW(CSIDL_DESKTOP, empty, SWC_DESKTOP, out hwnd, SWFO_NEEDDISPATCH): the desktop's view.
            object?[] args = [0, null, 8, 0, 1];
            var byRef = new System.Reflection.ParameterModifier(5);
            byRef[3] = true;
            dynamic? desktop = windows.GetType().InvokeMember("FindWindowSW", System.Reflection.BindingFlags.InvokeMethod,
                null, windows, args, [byRef], null, null);
            if (desktop is null) return null;
            dynamic items = desktop.Document.SelectedItems();
            if (items.Count == 0) return null;
            string path = items.Item(0).Path;
            return File.Exists(path) || Directory.Exists(path) ? path : null;
        }
        catch (Exception ex)
        {
            Log($"desktop selection: {ex.Message}");
            return null;
        }
    }

    /// <summary>What kept a preview from showing, in %AppData%\CleanDock\quicklook.log (kept short).</summary>
    internal static void Log(string what)
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDock", "quicklook.log");
            if (File.Exists(file) && new FileInfo(file).Length > 64_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The first selected file or folder in that File Explorer window (its tab in front), or null.</summary>
    private static string? SelectedPath(IntPtr explorer)
    {
        if (IsDesktop(explorer)) return DesktopStacks.IsOn ? DesktopStacks.SelectedFile : DesktopSelection();
        try
        {
            var activeTab = FindWindowEx(explorer, IntPtr.Zero, "ShellTabWindowClass", null);
            dynamic? shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            if (shell is null) return null;
            foreach (dynamic window in shell.Windows())
            {
                try
                {
                    if (new IntPtr((long)window.HWND) != explorer) continue;
                    // Windows 11 has tabs: every tab is a "window" with the same handle; the one in front is wanted.
                    if (activeTab != IntPtr.Zero && TabOf(window) is { } tab && tab != activeTab) continue;
                    dynamic items = window.Document.SelectedItems();
                    if (items.Count == 0) return FocusedHomeItem(window);
                    string path = items.Item(0).Path;
                    return File.Exists(path) || Directory.Exists(path) ? path : null;
                }
                catch (Exception)
                {
                    // A window going away, or not a folder view (Home, a search still running): the next one.
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    private static IntPtr? TabOf(object window)
    {
        try
        {
            if (window is not IServiceProvider provider) return null;
            var service = SID_STopLevelBrowser;
            var iid = IID_IShellBrowser;
            if (provider.QueryService(ref service, ref iid, out var browser) != 0 || browser == IntPtr.Zero) return null;
            try
            {
                var ole = (IOleWindow)Marshal.GetObjectForIUnknown(browser);
                return ole.GetWindow(out var hwnd) == 0 ? hwnd : null;
            }
            finally
            {
                Marshal.Release(browser);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    internal static bool IsForeground(IntPtr hwnd) => GetForegroundWindow() == hwnd;

    // ---------------------------------------------------------------- Native

    private static Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj);
    }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enterMode);
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const uint VK_SPACE = 0x20, VK_ESCAPE = 0x1B, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_HOME = 0x24, VK_END = 0x23;
    private const uint KEYEVENTF_KEYUP = 0x2;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);
}

/// <summary>The Quick Look window: frosted glass, the file's name on top with "Open with…", the preview below.</summary>
internal sealed class QuickLookWindow : Window
{
    private static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly string[] Pictures = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".heic", ".jfif"];
    private static readonly string[] Videos = [".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".3gp"];
    private static readonly string[] Sounds = [".mp3", ".wav", ".m4a", ".wma", ".aac", ".flac", ".ogg"];
    private const double TitleHeight = 40;

    private readonly IntPtr _explorer;
    private readonly Action _closed;
    private readonly TextBlock _title = new();
    private readonly Border _openWith = new();
    private readonly Border _body = new() { ClipToBounds = true };
    private readonly DispatcherTimer _watch = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
    private string? _path;
    private MediaElement? _media;
    private int _generation; // a newer file shown since an older one started loading

    public QuickLookWindow(IntPtr explorer, Action closed)
    {
        _explorer = explorer;
        _closed = closed;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;

        _title.FontFamily = Font;
        _title.FontSize = 13;
        _title.FontWeight = FontWeights.SemiBold;
        _title.Foreground = Theme.Brush(Theme.TextColor);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;

        var dot = WindowPreview.CloseDot();
        dot.MouseLeftButtonUp += (_, _) => QuickLook.Close();
        // The name, shortened with "…" when it doesn't fit, and the red dot right after it.
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(dot, Dock.Right);
        var titleRow = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(14, 0, 10, 0), LastChildFill = true };
        titleRow.Children.Add(dot);
        titleRow.Children.Add(_title);

        _openWith.CornerRadius = new CornerRadius(6);
        _openWith.Padding = new Thickness(10, 3, 10, 4);
        _openWith.Margin = new Thickness(0, 0, 10, 0);
        _openWith.HorizontalAlignment = HorizontalAlignment.Right;
        _openWith.VerticalAlignment = VerticalAlignment.Center;
        _openWith.Background = Theme.Brush(Theme.HoverFill);
        _openWith.Cursor = Cursors.Hand;
        _openWith.MouseEnter += (_, _) => _openWith.Background = Theme.Brush(Theme.PressedFill);
        _openWith.MouseLeave += (_, _) => _openWith.Background = Theme.Brush(Theme.HoverFill);
        _openWith.MouseLeftButtonUp += (_, _) => OpenFile();

        // Name in the middle, "Open with…" on the right, never on top of each other: a space as wide as the button
        // on the left keeps the name centred, and gives way when the window is narrow (a portrait video).
        var header = new Grid { Height = TitleHeight };
        var mirror = new ColumnDefinition { Width = new GridLength(0) };
        header.ColumnDefinitions.Add(mirror);
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleRow, 1);
        Grid.SetColumn(_openWith, 2);
        header.Children.Add(titleRow);
        header.Children.Add(_openWith);
        void Balance() => mirror.Width = new GridLength(header.ActualWidth >= 640 ? _openWith.ActualWidth + _openWith.Margin.Right : 0);
        header.SizeChanged += (_, _) => Balance();
        _openWith.SizeChanged += (_, _) => Balance();

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(_body);

        var content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Child = layout,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);
        Content = content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        // It goes when File Explorer isn't in front any more (another app, or the window closed).
        _watch.Tick += (_, _) =>
        {
            if (!QuickLook.IsForeground(_explorer) && !IsMouseOver) QuickLook.Close();
        };
        Closed += (_, _) =>
        {
            _watch.Stop();
            StopMedia();
            _closed();
        };
    }

    /// <summary>Shows a file (the first one with a little zoom, the next ones in place).</summary>
    public void ShowFile(string path, bool first)
    {
        if (!first && string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
        _path = path;
        var generation = ++_generation;
        StopMedia();

        var isFolder = Directory.Exists(path);
        _title.Text = isFolder ? Path.GetFileName(path.TrimEnd('\\')) : Path.GetFileName(path);
        var app = isFolder ? Lang.T("Explorador", "File Explorer") : AppFor(path);
        _openWith.Child = new TextBlock
        {
            Text = app is null ? Lang.T("Abrir", "Open") : Lang.T($"Abrir con {app}", $"Open with {app}"),
            FontFamily = Font,
            FontSize = 12,
            Foreground = Theme.Brush(Theme.TextColor),
            MaxWidth = 200,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var area = Screens.FromWindow(_explorer).WorkDip;
        var max = new Size(area.Width * 0.78, area.Height * 0.82 - TitleHeight);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        Size size;
        if (isFolder) size = ShowDetails(path, true);
        else if (Pictures.Contains(ext)) size = ShowPicture(path, max) ?? ShowThumbnail(path, max, generation, area);
        else if (ext == ".pdf") size = ShowPdf(path, max, generation);
        else if (Videos.Contains(ext)) size = ShowMedia(path, max, video: true);
        else if (Sounds.Contains(ext)) size = ShowMedia(path, max, video: false);
        else if (LooksLikeText(path)) size = ShowText(path, max);
        else size = ShowDetails(path, false);

        Place(size, area, first);
    }

    private void Place(Size body, Rect area, bool first)
    {
        Width = Math.Max(460, Math.Ceiling(body.Width));
        Height = Math.Ceiling(body.Height) + TitleHeight;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        if (!first) return;

        Show();
        _watch.Start();
        // In with a slight zoom, like the Mac's.
        if (Content is FrameworkElement content)
        {
            var zoom = new ScaleTransform(0.92, 0.92);
            content.RenderTransformOrigin = new Point(0.5, 0.5);
            content.RenderTransform = zoom;
            var duration = TimeSpan.FromMilliseconds(170);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, duration) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, duration) { EasingFunction = ease });
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        }
    }

    // ---------------------------------------------------------------- Kinds of file

    private Size? ShowPicture(string path, Size max)
    {
        try
        {
            // Read from a stream, not a link: names with # or % broke the link, and a file kept only in
            // OneDrive is fetched like any other read.
            var image = new BitmapImage();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad; // the file isn't kept open
                image.StreamSource = stream;
                image.DecodePixelWidth = (int)Math.Min(3000, max.Width * Screens.Scale * 1.5);
                image.EndInit();
            }
            image.Freeze();
            // At its own size if it fits (no blowing up small pictures), else as big as fits.
            var w = image.PixelWidth / Screens.Scale;
            var h = image.PixelHeight / Screens.Scale;
            var scale = Math.Min(1, Math.Min(max.Width / w, max.Height / h));
            var view = new Image { Source = image, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            _body.Child = view;
            _body.Padding = new Thickness(0);
            return new Size(w * scale, h * scale);
        }
        catch (Exception ex)
        {
            QuickLook.Log($"picture {Path.GetExtension(path)}: {ex.Message}");
            return null; // a picture WPF can't read (WebP, HEIC…): Windows' own preview of it instead
        }
    }

    /// <summary>
    /// Windows' own large preview of the file (what File Explorer shows in its big icons): for pictures WPF can't
    /// read and videos it can't play. Its details while it loads, and if there's none.
    /// </summary>
    private Size ShowThumbnail(string path, Size max, int generation, Rect area)
    {
        var details = ShowDetails(path, false);
        var pixels = (int)Math.Min(1024, Math.Max(max.Width, max.Height) * Screens.Scale);
        Stacks.LoadIcon(path, pixels, icon =>
        {
            if (generation != _generation || !IsVisible) return;
            if (icon is not BitmapSource bitmap || bitmap.PixelWidth < 200) return; // only a file icon: the details stay
            var w = bitmap.PixelWidth / Screens.Scale;
            var h = bitmap.PixelHeight / Screens.Scale;
            var scale = Math.Min(1, Math.Min(max.Width / w, max.Height / h));
            var view = new Image { Source = bitmap, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            _body.Child = view;
            _body.Padding = new Thickness(0);
            Place(new Size(w * scale, h * scale), area, first: false);
        });
        return details;
    }

    /// <summary>Every page in a column to scroll through, rendered by Windows' own PDF reader as they come.</summary>
    private Size ShowPdf(string path, Size max, int generation)
    {
        var pages = new StackPanel();
        var scroller = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(14, 4, 14, 14) };
        _body.Child = scroller;
        _body.Padding = new Thickness(0);
        var width = Math.Min(760, max.Width);
        _ = LoadPdf(path, pages, width - 28, generation);
        return new Size(width, max.Height);
    }

    private async Task LoadPdf(string path, StackPanel pages, double width, int generation)
    {
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            var count = Math.Min(pdf.PageCount, 60u);
            for (uint i = 0; i < count; i++)
            {
                if (generation != _generation || !IsLoaded) return; // another file is showing
                using var page = pdf.GetPage(i);
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)(width * Screens.Scale) });
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream.AsStream();
                image.EndInit();
                image.Freeze();
                pages.Children.Add(new Border
                {
                    Margin = new Thickness(0, 10, 0, 0),
                    Background = Brushes.White,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.35 },
                    Child = new Image { Source = image, Width = width, Stretch = Stretch.Uniform },
                });
            }
        }
        catch (Exception)
        {
            if (generation == _generation && pages.Children.Count == 0) ShowDetails(path, false);
        }
    }

    /// <summary>A video plays at once (click to pause); music shows its cover with the same controls.</summary>
    private Size ShowMedia(string path, Size max, bool video)
    {
        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.Uniform,
            Source = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = "", Path = path }.Uri, // # and % stay part of the name
        };
        _media = media;
        var generation = _generation;
        media.MediaFailed += (_, e) =>
        {
            QuickLook.Log($"media {Path.GetExtension(path)}: {e.ErrorException?.Message}");
            if (generation != _generation) return;
            StopMedia();
            if (video) ShowThumbnail(path, max, generation, Screens.FromWindow(_explorer).WorkDip);
            else Place(ShowDetails(path, false), Screens.FromWindow(_explorer).WorkDip, first: false);
        };
        var playing = true;
        var playGlyph = new TextBlock { Text = "\uE769", FontFamily = IconFont, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        var play = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), Cursor = Cursors.Hand, Child = playGlyph };
        playGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        var time = new TextBlock { FontFamily = Font, FontSize = 11.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MinWidth = 76 };
        var barWidth = (video ? Math.Min(760, max.Width) : 420) - 150;
        var seek = new VolumeSlider(0, barWidth) { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(play);
        controls.Children.Add(seek);
        controls.Children.Add(time);
        var bar = new Border
        {
            Child = controls,
            Padding = new Thickness(8, 6, 12, 6),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x90, 0x1A, 0x1A, 0x1C)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 12),
        };

        void Toggle()
        {
            playing = !playing;
            if (playing) media.Play(); else media.Pause();
            playGlyph.Text = playing ? "\uE769" : "\uE768";
        }
        play.MouseLeftButtonUp += (_, e) => { Toggle(); e.Handled = true; };
        seek.ValueChanged += v =>
        {
            if (media.NaturalDuration.HasTimeSpan) media.Position = TimeSpan.FromSeconds(v * media.NaturalDuration.TimeSpan.TotalSeconds);
        };
        var clock = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) =>
        {
            if (!media.NaturalDuration.HasTimeSpan) return;
            var total = media.NaturalDuration.TimeSpan;
            if (!seek.IsMouseCaptured) seek.Value = total.TotalSeconds > 0 ? media.Position.TotalSeconds / total.TotalSeconds : 0;
            time.Text = $"{Clock(media.Position)} / {Clock(total)}";
        }, Dispatcher);
        media.Unloaded += (_, _) => clock.Stop();
        media.MediaEnded += (_, _) =>
        {
            media.Position = TimeSpan.Zero;
            if (playing) Toggle();
        };

        var stage = new Grid { Background = video ? Brushes.Black : Brushes.Transparent };
        if (video)
        {
            stage.Children.Add(media);
            stage.MouseLeftButtonUp += (_, _) => Toggle();
            // Once the video's own size is known, the window takes its shape.
            media.MediaOpened += (_, _) =>
            {
                if (media.NaturalVideoWidth <= 0) return;
                var w = media.NaturalVideoWidth / Screens.Scale;
                var h = media.NaturalVideoHeight / Screens.Scale;
                var scale = Math.Min(1, Math.Min(max.Width / w, max.Height / h));
                Place(new Size(w * scale, h * scale), Screens.FromWindow(_explorer).WorkDip, first: false);
            };
        }
        else
        {
            // Music: its cover (or the file's icon) and its name, the player under them.
            stage.Children.Add(media); // plays sound, takes no room
            var cover = new Image { Width = 170, Height = 170, Stretch = Stretch.Uniform, Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            Stacks.LoadIcon(path, 340, icon => cover.Source = icon);
            stage.Children.Add(cover);
        }
        stage.Children.Add(bar);
        _body.Child = stage;
        _body.Padding = new Thickness(0);
        media.Play();
        clock.Start();
        return video ? new Size(Math.Min(760, max.Width), Math.Min(428, max.Height)) : new Size(460, 270);
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private void StopMedia()
    {
        if (_media is null) return;
        _media.Stop();
        _media.Close();
        _media = null;
    }

    /// <summary>Text and code: the start of it (enough to see what it is), in a monospaced font.</summary>
    private Size ShowText(string path, Size max)
    {
        string text;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Math.Min(stream.Length, 256 * 1024)];
            var read = stream.Read(buffer, 0, buffer.Length);
            text = Decode(buffer.AsSpan(0, read));
            if (stream.Length > buffer.Length) text += "\n…";
        }
        catch (Exception)
        {
            return ShowDetails(path, false);
        }

        var block = new TextBlock
        {
            Text = text,
            FontFamily = Mono,
            FontSize = 12.5,
            Foreground = Theme.Brush(Theme.TextColor),
            TextWrapping = TextWrapping.Wrap,
        };
        _body.Child = new ScrollViewer { Content = block, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(18, 4, 18, 16) };
        _body.Padding = new Thickness(0);
        return new Size(Math.Min(780, max.Width), Math.Min(560, max.Height));
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes); // old Windows files (accents in Windows-1252)
        }
    }

    /// <summary>A file is text if its start has no zero bytes (which binary files are full of), or it's UTF-16.</summary>
    private static bool LooksLikeText(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length == 0) return true;
            var buffer = new byte[Math.Min(stream.Length, 4096)];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF))) return true;
            return !buffer.AsSpan(0, read).Contains((byte)0);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Anything else: its big icon (or preview), its name, kind, size and date, like the Mac's.</summary>
    private Size ShowDetails(string path, bool folder)
    {
        var icon = new Image { Width = 150, Height = 150, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        Stacks.LoadIcon(path, 300, image => icon.Source = image);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 0, 0), MaxWidth = 300 };
        void Line(string text, double size, bool strong = false) => info.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = Font,
            FontSize = size,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Theme.Brush(Theme.TextColor),
            Opacity = strong ? 1 : 0.7,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        });
        try
        {
            if (folder)
            {
                var dir = new DirectoryInfo(path);
                Line(dir.Name, 16, strong: true);
                Line(Lang.T("Carpeta", "Folder"), 12.5);
                var count = dir.EnumerateFileSystemInfos().Count(i => (i.Attributes & FileAttributes.Hidden) == 0);
                Line(count == 1 ? Lang.T("1 elemento", "1 item") : Lang.T($"{count} elementos", $"{count} items"), 12.5);
                Line(Lang.T("Modificada: ", "Modified: ") + dir.LastWriteTime.ToString("g"), 12.5);
            }
            else
            {
                var file = new FileInfo(path);
                Line(file.Name, 16, strong: true);
                Line(KindOf(path), 12.5);
                Line(SizeText(file.Length), 12.5);
                Line(Lang.T("Modificado: ", "Modified: ") + file.LastWriteTime.ToString("g"), 12.5);
            }
        }
        catch (Exception)
        {
            Line(Path.GetFileName(path), 16, strong: true);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon);
        row.Children.Add(info);
        _body.Child = row;
        _body.Padding = new Thickness(26, 6, 26, 26);
        return new Size(520, 230);
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };

    // ---------------------------------------------------------------- Opening it for real

    private void OpenFile()
    {
        if (_path is not { } path) return;
        QuickLook.Close();
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    /// <summary>The name of the app that opens this kind of file ("Photos", "Microsoft Edge"), or null.</summary>
    private static string? AppFor(string path) => Assoc(Path.GetExtension(path), ASSOCSTR_FRIENDLYAPPNAME);

    /// <summary>Windows' own name for the kind of file ("PDF document"), or its extension.</summary>
    private static string KindOf(string path)
    {
        var ext = Path.GetExtension(path);
        var info = new SHFILEINFO();
        if (SHGetFileInfo(ext, 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero && !string.IsNullOrWhiteSpace(info.szTypeName))
            return info.szTypeName;
        return ext.TrimStart('.').ToUpperInvariant();
    }

    private static string? Assoc(string ext, int what)
    {
        if (string.IsNullOrEmpty(ext)) return null;
        uint size = 512;
        var text = new StringBuilder((int)size);
        return AssocQueryString(ASSOCF_INIT_IGNOREUNKNOWN, what, ext, null, text, ref size) == 0 && text.Length > 0 ? text.ToString() : null;
    }

    private const int ASSOCSTR_FRIENDLYAPPNAME = 4;
    private const int ASSOCF_INIT_IGNOREUNKNOWN = 0x400;
    private const uint SHGFI_TYPENAME = 0x400, SHGFI_USEFILEATTRIBUTES = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder? output, ref uint size);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
}
