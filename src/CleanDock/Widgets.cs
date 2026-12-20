using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using Windows.Media.Control;

namespace CleanDock;

/// <summary>One widget on the desktop, as kept in the settings.</summary>
public sealed class WidgetInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

    /// <summary>"clock", "calendar", "system", "music", "notes" or "weather".</summary>
    public string Kind { get; set; } = "clock";

    /// <summary>"small", "medium" or "large".</summary>
    public string Size { get; set; } = "small";

    /// <summary>Where it is, in DIPs from the top left of the main screen's work area.</summary>
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Weather: the city chosen, and where it is.</summary>
    public string? City { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

/// <summary>
/// Widgets on the desktop, like the Mac's: glass cards on the wallpaper, under every window. Added from the
/// gallery (right-click on the desktop › Edit Widgets…), moved by dragging, and each with its own menu.
/// </summary>
internal static class DesktopWidgets
{
    public const double Small = 164;
    public const double Wide = 344;
    public const double Gap = 16;

    private static Func<DockConfig>? _config;
    private static readonly Dictionary<string, WidgetWindow> Open = [];

    public static void Init(Func<DockConfig> config)
    {
        _config = config;
        Theme.Changed += Rebuild;
        Lang.Changed += Rebuild;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            foreach (var window in Open.Values) window.Place();
        });
    }

    public static (double Width, double Height) SizeOf(string size) => size switch
    {
        "medium" => (Wide, Small),
        "large" => (Wide, Wide),
        _ => (Small, Small),
    };

    /// <summary>The sizes a kind of widget comes in.</summary>
    public static string[] SizesOf(string kind) => kind switch
    {
        "calendar" or "notes" => ["small", "medium", "large"],
        _ => ["small", "medium"],
    };

    public static string NameOf(string kind) => kind switch
    {
        "clock" => Lang.T("Reloj", "Clock"),
        "calendar" => Lang.T("Calendario", "Calendar"),
        "system" => Lang.T("Sistema", "System"),
        "music" => Lang.T("Música", "Music"),
        "notes" => Lang.T("Notas", "Notes"),
        "weather" => Lang.T("El tiempo", "Weather"),
        _ => kind,
    };

    public static string SizeName(string size) => size switch
    {
        "medium" => Lang.T("Mediano", "Medium"),
        "large" => Lang.T("Grande", "Large"),
        _ => Lang.T("Pequeño", "Small"),
    };

    public static readonly string[] Kinds = ["clock", "calendar", "weather", "music", "system", "notes"];

    /// <summary>Shows the widgets the settings list, and closes the others.</summary>
    public static void Apply(DockConfig config)
    {
        foreach (var id in Open.Keys.ToList())
        {
            if (config.Widgets.Any(w => w.Id == id)) continue;
            Open[id].Close();
            Open.Remove(id);
        }
        foreach (var info in config.Widgets)
        {
            if (Open.TryGetValue(info.Id, out var window))
            {
                window.Update(info);
                continue;
            }
            window = new WidgetWindow(info);
            Open[info.Id] = window;
            if (!DesktopHide.IsHidden) window.Show();
        }
    }

    /// <summary>Hides every widget (a click on the desktop), or shows them again.</summary>
    public static void SetHidden(bool hidden)
    {
        foreach (var window in Open.Values) DesktopHide.Fade(window, hidden);
    }

    private static void Rebuild()
    {
        foreach (var window in Open.Values) window.Rebuild();
    }

    /// <summary>Saves a change and shows it.</summary>
    public static void Change(Action<DockConfig> change)
    {
        if (_config is null) return;
        var config = _config();
        change(config);
        config.Save();
        Apply(config);
    }

    /// <summary>Adds a widget in the first free place from the top left, like the Mac.</summary>
    public static void Add(string kind, string size)
    {
        if (_config is null) return;
        var config = _config();
        var (width, height) = SizeOf(size);
        var work = Screens.Primary.WorkDip;
        var top = config.ShowMenuBar && config.MenuBarOnlyOnDesktop ? 28 : 0;
        var spot = new Point(Gap, Gap + top);
        var found = false;
        for (var x = Gap; x + width <= work.Width - Gap && !found; x += Small + Gap)
        for (var y = Gap + top; y + height <= work.Height - Gap && !found; y += 8)
        {
            var rect = new Rect(x, y, width, height);
            if (config.Widgets.Any(w => Overlaps(w, rect))) continue;
            spot = new Point(x, y);
            found = true;
        }
        Change(c => c.Widgets.Add(new WidgetInfo { Kind = kind, Size = size, X = spot.X, Y = spot.Y }));
    }

    private static bool Overlaps(WidgetInfo w, Rect rect)
    {
        var (width, height) = SizeOf(w.Size);
        var other = new Rect(w.X - Gap + 1, w.Y - Gap + 1, width + 2 * Gap - 2, height + 2 * Gap - 2);
        return other.IntersectsWith(rect);
    }

    public static void Remove(string id) => Change(c => c.Widgets.RemoveAll(w => w.Id == id));

    public static void Update(string id, Action<WidgetInfo> change) => Change(c =>
    {
        if (c.Widgets.FirstOrDefault(w => w.Id == id) is { } info) change(info);
    });

    public static bool MenuBarOnDesktop => _config?.Invoke() is { ShowMenuBar: true, MenuBarOnlyOnDesktop: true };

    private static WidgetGallery? _gallery;

    /// <summary>The gallery of widgets to add (one at a time: a second call brings it forward).</summary>
    public static void OpenGallery()
    {
        DesktopHide.Reveal();
        if (_gallery is not null)
        {
            _gallery.Activate();
            return;
        }
        _gallery = new WidgetGallery();
        _gallery.Closed += (_, _) => _gallery = null;
        _gallery.Show();
        _gallery.Activate();
    }

    public static string NotesFile(string id) =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDock", $"notes-{id}.txt");
}

/// <summary>The window of one widget: a glass card right above the desktop, under every window.</summary>
internal sealed class WidgetWindow : Window
{
    private const double Shadow = 14;
    private WidgetInfo _info;
    /// <summary>What the card shows was drawn for (the settings object itself changes in place, so a copy).</summary>
    private (string Kind, string Size, string? City, double? Latitude) _drawn;
    private IntPtr _hwnd;
    private readonly DispatcherTimer _keepPlace = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _dragging;

    public WidgetWindow(WidgetInfo info)
    {
        _info = info;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Title = "CleanDock widget";
        UseLayoutRounding = true;
        Rebuild();
        Place();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Notes and the weather's city take typing: those can take focus; the others never do.
            if (TakesTyping) Native.HideFromAltTab(_hwnd);
            else Native.MakeToolWindow(_hwnd);
            KeepAboveDesktop();
        };
        _keepPlace.Tick += (_, _) => KeepAboveDesktop();
        _keepPlace.Start();
        Closed += (_, _) => _keepPlace.Stop();

        // Pressing anywhere that isn't a text box or a button moves it: Windows' own move loop, so it follows the
        // mouse however fast it goes.
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInteractive(source))
            {
                // Typing: make sure it's the window the keyboard goes to.
                if (source is not null && IsInTextBox(source) && !IsActive && _hwnd != IntPtr.Zero) Native.ForceForeground(_hwnd);
                return;
            }
            e.Handled = true;
            var before = new Point(Left, Top);
            _dragging = true;
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // The button was already up.
            }
            _dragging = false;
            if (Math.Abs(Left - before.X) + Math.Abs(Top - before.Y) >= 1) Dropped();
        };
        // Right-click anywhere on it, even on its text: its menu.
        PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
        PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu();
        };
    }

    /// <summary>A text box or a button (anything with a hand cursor): those keep their clicks.</summary>
    private static bool IsInteractive(DependencyObject source)
    {
        for (var d = source; d is not null; d = UpTree(d))
        {
            if (d is TextBoxBase) return true;
            if (d is FrameworkElement { Cursor: { } cursor } && cursor == Cursors.Hand) return true;
        }
        return false;
    }

    private static DependencyObject? UpTree(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private bool TakesTyping => _info.Kind == "notes" || _info.Kind == "weather";

    private static bool IsInTextBox(DependencyObject source)
    {
        for (var d = source; d is not null; d = UpTree(d))
            if (d is TextBoxBase) return true;
        return false;
    }

    private static Point MouseDip()
    {
        GetCursorPos(out var p);
        return new Point(p.X / Screens.Scale, p.Y / Screens.Scale);
    }

    public void Update(WidgetInfo info)
    {
        _info = info;
        if (_drawn != (info.Kind, info.Size, info.City, info.Latitude)) Rebuild();
        Place();
    }

    /// <summary>Its place on the main screen (kept inside it).</summary>
    public void Place()
    {
        var work = Screens.Primary.WorkDip;
        var (width, height) = DesktopWidgets.SizeOf(_info.Size);
        var x = Math.Clamp(_info.X, 0, Math.Max(0, work.Width - width));
        var y = Math.Clamp(_info.Y, 0, Math.Max(0, work.Height - height));
        Width = width + 2 * Shadow;
        Height = height + 2 * Shadow;
        Left = work.Left + x - Shadow;
        Top = work.Top + y - Shadow;
    }

    /// <summary>Snapped to an 8-DIP grid where it was let go, and kept.</summary>
    private void Dropped()
    {
        var work = Screens.Primary.WorkDip;
        var x = Math.Round((Left + Shadow - work.Left) / 8) * 8;
        var y = Math.Round((Top + Shadow - work.Top) / 8) * 8;
        DesktopWidgets.Update(_info.Id, w =>
        {
            w.X = x;
            w.Y = y;
        });
    }

    public void Rebuild()
    {
        var (width, height) = DesktopWidgets.SizeOf(_info.Size);
        _drawn = (_info.Kind, _info.Size, _info.City, _info.Latitude);
        Content = WidgetCard.Make(_info, width, height, preview: false, Shadow);
    }

    private void ShowMenu()
    {
        var entries = new List<MenuEntry>();
        foreach (var size in DesktopWidgets.SizesOf(_info.Kind))
        {
            var chosen = size;
            entries.Add(new MenuEntry(DesktopWidgets.SizeName(size), () => DesktopWidgets.Update(_info.Id, w => w.Size = chosen)) { IsChecked = _info.Size == size });
        }
        entries.Add(MenuEntry.Separator());
        if (_info.Kind == "weather")
            entries.Add(new MenuEntry(Lang.T("Cambiar ciudad…", "Change City…"), () => DesktopWidgets.Update(_info.Id, w =>
            {
                w.City = null;
                w.Latitude = null;
                w.Longitude = null;
            })));
        entries.Add(new MenuEntry(Lang.T("Editar widgets…", "Edit Widgets…"), DesktopWidgets.OpenGallery));
        entries.Add(new MenuEntry(Lang.T("Eliminar widget", "Remove Widget"), () => DesktopWidgets.Remove(_info.Id)));
        var at = MouseDip();
        DockMenu.Show(entries, new Rect(at.X, at.Y, 0, 0), below: true, alignLeft: true);
    }

    /// <summary>Right above the desktop, above CleanDock's other desktop windows (the stacks, the menu bars), under every other window.</summary>
    private void KeepAboveDesktop()
    {
        // Not while it's being moved, nor while it has the keyboard (being typed in): pushing it under the other
        // windows then made the cursor flicker and lost keys.
        if (_hwnd == IntPtr.Zero || _dragging || IsActive || IsKeyboardFocusWithin) return;
        var desktop = TopBar.DesktopWindow();
        if (desktop == IntPtr.Zero) return;
        var ours = Environment.ProcessId;
        var last = IntPtr.Zero;
        for (var w = GetWindow(desktop, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            if (w == _hwnd) return;
            if (!IsWindowVisible(w)) continue; // hidden windows in between don't count (moving it again and again made the pointer blink)
            GetWindowThreadProcessId(w, out var pid);
            if (pid != ours || (GetWindowLong(w, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) break;
            last = w;
        }
        SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        var below = last == IntPtr.Zero ? desktop : last; // goes right above this one
        var above = GetWindow(below, GW_HWNDPREV);
        if (above == _hwnd) return;
        var after = above == IntPtr.Zero || (GetWindowLong(above, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0 ? HWND_TOP : above;
        SetWindowPos(_hwnd, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private const uint GW_HWNDPREV = 3;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x8;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>The card of a widget and what's on it; also used, smaller, in the gallery.</summary>
internal static class WidgetCard
{
    public const double Radius = 22;
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Brush Text => Theme.Brush(Theme.TextColor);
    public static Brush Dim => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x90, 0, 0, 0) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    public static Brush Faint => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    public static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);

    /// <summary>The card: a rounded glass panel with a soft shadow (room for it all around: margin).</summary>
    public static FrameworkElement Make(WidgetInfo info, double width, double height, bool preview, double margin)
    {
        var (content, background) = info.Kind switch
        {
            "clock" => (ClockWidget.Build(info, width, height), (Brush?)null),
            "calendar" => (CalendarWidget.Build(info, width, height), null),
            "system" => (SystemWidget.Build(info, width, height), null),
            "music" => (MusicWidget.Build(info, width, height), null),
            "notes" => (NotesWidget.Build(info, width, height, preview), null),
            "weather" => WeatherWidget.Build(info, width, height, preview),
            _ => (new Grid(), null),
        };
        var fill = background ?? Theme.Brush(Theme.IsLight ? Color.FromArgb(0xD8, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xC8, 0x22, 0x22, 0x26));
        var shape = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            Background = fill,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.28 },
        };
        var card = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(Radius),
            BorderBrush = Theme.Brush(Theme.IsLight ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Clip = new RectangleGeometry(new Rect(0, 0, width, height), Radius, Radius),
            Child = content,
        };
        TextOptions.SetTextFormattingMode(card, TextFormattingMode.Ideal);
        var root = new Grid { Margin = new Thickness(margin) };
        root.Children.Add(shape);
        root.Children.Add(card);
        return root;
    }

    public static TextBlock Label(string text, double size, Brush brush, FontWeight? weight = null, FontFamily? font = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = brush,
        FontWeight = weight ?? FontWeights.Normal,
        FontFamily = font ?? TextFont,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Runs every interval while the element is on screen (and once at once).</summary>
    public static void Every(FrameworkElement element, TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = interval };
        timer.Tick += (_, _) => tick();
        element.Loaded += (_, _) =>
        {
            tick();
            timer.Start();
        };
        element.Unloaded += (_, _) => timer.Stop();
    }

    public static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Lang.Culture) + s[1..];
}

// ---------------------------------------------------------------- Clock

internal static class ClockWidget
{
    public static FrameworkElement Build(WidgetInfo info, double width, double height)
    {
        var face = new ClockFace(info.Size == "small" ? 128 : 124);
        if (info.Size == "small")
            return new Grid { Children = { new Border { Child = face.Element, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } };

        // Medium: the face, and the time in large thin digits with the date.
        var grid = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        face.Element.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(face.Element);
        var time = WidgetCard.Label("", 50, WidgetCard.Text, FontWeights.Light, WidgetCard.DisplayFont);
        var date = WidgetCard.Label("", 13, WidgetCard.Dim);
        var zone = WidgetCard.Label("", 12, WidgetCard.Dim);
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        right.Children.Add(time);
        right.Children.Add(date);
        right.Children.Add(zone);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        WidgetCard.Every(grid, TimeSpan.FromSeconds(1), () =>
        {
            var now = DateTime.Now;
            time.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            date.Text = WidgetCard.Capital(now.ToString(!Lang.English ? "dddd, d 'de' MMMM" : "dddd, d MMMM", Lang.Culture));
            var offset = TimeZoneInfo.Local.GetUtcOffset(now);
            zone.Text = Lang.T("Hora local", "Local time") + $" · UTC{(offset < TimeSpan.Zero ? "−" : "+")}{Math.Abs(offset.Hours)}{(offset.Minutes != 0 ? $":{Math.Abs(offset.Minutes):00}" : "")}";
        });
        return grid;
    }

    /// <summary>A round clock face like the Mac's clock widget: hours in numbers, an orange second hand.</summary>
    private sealed class ClockFace
    {
        private readonly RotateTransform _hour = new(), _minute = new(), _second = new();
        public Canvas Element { get; }

        public ClockFace(double size)
        {
            var light = Theme.IsLight;
            var faceFill = light ? Color.FromRgb(0xFB, 0xFB, 0xFB) : Color.FromRgb(0x18, 0x18, 0x1A);
            var ink = light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);
            var canvas = new Canvas { Width = size, Height = size };
            canvas.Children.Add(new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(faceFill) });
            var c = size / 2;
            for (var h = 1; h <= 12; h++)
            {
                var angle = h * Math.PI / 6;
                var r = c - size * 0.13;
                var number = new TextBlock
                {
                    Text = h.ToString(CultureInfo.InvariantCulture),
                    FontFamily = WidgetCard.DisplayFont,
                    FontSize = size * 0.105,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE0, ink.R, ink.G, ink.B)),
                    Width = size * 0.2,
                    TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(number, c + r * Math.Sin(angle) - size * 0.1);
                Canvas.SetTop(number, c - r * Math.Cos(angle) - size * 0.07);
                canvas.Children.Add(number);
            }
            Line Hand(double length, double back, double width, Color color, RotateTransform turn)
            {
                turn.CenterX = c;
                turn.CenterY = c;
                return new Line
                {
                    X1 = c, Y1 = c + back, X2 = c, Y2 = c - length,
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = width,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    RenderTransform = turn,
                };
            }
            var orange = Color.FromRgb(0xFF, 0x9F, 0x0A);
            canvas.Children.Add(Hand(size * 0.25, 0, size * 0.045, ink, _hour));
            canvas.Children.Add(Hand(size * 0.37, 0, size * 0.032, ink, _minute));
            canvas.Children.Add(Hand(size * 0.40, size * 0.09, size * 0.014, orange, _second));
            var pin = new Ellipse { Width = size * 0.06, Height = size * 0.06, Fill = new SolidColorBrush(orange) };
            Canvas.SetLeft(pin, c - size * 0.03);
            Canvas.SetTop(pin, c - size * 0.03);
            canvas.Children.Add(pin);
            Element = canvas;
            WidgetCard.Every(canvas, TimeSpan.FromMilliseconds(250), () =>
            {
                var now = DateTime.Now;
                _second.Angle = now.Second * 6;
                _minute.Angle = now.Minute * 6 + now.Second * 0.1;
                _hour.Angle = now.Hour % 12 * 30 + now.Minute * 0.5;
            });
        }
    }
}

// ---------------------------------------------------------------- Calendar

internal static class CalendarWidget
{
    public static FrameworkElement Build(WidgetInfo info, double width, double height)
    {
        var holder = new Border();
        void Draw()
        {
            var today = DateTime.Today;
            holder.Child = info.Size switch
            {
                "medium" => Medium(today),
                "large" => Month(today, large: true),
                _ => Day(today),
            };
        }
        // Redrawn when the day changes.
        var shown = DateTime.MinValue;
        WidgetCard.Every(holder, TimeSpan.FromSeconds(30), () =>
        {
            if (DateTime.Today == shown) return;
            shown = DateTime.Today;
            Draw();
        });
        return holder;
    }

    /// <summary>The day: its name in red, the number large, the month.</summary>
    private static FrameworkElement Day(DateTime today)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 16, 14, 14) };
        panel.Children.Add(WidgetCard.Label(Lang.Culture.DateTimeFormat.GetDayName(today.DayOfWeek).ToUpper(Lang.Culture), 12.5, new SolidColorBrush(WidgetCard.Red), FontWeights.SemiBold));
        panel.Children.Add(new TextBlock
        {
            Text = today.Day.ToString(CultureInfo.InvariantCulture),
            FontFamily = WidgetCard.DisplayFont,
            FontSize = 58,
            FontWeight = FontWeights.Light,
            Foreground = WidgetCard.Text,
            Margin = new Thickness(-2, -6, 0, -6),
        });
        panel.Children.Add(WidgetCard.Label(WidgetCard.Capital(Lang.Culture.DateTimeFormat.GetMonthName(today.Month)) + " " + today.Year, 13, WidgetCard.Dim));
        panel.Children.Add(WidgetCard.Label(Lang.T("Semana ", "Week ") + ISOWeek.GetWeekOfYear(today), 12, WidgetCard.Dim));
        return panel;
    }

    private static FrameworkElement Medium(DateTime today)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(Day(today));
        var month = Month(today, large: false);
        Grid.SetColumn(month, 1);
        grid.Children.Add(month);
        return grid;
    }

    /// <summary>The month, with today in a red circle.</summary>
    private static FrameworkElement Month(DateTime today, bool large)
    {
        var culture = Lang.Culture;
        var panel = new StackPanel { Margin = large ? new Thickness(20, 18, 20, 16) : new Thickness(4, 14, 14, 12) };
        panel.Children.Add(WidgetCard.Label(WidgetCard.Capital(culture.DateTimeFormat.GetMonthName(today.Month)) + (large ? " " + today.Year : ""),
            large ? 17 : 12.5, new SolidColorBrush(WidgetCard.Red), FontWeights.SemiBold));
        var first = new DateTime(today.Year, today.Month, 1);
        var firstDay = (int)culture.DateTimeFormat.FirstDayOfWeek;
        var lead = ((int)first.DayOfWeek - firstDay + 7) % 7;
        var days = DateTime.DaysInMonth(today.Year, today.Month);
        var rows = (lead + days + 6) / 7;
        var cell = large ? 40.0 : 25.0;
        var grid = new UniformGrid { Columns = 7, Margin = new Thickness(0, large ? 10 : 4, 0, 0) };
        for (var i = 0; i < 7; i++)
        {
            var name = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)((firstDay + i) % 7));
            grid.Children.Add(new TextBlock
            {
                Text = name[..1].ToUpper(culture),
                FontFamily = WidgetCard.TextFont,
                FontSize = large ? 12 : 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = WidgetCard.Dim,
                TextAlignment = TextAlignment.Center,
                Height = large ? 26 : 15,
            });
        }
        for (var i = 0; i < rows * 7; i++)
        {
            var day = i - lead + 1;
            var isToday = day == today.Day;
            var text = new TextBlock
            {
                Text = day >= 1 && day <= days ? day.ToString(CultureInfo.InvariantCulture) : "",
                FontFamily = WidgetCard.TextFont,
                FontSize = large ? 15 : 10.5,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isToday ? Brushes.White : WidgetCard.Text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var size = large ? 32 : 19;
            grid.Children.Add(new Border
            {
                Height = large ? cell : 18.5,
                Child = new Border
                {
                    Width = size,
                    Height = size,
                    CornerRadius = new CornerRadius(size / 2),
                    Background = isToday ? new SolidColorBrush(WidgetCard.Red) : Brushes.Transparent,
                    Child = text,
                },
            });
        }
        panel.Children.Add(grid);
        return panel;
    }
}

// ---------------------------------------------------------------- System

internal static class SystemWidget
{
    private static long _idle, _kernel, _user;
    private static double _cpu;

    /// <summary>How busy the processor has been since last asked (0 to 1).</summary>
    private static double Cpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return _cpu;
        var total = kernel - _kernel + (user - _user);
        if (_kernel != 0 && total > 0) _cpu = Math.Clamp(1 - (double)(idle - _idle) / total, 0, 1);
        (_idle, _kernel, _user) = (idle, kernel, user);
        return _cpu;
    }

    private static (double Used, double TotalGb) Memory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return (0, 0);
        return (1 - (double)status.ullAvailPhys / status.ullTotalPhys, status.ullTotalPhys / 1073741824.0);
    }

    private static (double Used, double FreeGb) Disk()
    {
        try
        {
            var drive = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            return (1 - (double)drive.AvailableFreeSpace / drive.TotalSize, drive.AvailableFreeSpace / 1073741824.0);
        }
        catch (Exception)
        {
            return (0, 0);
        }
    }

    public static FrameworkElement Build(WidgetInfo info, double width, double height)
    {
        var cpuColor = Color.FromRgb(0x30, 0xD1, 0x58);
        var memColor = Color.FromRgb(0x0A, 0x84, 0xFF);
        var diskColor = Color.FromRgb(0xBF, 0x5A, 0xF2);
        var batColor = Color.FromRgb(0xFF, 0xD6, 0x0A);
        if (info.Size == "small")
        {
            var grid = new Grid { Margin = new Thickness(14) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.Children.Add(WidgetCard.Label(Lang.T("Sistema", "System"), 13, WidgetCard.Text, FontWeights.SemiBold));
            var rings = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            var cpu = new Ring(62, cpuColor, "CPU");
            var mem = new Ring(62, memColor, Lang.T("Memoria", "Memory"));
            rings.Children.Add(cpu.Element);
            rings.Children.Add(mem.Element);
            Grid.SetRow(rings, 1);
            grid.Children.Add(rings);
            WidgetCard.Every(grid, TimeSpan.FromSeconds(2), () =>
            {
                cpu.Set(Cpu());
                mem.Set(Memory().Used);
            });
            return grid;
        }

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
        panel.Children.Add(WidgetCard.Label(Lang.T("Sistema", "System"), 13, WidgetCard.Text, FontWeights.SemiBold));
        var cpuBar = new Bar("CPU", cpuColor);
        var memBar = new Bar(Lang.T("Memoria", "Memory"), memColor);
        var diskBar = new Bar(Lang.T("Disco", "Disk"), diskColor);
        var batBar = new Bar(Lang.T("Batería", "Battery"), batColor);
        foreach (var bar in new[] { cpuBar, memBar, diskBar, batBar }) panel.Children.Add(bar.Element);
        WidgetCard.Every(panel, TimeSpan.FromSeconds(2), () =>
        {
            var cpu = Cpu();
            cpuBar.Set(cpu, $"{cpu:P0}");
            var (mem, totalGb) = Memory();
            memBar.Set(mem, $"{mem:P0} · {totalGb:0} GB");
            var (disk, freeGb) = Disk();
            diskBar.Set(disk, Lang.T($"{freeGb:0} GB libres", $"{freeGb:0} GB free"));
            if (SystemStatus.Battery() is { } battery)
            {
                batBar.Element.Visibility = Visibility.Visible;
                batBar.Set(battery.Percent / 100.0, $"{battery.Percent} %" + (battery.Charging ? Lang.T(" · cargando", " · charging") : ""));
            }
            else batBar.Element.Visibility = Visibility.Collapsed;
        });
        return panel;
    }

    private sealed class Ring
    {
        private readonly Path _arc;
        private readonly TextBlock _value;
        private readonly double _size;
        public StackPanel Element { get; } = new() { HorizontalAlignment = HorizontalAlignment.Center };

        public Ring(double size, Color color, string label)
        {
            _size = size;
            var grid = new Grid { Width = size, Height = size };
            grid.Children.Add(new Ellipse { Stroke = WidgetCard.Faint, StrokeThickness = 7, Margin = new Thickness(3.5) });
            _arc = new Path { Stroke = new SolidColorBrush(color), StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            grid.Children.Add(_arc);
            _value = WidgetCard.Label("", 13, WidgetCard.Text, FontWeights.SemiBold);
            _value.HorizontalAlignment = HorizontalAlignment.Center;
            _value.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(_value);
            Element.Children.Add(grid);
            var caption = WidgetCard.Label(label, 11, WidgetCard.Dim);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.Margin = new Thickness(0, 5, 0, 0);
            Element.Children.Add(caption);
        }

        public void Set(double value)
        {
            value = Math.Clamp(value, 0.001, 0.999);
            var r = _size / 2 - 3.5;
            var c = _size / 2;
            var angle = value * 2 * Math.PI;
            var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
            var figure = new PathFigure { StartPoint = new Point(c, c - r) };
            figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, value > 0.5, SweepDirection.Clockwise, true));
            _arc.Data = new PathGeometry([figure]);
            _value.Text = $"{Math.Round(value * 100)}%";
        }
    }

    private sealed class Bar
    {
        private readonly Border _fill;
        private readonly TextBlock _value;
        public Grid Element { get; } = new() { Margin = new Thickness(0, 9, 0, 0) };

        public Bar(string label, Color color)
        {
            Element.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Element.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Element.Children.Add(WidgetCard.Label(label, 11.5, WidgetCard.Text));
            _value = WidgetCard.Label("", 11.5, WidgetCard.Dim);
            _value.HorizontalAlignment = HorizontalAlignment.Right;
            Element.Children.Add(_value);
            var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = WidgetCard.Faint, Margin = new Thickness(0, 4, 0, 0) };
            _fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Child = _fill;
            Grid.SetRow(track, 1);
            Element.Children.Add(track);
        }

        public void Set(double value, string text)
        {
            _value.Text = text;
            var width = DesktopWidgets.Wide - 36;
            _fill.Width = Math.Max(6, width * Math.Clamp(value, 0, 1));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
}

// ---------------------------------------------------------------- Music

internal static class MusicWidget
{
    public static FrameworkElement Build(WidgetInfo info, double width, double height)
    {
        var small = info.Size == "small";
        var artSize = small ? 64.0 : 112.0;
        var art = new Image { Width = artSize, Height = artSize, Stretch = Stretch.UniformToFill };
        var artBox = new Border
        {
            Width = artSize,
            Height = artSize,
            CornerRadius = new CornerRadius(10),
            Background = WidgetCard.Faint,
            Clip = new RectangleGeometry(new Rect(0, 0, artSize, artSize), 10, 10),
            Child = new Grid
            {
                Children =
                {
                    new TextBlock { Text = "\uE8D6", FontFamily = WidgetCard.IconFont, FontSize = artSize * 0.36, Foreground = WidgetCard.Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    art,
                },
            },
        };
        var title = WidgetCard.Label(Lang.T("Nada en reproducción", "Not Playing"), small ? 12.5 : 15, WidgetCard.Text, FontWeights.SemiBold);
        var artist = WidgetCard.Label("", small ? 11.5 : 13, WidgetCard.Dim);
        title.TextWrapping = TextWrapping.NoWrap;

        GlobalSystemMediaTransportControlsSession? session = null;
        var shownSong = "";
        var play = Button("\uE768", small ? 30 : 36, () => session?.TryTogglePlayPauseAsync());
        var playGlyph = (TextBlock)play.Child;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (!small) buttons.Children.Add(Button("\uE892", 36, () => session?.TrySkipPreviousAsync()));
        buttons.Children.Add(play);
        if (!small) buttons.Children.Add(Button("\uE893", 36, () => session?.TrySkipNextAsync()));

        FrameworkElement root;
        if (small)
        {
            var grid = new Grid { Margin = new Thickness(14) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            artBox.HorizontalAlignment = HorizontalAlignment.Left;
            artBox.VerticalAlignment = VerticalAlignment.Top;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(artBox);
            grid.Children.Add(buttons);
            Grid.SetRow(title, 1);
            Grid.SetRow(artist, 2);
            grid.Children.Add(title);
            grid.Children.Add(artist);
            root = grid;
        }
        else
        {
            var grid = new Grid { Margin = new Thickness(18, 0, 18, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            artBox.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(artBox);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            right.Children.Add(title);
            right.Children.Add(artist);
            buttons.Margin = new Thickness(-6, 10, 0, 0);
            right.Children.Add(buttons);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            root = grid;
        }

        var dispatcher = root.Dispatcher;
        GlobalSystemMediaTransportControlsSessionManager? manager = null;

        async Task Show()
        {
            try
            {
                session = manager?.GetCurrentSession();
                if (session is null)
                {
                    title.Text = Lang.T("Nada en reproducción", "Not Playing");
                    artist.Text = "";
                    art.Source = null;
                    shownSong = "";
                    playGlyph.Text = "\uE768";
                    return;
                }
                var props = await session.TryGetMediaPropertiesAsync();
                title.Text = string.IsNullOrWhiteSpace(props.Title) ? Lang.T("Nada en reproducción", "Not Playing") : props.Title;
                artist.Text = props.Artist ?? "";
                // The cover only when the song changes: decoding it every couple of seconds wasted memory.
                var song = session.SourceAppUserModelId + "|" + props.Title + "|" + props.Artist;
                if (song != shownSong)
                {
                    shownSong = song;
                    art.Source = props.Thumbnail is null ? null : await Picture(props.Thumbnail);
                }
                playGlyph.Text = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? "\uE769" : "\uE768";
            }
            catch (Exception)
            {
            }
        }

        root.Loaded += async (_, _) =>
        {
            try
            {
                manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            }
            catch (Exception)
            {
                return;
            }
            await Show();
        };
        // Kept up to date with a light look every couple of seconds (the next song, playing or paused).
        WidgetCard.Every(root, TimeSpan.FromSeconds(2), () => dispatcher.BeginInvoke(async () => await Show()));
        return root;
    }

    private static Border Button(string glyph, double size, Action click)
    {
        var button = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = WidgetCard.IconFont,
                FontSize = size * 0.45,
                Foreground = WidgetCard.Text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        button.MouseEnter += (_, _) => button.Background = Theme.Brush(Theme.HoverFill);
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    private static async Task<ImageSource?> Picture(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var source = stream.AsStreamForRead();
            var memory = new MemoryStream();
            await source.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = memory;
            image.DecodePixelWidth = 240;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

// ---------------------------------------------------------------- Notes

internal static class NotesWidget
{
    public static FrameworkElement Build(WidgetInfo info, double width, double height, bool preview)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 12, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = "\uE70B", FontFamily = WidgetCard.IconFont, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x00)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) });
        head.Children.Add(WidgetCard.Label(Lang.T("Notas", "Notes"), 13, WidgetCard.Text, FontWeights.SemiBold));
        grid.Children.Add(head);

        var file = DesktopWidgets.NotesFile(info.Id);
        var text = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = WidgetCard.Text,
            CaretBrush = WidgetCard.Text,
            SelectionBrush = Theme.Brush(Theme.Accent),
            FontFamily = WidgetCard.TextFont,
            FontSize = 13,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Margin = new Thickness(-2, 6, 0, 0),
            Padding = new Thickness(0),
            IsReadOnly = preview,
            FocusVisualStyle = null,
        };
        try
        {
            text.Text = preview ? Lang.T("Comprar pan\nLlamar a Marta\nIdeas para el finde", "Buy bread\nCall Sam\nIdeas for the weekend")
                : File.Exists(file) ? File.ReadAllText(file) : "";
        }
        catch (Exception)
        {
        }
        var hint = WidgetCard.Label(Lang.T("Escribe aquí…", "Write here…"), 13, WidgetCard.Dim);
        hint.Margin = new Thickness(0, 6, 0, 0);
        hint.IsHitTestVisible = false;
        hint.Visibility = text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(text, 1);
        Grid.SetRow(hint, 1);
        grid.Children.Add(text);
        grid.Children.Add(hint);

        if (!preview)
        {
            // Saved by itself half a second after typing stops.
            var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            save.Tick += (_, _) =>
            {
                save.Stop();
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, text.Text);
                }
                catch (Exception)
                {
                }
            };
            text.TextChanged += (_, _) =>
            {
                hint.Visibility = text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                save.Stop();
                save.Start();
            };
            text.LostKeyboardFocus += (_, _) =>
            {
                if (!save.IsEnabled) return;
                save.Stop();
                try { File.WriteAllText(file, text.Text); } catch (Exception) { }
            };
        }
        return grid;
    }
}

// ---------------------------------------------------------------- Weather

/// <summary>
/// The weather where the user says (Open-Meteo, free and without an account): the city's name goes to its
/// search to find where it is, then only that place's coordinates, every 30 minutes while the widget is on.
/// </summary>
internal static class WeatherWidget
{
    private sealed record Forecast(DateTime At, double Temperature, int Code, bool IsDay, double High, double Low,
        List<(DateTime Hour, double Temperature, int Code, bool IsDay)> Hours);

    private static readonly Dictionary<string, Forecast> Cache = [];
    private static readonly HttpClient Http = MakeClient();

    private static HttpClient MakeClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var version = typeof(WeatherWidget).Assembly.GetName().Version;
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CleanDock/{version?.Major}.{version?.Minor}.{version?.Build}");
        return client;
    }

    public static (FrameworkElement Content, Brush? Background) Build(WidgetInfo info, double width, double height, bool preview)
    {
        var holder = new Border();
        var background = new LinearGradientBrush(Color.FromRgb(0x3A, 0x8D, 0xDE), Color.FromRgb(0x1F, 0x5F, 0xB4), 90);

        if (preview)
        {
            var now = DateTime.Now;
            var sample = new Forecast(now, 21, 1, true, 24, 13,
                Enumerable.Range(1, 5).Select(i => (now.AddHours(i), 21.0 + (i < 3 ? i : 5 - i), i == 4 ? 3 : 1, true)).ToList());
            holder.Child = Show("Madrid", sample, info.Size, background);
            return (holder, background);
        }

        if (info.Latitude is null || info.Longitude is null)
        {
            holder.Child = AskCity(info);
            return (holder, background);
        }

        var key = $"{info.Latitude:0.###},{info.Longitude:0.###}";
        async Task Refresh()
        {
            if (!Cache.TryGetValue(key, out var forecast) || DateTime.Now - forecast.At > TimeSpan.FromMinutes(30))
            {
                var fresh = await Load(info.Latitude!.Value, info.Longitude!.Value);
                if (fresh is not null) Cache[key] = forecast = fresh;
            }
            holder.Child = forecast is null
                ? Message(info.City ?? "", Lang.T("No se pudo cargar el tiempo", "Couldn't load the weather"))
                : Show(info.City ?? "", forecast, info.Size, background);
        }
        if (Cache.TryGetValue(key, out var cached)) holder.Child = Show(info.City ?? "", cached, info.Size, background);
        else holder.Child = Message(info.City ?? "", Lang.T("Cargando…", "Loading…"));
        WidgetCard.Every(holder, TimeSpan.FromMinutes(10), () => _ = Refresh());
        return (holder, background);
    }

    private static FrameworkElement Message(string city, string text)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 14, 14, 14) };
        panel.Children.Add(WidgetCard.Label(city, 14, Brushes.White, FontWeights.SemiBold));
        var line = WidgetCard.Label(text, 12, new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
        line.TextWrapping = TextWrapping.Wrap;
        line.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(line);
        return panel;
    }

    /// <summary>First use: a box to type the city in.</summary>
    private static FrameworkElement AskCity(WidgetInfo info)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 14, 14, 14) };
        panel.Children.Add(WidgetCard.Label(Lang.T("El tiempo", "Weather"), 14, Brushes.White, FontWeights.SemiBold));
        var hint = WidgetCard.Label(Lang.T("Escribe tu ciudad y pulsa Intro", "Type your city and press Enter"), 11.5, new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 4, 0, 8);
        panel.Children.Add(hint);
        var box = new TextBox
        {
            FontFamily = WidgetCard.TextFont,
            FontSize = 13,
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 5),
            Template = RoundedBox(),
        };
        panel.Children.Add(box);
        var status = WidgetCard.Label("", 11, new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(status);
        box.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(box.Text)) return;
            e.Handled = true;
            status.Text = Lang.T("Buscando…", "Searching…");
            var place = await FindCity(box.Text.Trim());
            if (place is null)
            {
                status.Text = Lang.T("No la encuentro. Prueba con otro nombre.", "Couldn't find it. Try another name.");
                return;
            }
            DesktopWidgets.Update(info.Id, w =>
            {
                w.City = place.Value.Name;
                w.Latitude = place.Value.Latitude;
                w.Longitude = place.Value.Longitude;
            });
        };
        panel.Loaded += (_, _) => box.Focus();
        return panel;
    }

    private static ControlTemplate RoundedBox()
    {
        var template = new ControlTemplate(typeof(TextBox));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        border.AppendChild(host);
        template.VisualTree = border;
        return template;
    }

    private static FrameworkElement Show(string city, Forecast f, string size, LinearGradientBrush background)
    {
        // Night or bad weather: a darker sky.
        var (top, bottom) = !f.IsDay ? (Color.FromRgb(0x1D, 0x2A, 0x4A), Color.FromRgb(0x0D, 0x14, 0x2A))
            : f.Code >= 45 ? (Color.FromRgb(0x6B, 0x80, 0x98), Color.FromRgb(0x45, 0x57, 0x6C))
            : (Color.FromRgb(0x3A, 0x8D, 0xDE), Color.FromRgb(0x1F, 0x5F, 0xB4));
        background.GradientStops[0].Color = top;
        background.GradientStops[1].Color = bottom;

        var white = Brushes.White;
        var soft = new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
        var grid = new Grid { Margin = new Thickness(16, 14, 16, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(WidgetCard.Label(city, 14, white, FontWeights.SemiBold));
        grid.Children.Add(name);
        var temp = new TextBlock { Text = $"{Math.Round(f.Temperature)}°", FontFamily = WidgetCard.DisplayFont, FontSize = 44, FontWeight = FontWeights.Light, Foreground = white, Margin = new Thickness(-1, -4, 0, 0) };
        Grid.SetRow(temp, 1);
        grid.Children.Add(temp);

        var bottomPanel = new StackPanel();
        var icon = Icon(f.Code, f.IsDay, 20);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 0, 0, 3);
        bottomPanel.Children.Add(icon);
        bottomPanel.Children.Add(WidgetCard.Label(Describe(f.Code), 12.5, white, FontWeights.SemiBold));
        bottomPanel.Children.Add(WidgetCard.Label(Lang.T($"Máx.: {Math.Round(f.High)}°  Mín.: {Math.Round(f.Low)}°", $"H:{Math.Round(f.High)}°  L:{Math.Round(f.Low)}°"), 12, soft));
        Grid.SetRow(bottomPanel, 3);
        grid.Children.Add(bottomPanel);

        if (size == "small") return grid;

        // Medium: the next five hours on the right.
        var wide = new Grid();
        wide.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(172) });
        wide.ColumnDefinitions.Add(new ColumnDefinition());
        wide.Children.Add(grid);
        var hours = new UniformGrid { Columns = 5, Rows = 1, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var hour in f.Hours.Take(5))
        {
            var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var label = WidgetCard.Label(hour.Hour.ToString("HH", CultureInfo.InvariantCulture), 12, soft, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(label);
            var small = Icon(hour.Code, hour.IsDay, 22);
            small.Margin = new Thickness(0, 10, 0, 10);
            small.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(small);
            var t = WidgetCard.Label($"{Math.Round(hour.Temperature)}°", 14, white, FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(t);
            hours.Children.Add(column);
        }
        Grid.SetColumn(hours, 1);
        wide.Children.Add(hours);
        return wide;
    }

    private static string Describe(int code) => code switch
    {
        0 => Lang.T("Despejado", "Clear"),
        1 => Lang.T("Mayormente despejado", "Mostly Clear"),
        2 => Lang.T("Parcialmente nublado", "Partly Cloudy"),
        3 => Lang.T("Nublado", "Cloudy"),
        45 or 48 => Lang.T("Niebla", "Fog"),
        >= 51 and <= 57 => Lang.T("Llovizna", "Drizzle"),
        >= 61 and <= 67 => Lang.T("Lluvia", "Rain"),
        >= 71 and <= 77 => Lang.T("Nieve", "Snow"),
        >= 80 and <= 82 => Lang.T("Chubascos", "Showers"),
        85 or 86 => Lang.T("Chubascos de nieve", "Snow Showers"),
        >= 95 => Lang.T("Tormenta", "Thunderstorm"),
        _ => "",
    };

    /// <summary>A small weather picture, drawn: sun, moon, clouds, rain, snow, storm or fog.</summary>
    private static FrameworkElement Icon(int code, bool day, double size)
    {
        var canvas = new Canvas { Width = size, Height = size };
        var sunColor = new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A));
        var cloudColor = new SolidColorBrush(Color.FromArgb(0xF4, 0xFF, 0xFF, 0xFF));
        var s = size / 24;

        void Sun(double cx, double cy, double r)
        {
            if (!day)
            {
                var moon = new CombinedGeometry(GeometryCombineMode.Exclude,
                    new EllipseGeometry(new Point(cx, cy), r * 1.2, r * 1.2),
                    new EllipseGeometry(new Point(cx + r * 0.8, cy - r * 0.6), r * 1.1, r * 1.1));
                canvas.Children.Add(new Path { Data = moon, Fill = Brushes.White });
                return;
            }
            canvas.Children.Add(new Path { Data = new EllipseGeometry(new Point(cx, cy), r, r), Fill = sunColor });
            for (var i = 0; i < 8; i++)
            {
                var a = i * Math.PI / 4;
                canvas.Children.Add(new Line
                {
                    X1 = cx + Math.Cos(a) * r * 1.45, Y1 = cy + Math.Sin(a) * r * 1.45,
                    X2 = cx + Math.Cos(a) * r * 1.9, Y2 = cy + Math.Sin(a) * r * 1.9,
                    Stroke = sunColor, StrokeThickness = 1.6 * s, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                });
            }
        }
        void Cloud(double x, double y, double w)
        {
            var k = w / 20;
            var g = new GeometryGroup { FillRule = FillRule.Nonzero };
            g.Children.Add(new EllipseGeometry(new Point(x + 6 * k, y + 8 * k), 4.5 * k, 4.5 * k));
            g.Children.Add(new EllipseGeometry(new Point(x + 11 * k, y + 5.5 * k), 6 * k, 6 * k));
            g.Children.Add(new EllipseGeometry(new Point(x + 15.5 * k, y + 8.5 * k), 4 * k, 4 * k));
            g.Children.Add(new RectangleGeometry(new Rect(x + 6 * k, y + 8 * k, 9.5 * k, 4.5 * k)));
            canvas.Children.Add(new Path { Data = g, Fill = cloudColor });
        }
        void Drops(Brush brush, bool dots)
        {
            for (var i = 0; i < 3; i++)
            {
                var x = (7 + i * 5) * s;
                if (dots) canvas.Children.Add(new Path { Data = new EllipseGeometry(new Point(x, 20.5 * s), 1.3 * s, 1.3 * s), Fill = brush });
                else canvas.Children.Add(new Line { X1 = x, Y1 = 17.5 * s, X2 = x - 1.5 * s, Y2 = 22 * s, Stroke = brush, StrokeThickness = 1.6 * s, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            }
        }

        switch (code)
        {
            case 0:
                Sun(12 * s, 12 * s, 5 * s);
                break;
            case 1 or 2:
                Sun(9 * s, 9 * s, 4 * s);
                Cloud(4 * s, 8 * s, 19 * s);
                break;
            case 3:
                Cloud(2 * s, 4 * s, 21 * s);
                break;
            case 45 or 48:
                for (var i = 0; i < 3; i++)
                    canvas.Children.Add(new Line { X1 = (3 + i % 2 * 2) * s, Y1 = (8 + i * 4) * s, X2 = (21 - i % 2 * 2) * s, Y2 = (8 + i * 4) * s, Stroke = cloudColor, StrokeThickness = 2 * s, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                break;
            case >= 71 and <= 77 or 85 or 86:
                Cloud(2 * s, 1 * s, 21 * s);
                Drops(Brushes.White, dots: true);
                break;
            case >= 95:
                Cloud(2 * s, 1 * s, 21 * s);
                canvas.Children.Add(new Path { Data = Geometry.Parse($"M {12 * s},{14 * s} L {9 * s},{19 * s} L {12 * s},{19 * s} L {10 * s},{23.5 * s} L {15.5 * s},{17 * s} L {12.5 * s},{17 * s} L {14 * s},{14 * s} Z".Replace(',', ' ').Replace("  ", " ")), Fill = sunColor });
                break;
            case >= 51:
                Cloud(2 * s, 1 * s, 21 * s);
                Drops(new SolidColorBrush(Color.FromRgb(0x8E, 0xD1, 0xFF)), dots: false);
                break;
            default:
                Cloud(2 * s, 4 * s, 21 * s);
                break;
        }
        return canvas;
    }

    private static async Task<(string Name, double Latitude, double Longitude)?> FindCity(string name)
    {
        try
        {
            var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=1&language={(!Lang.English ? "es" : "en")}&format=json";
            using var json = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (!json.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
            var place = results[0];
            return (place.GetProperty("name").GetString() ?? name, place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<Forecast?> Load(double latitude, double longitude)
    {
        try
        {
            var lat = latitude.ToString("0.####", CultureInfo.InvariantCulture);
            var lon = longitude.ToString("0.####", CultureInfo.InvariantCulture);
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}" +
                      "&current=temperature_2m,weather_code,is_day&hourly=temperature_2m,weather_code,is_day" +
                      "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=2";
            using var json = JsonDocument.Parse(await Http.GetStringAsync(url));
            var root = json.RootElement;
            var current = root.GetProperty("current");
            var daily = root.GetProperty("daily");
            var hourly = root.GetProperty("hourly");
            var times = hourly.GetProperty("time").EnumerateArray().Select(t => DateTime.Parse(t.GetString()!, CultureInfo.InvariantCulture)).ToList();
            var temps = hourly.GetProperty("temperature_2m").EnumerateArray().Select(t => t.GetDouble()).ToList();
            var codes = hourly.GetProperty("weather_code").EnumerateArray().Select(t => t.GetInt32()).ToList();
            var days = hourly.GetProperty("is_day").EnumerateArray().Select(t => t.GetInt32() == 1).ToList();
            var now = DateTime.Parse(current.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
            var hours = new List<(DateTime, double, int, bool)>();
            for (var i = 0; i < times.Count && hours.Count < 5; i++)
                if (times[i] > now) hours.Add((times[i], temps[i], codes[i], days[i]));
            return new Forecast(DateTime.Now,
                current.GetProperty("temperature_2m").GetDouble(),
                current.GetProperty("weather_code").GetInt32(),
                current.GetProperty("is_day").GetInt32() == 1,
                daily.GetProperty("temperature_2m_max")[0].GetDouble(),
                daily.GetProperty("temperature_2m_min")[0].GetDouble(),
                hours);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

// ---------------------------------------------------------------- The gallery

/// <summary>The widgets to add, like the Mac's widget gallery: each kind in its sizes; a click adds it to the desktop.</summary>
internal sealed class WidgetGallery : Window
{
    private const double Scale = 0.72;

    public WidgetGallery()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        Title = Lang.T("Widgets", "Widgets");
        Width = 820;
        Height = 620;
        var work = Screens.Primary.WorkDip;
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
        UseLayoutRounding = true;

        var light = Theme.IsLight;
        var panel = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(light ? Color.FromArgb(0xF4, 0xF4, 0xF4, 0xF6) : Color.FromArgb(0xF2, 0x26, 0x26, 0x2A)),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(16),
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = 270, Opacity = 0.35 },
        };
        var grid = new Grid { Margin = new Thickness(26, 20, 26, 18) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel();
        head.Children.Add(WidgetCard.Label(Lang.T("Widgets", "Widgets"), 22, WidgetCard.Text, FontWeights.SemiBold, WidgetCard.DisplayFont));
        head.Children.Add(WidgetCard.Label(Lang.T("Haz clic en uno para ponerlo en el escritorio. Después, arrástralo donde quieras; clic derecho para cambiar su tamaño o quitarlo.",
            "Click one to put it on the desktop. Then drag it where you like; right-click to change its size or remove it."), 12.5, WidgetCard.Dim));
        grid.Children.Add(head);

        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var kind in DesktopWidgets.Kinds)
        {
            var title = WidgetCard.Label(DesktopWidgets.NameOf(kind), 14, WidgetCard.Text, FontWeights.SemiBold);
            title.Margin = new Thickness(0, 14, 0, 6);
            list.Children.Add(title);
            var row = new WrapPanel();
            foreach (var size in DesktopWidgets.SizesOf(kind)) row.Children.Add(Preview(kind, size));
            list.Children.Add(row);
        }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(-6, 6, -10, 0), Padding = new Thickness(6, 0, 10, 0) };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var done = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = Theme.Brush(Theme.Accent),
            Padding = new Thickness(22, 6, 22, 7),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
            Cursor = Cursors.Hand,
            Child = WidgetCard.Label(Lang.T("Listo", "Done"), 13, Brushes.White, FontWeights.SemiBold),
        };
        done.MouseLeftButtonUp += (_, _) => CloseOnce();
        Grid.SetRow(done, 2);
        grid.Children.Add(done);

        panel.Child = grid;
        Content = panel;
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) CloseOnce();
        };
        Deactivated += (_, _) =>
        {
            if (IsLoaded && !DockMenu.IsOpen) CloseOnce();
        };
        Closing += (_, _) => _closing = true;
        SourceInitialized += (_, _) => Native.HideFromAltTab(new WindowInteropHelper(this).Handle);
    }

    private bool _closing;

    /// <summary>Closes it, once: closing takes the focus away, and the lost focus would close it a second time (and fail).</summary>
    private void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private static FrameworkElement Preview(string kind, string size)
    {
        var (width, height) = DesktopWidgets.SizeOf(size);
        var card = WidgetCard.Make(new WidgetInfo { Kind = kind, Size = size }, width, height, preview: true, margin: 8);
        card.IsHitTestVisible = false;
        var box = new Grid { LayoutTransform = new ScaleTransform(Scale, Scale) };
        box.Children.Add(card);
        var plus = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = Theme.Brush(Theme.Accent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0),
            Opacity = 0,
            Child = new TextBlock { Text = "\uE710", FontFamily = WidgetCard.IconFont, FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        box.Children.Add(plus);
        var caption = WidgetCard.Label(DesktopWidgets.SizeName(size), 11.5, WidgetCard.Dim);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        var column = new StackPanel { Margin = new Thickness(0, 0, 14, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        column.Children.Add(box);
        column.Children.Add(caption);
        column.MouseEnter += (_, _) => plus.Opacity = 1;
        column.MouseLeave += (_, _) => plus.Opacity = 0;
        column.MouseLeftButtonUp += (_, _) => DesktopWidgets.Add(kind, size);
        return column;
    }
}
