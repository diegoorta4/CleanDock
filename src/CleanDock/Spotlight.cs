using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Windows.Storage;
using Windows.Storage.Search;

namespace CleanDock;

/// <summary>
/// Mac-style Spotlight: a search box floating over everything (Alt+Space, or the magnifier in the menu bar).
/// As you type it finds apps, Windows settings, your files (through Windows' search index) and sums, plus a
/// web search; the best match is picked, so Enter opens it. Arrows move, Ctrl+Enter shows a file in Explorer,
/// Esc closes.
/// </summary>
internal sealed class Spotlight : Window
{
    private const double BoxWidth = 680;

    private static Spotlight? _current;
    private static IntPtr _returnTo;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Dictionary<string, ImageSource?> FileIcons = new(StringComparer.OrdinalIgnoreCase);

    private readonly DockConfig _config;
    private readonly Action _openSettings;
    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly StackPanel _list = new();
    private readonly Border _resultsArea;
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _fileTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly List<(Result Result, Border Row)> _rows = [];
    private List<Result> _files = [];
    private string _filesFor = "";
    private int _selected;
    private int _searchId;
    private bool _closing;
    private bool _clipboardMode;
    private readonly TextBlock _magnifier;
    private readonly Border _clipButton;

    private sealed record Result(string Section, string Title, string? Detail, Action Open, ImageSource? Icon = null, string? Glyph = null, string? Path = null,
        ClipboardEntry? Clip = null);

    public static bool IsOpen => _current is not null;

    /// <summary>Opens Spotlight on the screen the mouse is on, or closes it if it's open.</summary>
    public static void Toggle(DockConfig config, Action openSettings)
    {
        if (_current is not null)
        {
            _current.CloseAndReturn();
            return;
        }
        var front = AppWindows.Foreground();
        _returnTo = front != IntPtr.Zero && !AppWindows.IsOwn(front) && !AppWindows.IsDesktop(front) ? front : IntPtr.Zero;
        DockMenu.CloseAll();
        _current = new Spotlight(config, openSettings);
        _current.Show();
    }

    private Spotlight(DockConfig config, Action openSettings)
    {
        _config = config;
        _openSettings = openSettings;

        Width = BoxWidth;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;
        var screen = Screens.AtCursor().BoundsDip;
        Left = screen.Left + (screen.Width - BoxWidth) / 2;
        Top = screen.Top + screen.Height * 0.22;

        var light = Theme.IsLight;
        var text = Theme.Brush(Theme.TextColor);
        var dim = Theme.Brush(light ? Color.FromArgb(0x80, 0, 0, 0) : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));

        // ---- The search line: a magnifier and a big box.
        _box = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = text,
            CaretBrush = text,
            FontFamily = DisplayFont,
            FontSize = 22,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
        };
        _placeholder = new TextBlock
        {
            Text = Lang.T("Buscar con Spotlight", "Spotlight Search"),
            Foreground = dim,
            FontFamily = DisplayFont,
            FontSize = 22,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };
        var field = new Grid();
        field.Children.Add(_placeholder);
        field.Children.Add(_box);
        var magnifier = _magnifier = new TextBlock
        {
            Text = "\uE721",
            FontFamily = IconFont,
            FontSize = 20,
            Foreground = dim,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        // The clipboard: what was copied lately (Ctrl+4, like the Mac's ⌘4).
        _clipButton = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            ToolTip = Lang.T("Portapapeles (Ctrl + 4)", "Clipboard (Ctrl + 4)"),
            Child = new TextBlock
            {
                Text = "\uE77F",
                FontFamily = IconFont,
                FontSize = 16,
                Foreground = dim,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        _clipButton.MouseEnter += (_, _) => { if (!_clipboardMode) _clipButton.Background = Theme.Brush(Theme.HoverFill); };
        _clipButton.MouseLeave += (_, _) => PaintClipButton();
        _clipButton.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleClipboard();
        };
        var searchLine = new DockPanel { Height = 54, Margin = new Thickness(18, 0, 12, 0) };
        DockPanel.SetDock(magnifier, Dock.Left);
        searchLine.Children.Add(magnifier);
        DockPanel.SetDock(_clipButton, Dock.Right);
        searchLine.Children.Add(_clipButton);
        searchLine.Children.Add(field);

        // ---- The results, under a thin line, once there's something typed.
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 420, Content = _list };
        _resultsArea = new Border
        {
            BorderBrush = Theme.Brush(Theme.Separator),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 6, 8, 8),
            Child = _scroll,
            Visibility = Visibility.Collapsed,
        };

        var layout = new StackPanel();
        layout.Children.Add(searchLine);
        layout.Children.Add(_resultsArea);

        var zoom = new ScaleTransform(0.97, 0.97);
        layout.RenderTransform = zoom;
        layout.RenderTransformOrigin = new Point(0.5, 0);
        layout.Opacity = 0;
        var content = new Border
        {
            Background = Theme.Brush(light ? Color.FromArgb(0xD8, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xCC, 0x24, 0x24, 0x28)),
            Child = layout,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);
        Content = content;

        _box.TextChanged += (_, _) => Search();
        PreviewKeyDown += OnKey;
        _fileTimer.Tick += (_, _) =>
        {
            _fileTimer.Stop();
            _ = SearchFiles(_box.Text.Trim());
        };
        Deactivated += (_, _) =>
        {
            // Clicked somewhere else: get out of the way, like the Mac's.
            if (!_closing) CloseQuietly();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.HideFromAltTab(hwnd);
            Native.MakeFrostedGlass(hwnd, roundCorners: true, blur: true);
        };
        Loaded += (_, _) =>
        {
            Native.ForceForeground(new WindowInteropHelper(this).Handle);
            Activate();
            _box.Focus();
            Keyboard.Focus(_box);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(160);
            layout.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
        };
        Closed += (_, _) =>
        {
            _fileTimer.Stop();
            _searchId++;
            if (_current == this) _current = null;
        };
    }

    // ---------------------------------------------------------------- Closing

    /// <summary>Esc or the shortcut again: the window that was in front gets the focus back.</summary>
    private void CloseAndReturn()
    {
        CloseQuietly();
        if (_returnTo != IntPtr.Zero && AppWindows.Exists(_returnTo)) AppWindows.Activate(_returnTo);
    }

    private void CloseQuietly()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void Open(Result result)
    {
        CloseQuietly();
        try { result.Open(); }
        catch (Exception) { }
    }

    // ---------------------------------------------------------------- Keys

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseAndReturn();
                break;
            case Key.D4 or Key.NumPad4 when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                ToggleClipboard();
                break;
            case Key.Delete when _clipboardMode && _box.CaretIndex == _box.Text.Length && _selected < _rows.Count && _rows[_selected].Result.Clip is { } gone:
                ClipboardHistory.Remove(gone);
                var keep = _selected;
                Search();
                Select(keep);
                break;
            case Key.Enter when (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _selected < _rows.Count && _rows[_selected].Result.Clip is { } only:
                CloseQuietly();
                ClipboardHistory.Copy(only); // just copied, not pasted
                break;
            case Key.Down:
                Select(_selected + 1);
                break;
            case Key.Up:
                Select(_selected - 1);
                break;
            case Key.Enter when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                if (_selected < _rows.Count && _rows[_selected].Result.Path is { } path)
                {
                    CloseQuietly();
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                }
                break;
            case Key.Enter:
                if (_selected < _rows.Count) Open(_rows[_selected].Result);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Select(int index)
    {
        if (_rows.Count == 0) return;
        _selected = Math.Clamp(index, 0, _rows.Count - 1);
        for (var i = 0; i < _rows.Count; i++) Paint(_rows[i].Row, i == _selected);
        _rows[_selected].Row.BringIntoView();
    }

    // ---------------------------------------------------------------- Searching

    /// <summary>The quick results at once; the files a moment later, once typing pauses.</summary>
    private void Search()
    {
        var text = _box.Text.Trim();
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        _fileTimer.Stop();
        if (_clipboardMode)
        {
            Show(ClipboardResults(text));
            return;
        }
        if (text.Length == 0)
        {
            _files = [];
            _filesFor = "";
            Show([]);
            return;
        }
        if (LooksLikeMath(text))
        {
            // A sum, or one still being typed ("12*"): no files. In the index's search "*" is a wildcard, and
            // "12*" would list every file whose name starts with 12.
            _files = [];
            _filesFor = "";
            Show(Results(text));
            return;
        }
        if (_filesFor.Length == 0 || !text.StartsWith(_filesFor, StringComparison.CurrentCultureIgnoreCase)) _files = [];
        Show(Results(text));
        _fileTimer.Start();
    }

    private List<Result> Results(string text)
    {
        var results = new List<Result>();

        if (Calculator.Evaluate(text) is { } value)
        {
            var shown = value.ToString("G12", CultureInfo.CurrentCulture);
            results.Add(new Result(Lang.T("Calculadora", "Calculator"), "= " + shown, Lang.T("Intro para copiar", "Enter to copy"),
                () => Clipboard.SetText(shown), Glyph: "\uE8EF"));
        }

        var apps = AppCatalog.Apps(_config.HiddenApps)
            .Where(a => AppCatalog.Matches(a, text))
            .OrderByDescending(a => AppCatalog.StartsWith(a, text))
            .ThenByDescending(a => WordStarts(a.Name, text))
            .ThenBy(a => a.Name.Length)
            .Take(6);
        foreach (var app in apps)
            results.Add(new Result(Lang.T("Aplicaciones", "Applications"), app.Name, null,
                () => Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true }), Icon: AppCatalog.Icon(app)));

        foreach (var setting in Settings.Where(s => Matches(s.Es, text) || Matches(s.En, text) || Matches(s.Words, text)).Take(4))
            results.Add(new Result(Lang.T("Configuración", "Settings"), Lang.T(setting.Es, setting.En), null,
                () => Process.Start(new ProcessStartInfo(setting.Uri) { UseShellExecute = true }), Glyph: setting.Glyph));
        if (Matches("CleanDock", text) || Matches(Lang.T("configuración del dock", "dock settings"), text))
            results.Add(new Result(Lang.T("Configuración", "Settings"), Lang.T("Configuración de CleanDock", "CleanDock Settings"), null,
                _openSettings, Glyph: "\uE713"));

        if (text.Length >= 2)
            results.AddRange(ClipboardHistory.Entries.Where(e => e.Text is { } t && Matches(t, text)).Take(3).Select(ClipResult));

        results.AddRange(_files);

        results.Add(new Result(Lang.T("Buscar en la web", "Search the Web"), Lang.T($"Buscar «{text}» en la web", $"Search the web for “{text}”"), null,
            () => Process.Start(new ProcessStartInfo("https://www.google.com/search?q=" + Uri.EscapeDataString(text)) { UseShellExecute = true }), Glyph: "\uE774"));
        return results;
    }

    // ---------------------------------------------------------------- The clipboard

    private void ToggleClipboard()
    {
        _clipboardMode = !_clipboardMode;
        _placeholder.Text = _clipboardMode ? Lang.T("Buscar en el portapapeles", "Search Clipboard") : Lang.T("Buscar con Spotlight", "Spotlight Search");
        _magnifier.Text = _clipboardMode ? "\uE77F" : "\uE721";
        PaintClipButton();
        _files = [];
        _filesFor = "";
        Search();
        _box.Focus();
    }

    private void PaintClipButton()
    {
        _clipButton.Background = _clipboardMode ? Theme.Brush(Theme.Accent) : Brushes.Transparent;
        ((TextBlock)_clipButton.Child).Foreground = _clipboardMode ? Brushes.White
            : Theme.Brush(Theme.IsLight ? Color.FromArgb(0x80, 0, 0, 0) : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>Everything copied lately (or what matches the text), newest first.</summary>
    private List<Result> ClipboardResults(string text)
    {
        var section = Lang.T("Portapapeles", "Clipboard");
        if (!ClipboardHistory.IsOn)
            return [new Result(section, Lang.T("El historial del portapapeles está desactivado", "Clipboard history is turned off"),
                Lang.T("Activarlo en Configuración", "Turn it on in Settings"), _openSettings, Glyph: "\uE713")];
        var entries = ClipboardHistory.Entries.Where(e => text.Length == 0 || Describe(e).Any(s => Matches(s, text))).ToList();
        if (entries.Count == 0)
            return [new Result(section, text.Length == 0 ? Lang.T("Aún no has copiado nada", "Nothing copied yet") : Lang.T("No hay nada parecido", "No matches"),
                null, () => { }, Glyph: "\uE77F")];
        var results = entries.Select(ClipResult).ToList();
        if (text.Length == 0)
            results.Add(new Result(" ", Lang.T("Borrar el historial", "Clear History"), null, ClipboardHistory.Clear, Glyph: "\uE74D"));
        return results;

        static IEnumerable<string> Describe(ClipboardEntry e) =>
            e.Text is { } t ? [t] : e.Files is { } f ? f.Select(System.IO.Path.GetFileName).OfType<string>() : [Lang.T("imagen", "image")];
    }

    private Result ClipResult(ClipboardEntry entry)
    {
        var section = Lang.T("Portapapeles", "Clipboard");
        var ago = ClipboardHistory.Ago(entry.When);
        if (entry.Files is { } files)
        {
            var title = files.Length == 1 ? System.IO.Path.GetFileName(files[0]) : Lang.T($"{files.Length} archivos", $"{files.Length} files");
            return new Result(section, title, ago, () => Paste(entry), Icon: FileIcon(files[0]), Clip: entry);
        }
        if (entry.Png is not null)
            return new Result(section, Lang.T($"Imagen · {entry.PixelWidth} × {entry.PixelHeight}", $"Image · {entry.PixelWidth} × {entry.PixelHeight}"), ago,
                () => Paste(entry), Icon: entry.Thumbnail, Glyph: "\uEB9F", Clip: entry);
        var line = string.Join(' ', (entry.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length > 160) line = line[..160] + "…";
        return new Result(section, line, ago, () => Paste(entry), Glyph: "\uE8C8", Clip: entry);
    }

    /// <summary>Back on the clipboard and pasted into the window that was in front (only copied if there was none).</summary>
    private static void Paste(ClipboardEntry entry)
    {
        if (!ClipboardHistory.Copy(entry)) return;
        var target = _returnTo;
        if (target == IntPtr.Zero || !AppWindows.Exists(target)) return;
        AppWindows.Activate(target);
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (AppWindows.Foreground() == target) TopBar.PressKeys(0x11, (byte)'V'); // Ctrl+V, only into that window
        };
        timer.Start();
    }

    /// <summary>
    /// Files and folders in the user's folders whose name or contents match, as Windows' search index knows them
    /// (only the index: a search through the whole disk would be far too slow to type into).
    /// </summary>
    private async Task SearchFiles(string text)
    {
        if (text.Length < 2 || LooksLikeMath(text)) return;
        var id = ++_searchId;
        var found = new List<Result>();
        try
        {
            var home = await StorageFolder.GetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var options = new QueryOptions
            {
                FolderDepth = FolderDepth.Deep,
                IndexerOption = IndexerOption.OnlyUseIndexer,
                UserSearchFilter = string.Join(" ", text.Split([' ', ':', '"', '(', ')', '*', '?'], StringSplitOptions.RemoveEmptyEntries)),
            };
            var items = await home.CreateItemQueryWithOptions(options).GetItemsAsync(0, 8);
            foreach (var item in items)
            {
                var path = item.Path;
                if (string.IsNullOrEmpty(path) || path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)) continue;
                var folder = item.IsOfType(StorageItemTypes.Folder);
                found.Add(new Result(folder ? Lang.T("Carpetas", "Folders") : Lang.T("Documentos", "Documents"), item.Name, Where(path),
                    () => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }), Icon: FileIcon(path), Path: path));
            }
        }
        catch (Exception)
        {
            // No index, or the search failed: just no files.
        }
        if (id != _searchId || _closing || _box.Text.Trim() != text) return; // typing moved on
        _files = found.OrderBy(f => f.Section == Lang.T("Carpetas", "Folders")).ToList();
        _filesFor = text;
        Show(Results(text));
    }

    /// <summary>Numbers with the signs of a sum ("12*", "3 + 4"; a lone number such as 2024 is still searched for): a calculation, finished or not.</summary>
    private static bool LooksLikeMath(string text) =>
        text.Any(char.IsAsciiDigit) && text.Any(c => "+-*/^%xX\u00D7\u00F7\u2212".Contains(c)) && text.All(c => char.IsAsciiDigit(c) || " +-*/^%.,()xX\u00D7\u00F7\u2212".Contains(c)) || Calculator.Evaluate(text) is not null;

    /// <summary>Where a file is, from the user's folder: "Documents › Work".</summary>
    private static string Where(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = System.IO.Path.GetDirectoryName(path) ?? "";
        if (folder.StartsWith(home, StringComparison.OrdinalIgnoreCase)) folder = folder[home.Length..].TrimStart('\\');
        var parts = folder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 3) parts = ["…", .. parts[^2..]];
        return string.Join(" › ", parts);
    }

    private static ImageSource? FileIcon(string path)
    {
        if (!FileIcons.TryGetValue(path, out var icon)) FileIcons[path] = icon = Shell.GetIcon(path, 64);
        return icon;
    }

    private static bool Matches(string name, string text) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>The text begins one of the name's words ("code" in "Visual Studio Code").</summary>
    private static bool WordStarts(string name, string text) =>
        name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(w => CultureInfo.CurrentCulture.CompareInfo.IsPrefix(w, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace));

    // ---------------------------------------------------------------- The list

    private void Show(List<Result> results)
    {
        _list.Children.Clear();
        _rows.Clear();
        _resultsArea.Visibility = results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        string? section = null;
        foreach (var result in results)
        {
            if (result.Section != section)
            {
                section = result.Section;
                _list.Children.Add(new TextBlock
                {
                    Text = section,
                    FontFamily = TextFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.Brush(Theme.IsLight ? Color.FromArgb(0x80, 0, 0, 0) : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
                    Margin = new Thickness(10, _list.Children.Count == 0 ? 2 : 8, 0, 3),
                });
            }
            var row = Row(result, _rows.Count);
            _rows.Add((result, row));
            _list.Children.Add(row);
        }
        _selected = 0; // the best match, ready for Enter
        for (var i = 0; i < _rows.Count; i++) Paint(_rows[i].Row, i == _selected);
        _scroll.ScrollToTop();
    }

    private Border Row(Result result, int index)
    {
        FrameworkElement icon = result.Icon is not null
            ? new Image { Source = result.Icon, Width = 24, Height = 24 }
            : new TextBlock
            {
                Text = result.Glyph ?? "",
                FontFamily = IconFont,
                FontSize = 17,
                Width = 24,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        if (icon is Image image) RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        icon.Margin = new Thickness(0, 0, 10, 0);

        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        line.Children.Add(icon);
        if (result.Detail is { } detail)
        {
            var where = new TextBlock
            {
                Text = detail,
                FontFamily = TextFont,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260,
                Margin = new Thickness(12, 0, 4, 0),
                Tag = "dim",
            };
            DockPanel.SetDock(where, Dock.Right);
            line.Children.Add(where);
        }
        line.Children.Add(new TextBlock
        {
            Text = result.Title,
            FontFamily = TextFont,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var row = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 10, 0),
            Child = line,
            Cursor = Cursors.Hand,
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Open(result);
        };
        row.MouseEnter += (_, _) => { if (index != _selected) row.Background = Theme.Brush(Theme.HoverFill); };
        row.MouseLeave += (_, _) => Paint(row, index == _selected);
        return row;
    }

    /// <summary>The picked row in blue with white text, like the Mac's.</summary>
    private static void Paint(Border row, bool selected)
    {
        row.Background = selected ? Theme.Brush(Theme.Accent) : Brushes.Transparent;
        var text = Theme.Brush(Theme.TextColor);
        var dim = Theme.Brush(Theme.IsLight ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        foreach (var block in ((DockPanel)row.Child).Children.OfType<TextBlock>())
            block.Foreground = selected ? Brushes.White : (string?)block.Tag == "dim" ? dim : text;
    }

    // ---------------------------------------------------------------- Windows settings

    private sealed record Setting(string Es, string En, string Words, string Uri, string Glyph);

    /// <summary>Settings pages people look for, with a few other words they may type for each.</summary>
    private static readonly Setting[] Settings =
    [
        new("Wi-Fi", "Wi-Fi", "wifi red internet network", "ms-settings:network-wifi", "\uE701"),
        new("Bluetooth y dispositivos", "Bluetooth & devices", "auriculares headphones", "ms-settings:bluetooth", "\uE702"),
        new("Pantalla", "Display", "monitor resolución resolution brillo brightness escala scale", "ms-settings:display", "\uE7F4"),
        new("Sonido", "Sound", "volumen volume altavoces speakers micrófono microphone", "ms-settings:sound", "\uE767"),
        new("Fondo de escritorio", "Background", "fondo wallpaper personalizar personalize", "ms-settings:personalization-background", "\uE771"),
        new("Colores y modo oscuro", "Colours and dark mode", "tema theme oscuro dark claro light", "ms-settings:colors", "\uE790"),
        new("Notificaciones", "Notifications", "no molestar do not disturb avisos", "ms-settings:notifications", "\uE7E7"),
        new("Energía y batería", "Power & battery", "batería battery suspender sleep apagar", "ms-settings:powersleep", "\uE83F"),
        new("Almacenamiento", "Storage", "disco disk espacio space", "ms-settings:storagesense", "\uEDA2"),
        new("Aplicaciones instaladas", "Installed apps", "desinstalar uninstall programas programs", "ms-settings:appsfeatures", "\uE71D"),
        new("Aplicaciones de inicio", "Startup apps", "arranque startup inicio", "ms-settings:startupapps", "\uE7B5"),
        new("Windows Update", "Windows Update", "actualizar update actualizaciones updates", "ms-settings:windowsupdate", "\uE895"),
        new("Privacidad y seguridad", "Privacy & security", "permisos permissions cámara camera", "ms-settings:privacy", "\uE72E"),
        new("Cuentas", "Accounts", "usuario user contraseña password", "ms-settings:yourinfo", "\uE77B"),
        new("Fecha y hora", "Date & time", "reloj clock zona horaria time zone", "ms-settings:dateandtime", "\uE823"),
        new("Idioma y región", "Language & region", "idioma language región region", "ms-settings:regionlanguage", "\uE775"),
        new("Teclado", "Keyboard", "escribir typing teclado keyboard", "ms-settings:typing", "\uE765"),
        new("Ratón", "Mouse", "ratón mouse cursor puntero pointer", "ms-settings:mousetouchpad", "\uE962"),
        new("Impresoras y escáneres", "Printers & scanners", "imprimir print impresora printer", "ms-settings:printers", "\uE749"),
        new("Acerca de este equipo", "About this PC", "sistema system información info", "ms-settings:about", "\uE946"),
    ];
}

/// <summary>Sums typed into Spotlight: + − × ÷ ^ %, brackets, and decimals with a point or a comma.</summary>
internal static class Calculator
{
    /// <summary>The value, or null if the text isn't a sum (a lone number isn't one either).</summary>
    public static double? Evaluate(string text)
    {
        var s = text.Replace(" ", "").Replace(',', '.').Replace('×', '*').Replace('x', '*').Replace('X', '*').Replace('÷', '/').Replace('−', '-');
        if (s.Length < 3 || !s.Any(char.IsDigit) || !s.Skip(1).Any(c => "+-*/^%".Contains(c))) return null;
        if (s.Any(c => !(char.IsDigit(c) || "+-*/^%().".Contains(c)))) return null;
        var position = 0;
        try
        {
            var value = Sum(s, ref position);
            return position == s.Length && double.IsFinite(value) ? value : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static double Sum(string s, ref int i)
    {
        var value = Product(s, ref i);
        while (i < s.Length && s[i] is '+' or '-')
        {
            var op = s[i++];
            var next = Product(s, ref i);
            value = op == '+' ? value + next : value - next;
        }
        return value;
    }

    private static double Product(string s, ref int i)
    {
        var value = Power(s, ref i);
        while (i < s.Length && s[i] is '*' or '/' or '%')
        {
            var op = s[i++];
            if (op == '%' && (i >= s.Length || "+-*/)".Contains(s[i])))
            {
                value /= 100; // "50%": a percentage
                continue;
            }
            var next = Power(s, ref i);
            value = op == '*' ? value * next : op == '/' ? value / next : value % next;
        }
        return value;
    }

    private static double Power(string s, ref int i)
    {
        var value = Unary(s, ref i);
        if (i < s.Length && s[i] == '^')
        {
            i++;
            value = Math.Pow(value, Power(s, ref i)); // right to left, as in maths
        }
        return value;
    }

    private static double Unary(string s, ref int i)
    {
        if (i < s.Length && s[i] == '-')
        {
            i++;
            return -Unary(s, ref i);
        }
        if (i < s.Length && s[i] == '+')
        {
            i++;
            return Unary(s, ref i);
        }
        if (i < s.Length && s[i] == '(')
        {
            i++;
            var inside = Sum(s, ref i);
            if (i >= s.Length || s[i] != ')') throw new FormatException();
            i++;
            return inside;
        }
        var start = i;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
        if (start == i) throw new FormatException();
        return double.Parse(s[start..i], CultureInfo.InvariantCulture);
    }
}
