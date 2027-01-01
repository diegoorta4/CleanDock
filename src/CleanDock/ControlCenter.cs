using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.Media.Control;

namespace CleanDock;

/// <summary>
/// The Mac's Control Centre, from the menu bar: rounded tiles on the glass with Wi-Fi and Bluetooth, dark mode,
/// a screenshot and casting to a screen, the brightness of the screen (if it lets itself be changed), the volume,
/// and what's playing, with its buttons.
/// </summary>
internal static class ControlCenter
{
    private const double PanelWidth = 312;
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static Brush Text => Theme.Brush(Theme.TextColor);
    private static Brush Dim => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static Brush TileFill => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static Brush TileBorder => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x10, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static Brush OffFill => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    /// <summary>The panel, for the menu under the Control Centre icon of the bar on <paramref name="screen"/>.</summary>
    /// <param name="statusChanged">Updates the bar's own icons after a change (volume, Wi-Fi).</param>
    public static FrameworkElement Build(ScreenInfo screen, Action statusChanged)
    {
        var panel = new StackPanel { Width = PanelWidth, Margin = new Thickness(2) };

        // ---- Top: the connections on the left; dark mode and two shortcuts on the right.
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition());

        var network = SystemStatus.Network();
        var wifi = new Toggle("\uE701", "Wi-Fi", network.Name ?? Lang.T("Sin conexión", "Not connected"));
        var bluetooth = new Toggle("\uE702", "Bluetooth", "");
        var connections = new StackPanel();
        connections.Children.Add(wifi.Element);
        connections.Children.Add(bluetooth.Element);
        var left = Tile(connections);
        top.Children.Add(left);

        var dark = new Toggle("\uE708", Lang.T("Modo oscuro", "Dark Mode"), "") { On = DarkMode.IsOn };
        dark.Subtitle = OnOff(dark.On);
        dark.Changed += on =>
        {
            if (StorePackage.IsPackaged)
            {
                // The Store copy can't change Windows' own settings in the registry: Windows' Colors page does it.
                dark.On = !on;
                DockMenu.CloseAll();
                try { Process.Start(new ProcessStartInfo("ms-settings:colors") { UseShellExecute = true }); } catch (Exception) { }
                return;
            }
            DarkMode.Set(on);
            dark.Subtitle = OnOff(on);
        };
        var shortcuts = new Grid();
        shortcuts.ColumnDefinitions.Add(new ColumnDefinition());
        shortcuts.ColumnDefinitions.Add(new ColumnDefinition());
        var shot = Small("\uE722", Lang.T("Captura", "Screenshot"), Screenshot.OpenBar); // CleanDock's own bar (Windows+Shift+5)
        // Windows+P: Windows' own Project panel (duplicate, extend, second screen only); Cast (Windows+K) only finds wireless screens.
        var cast = Small("\uE7F4", Lang.T("Proyectar", "Project"), () =>
        {
            DockMenu.CloseAll();
            TopBar.PressKeys(TopBar.VK_LWIN, (byte)'P');
        });
        Grid.SetColumn(cast, 1);
        shortcuts.Children.Add(shot);
        shortcuts.Children.Add(cast);
        var right = new StackPanel();
        right.Children.Add(Tile(dark.Element));
        right.Children.Add(shortcuts);
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        panel.Children.Add(top);

        // ---- Keep awake: no sleep and no screen off, for an hour, two, or until turned off.
        panel.Children.Add(KeepAwakeTile());

        // The radios answer slowly: their switches show as soon as Windows says how they are.
        wifi.Enabled = bluetooth.Enabled = false;
        LoadRadio(RadioKind.WiFi, wifi, on => statusChanged());
        LoadRadio(RadioKind.Bluetooth, bluetooth, null);

        // ---- The screen's brightness, if the screen takes it (most external screens, over DDC/CI).
        var display = SliderTile(Lang.T("Pantalla", "Display"), "\uE706", 0, value => Brightness.Set(screen, value));
        display.Tile.Visibility = Visibility.Collapsed;
        panel.Children.Add(display.Tile);
        _ = LoadBrightness(screen, display);

        // ---- Sound.
        if (SystemStatus.Volume() is { } volume)
        {
            var sound = SliderTile(Lang.T("Sonido", "Sound"), "\uE767", volume.Muted ? 0 : volume.Level, value =>
            {
                SystemStatus.SetVolume((float)value);
                VolumeHud.Sync(); // the panel already shows the level
                statusChanged();
            });
            panel.Children.Add(sound.Tile);
        }

        // ---- What's playing.
        var media = new NowPlaying();
        panel.Children.Add(media.Tile);
        _ = media.Load();

        return panel;
    }

    private static Border KeepAwakeTile()
    {
        var toggle = new Toggle("\uEC32", Lang.T("Mantener despierto", "Keep Awake"), KeepAwake.Describe()) { On = KeepAwake.IsOn };
        toggle.Changed += on => { if (on) KeepAwake.Start(null); else KeepAwake.Stop(); };

        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var options = new (string Label, int? Minutes)[] { ("1 h", 60), ("2 h", 120), ("\u221E", null) };
        var borders = new List<(Border Chip, int? Minutes)>();
        foreach (var (label, minutes) in options)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 3, 9, 4),
                Margin = new Thickness(4, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontFamily = TextFont, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center },
            };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                KeepAwake.Start(minutes);
            };
            borders.Add((chip, minutes));
            chips.Children.Add(chip);
        }

        void Paint()
        {
            toggle.On = KeepAwake.IsOn;
            toggle.Subtitle = KeepAwake.Describe();
            foreach (var (chip, minutes) in borders)
            {
                // The chip of the running choice is blue (a timed one counts from when it was picked).
                var picked = KeepAwake.IsOn && (minutes is null ? KeepAwake.Until is null : KeepAwake.Until is not null && KeepAwake.Minutes == minutes);
                chip.Background = picked ? Theme.Brush(Theme.Accent) : OffFill;
                ((TextBlock)chip.Child).Foreground = picked ? Brushes.White : Text;
            }
        }
        Paint();
        KeepAwake.Changed += Paint;

        var line = new DockPanel();
        DockPanel.SetDock(chips, Dock.Right);
        line.Children.Add(chips);
        line.Children.Add(toggle.Element);
        var tile = Tile(line);
        tile.Unloaded += (_, _) => KeepAwake.Changed -= Paint;
        return tile;
    }

    private static string OnOff(bool on) => on ? Lang.T("Activado", "On") : Lang.T("Desactivado", "Off");

    private static async void LoadRadio(RadioKind kind, Toggle toggle, Action<bool>? changed)
    {
        var radio = await Radios.Find(kind);
        if (radio is null)
        {
            toggle.Subtitle = kind == RadioKind.Bluetooth ? Lang.T("No disponible", "Not available") : toggle.Subtitle;
            toggle.Element.Opacity = kind == RadioKind.Bluetooth ? 0.5 : 1;
            return;
        }
        toggle.On = radio.State == RadioState.On;
        if (kind == RadioKind.Bluetooth) toggle.Subtitle = OnOff(toggle.On);
        toggle.Enabled = true;
        toggle.Changed += async on =>
        {
            toggle.Enabled = false;
            try { await radio.SetStateAsync(on ? RadioState.On : RadioState.Off); }
            catch (Exception) { }
            toggle.On = radio.State == RadioState.On;
            toggle.Subtitle = kind == RadioKind.Bluetooth ? OnOff(toggle.On)
                : toggle.On ? SystemStatus.Network().Name ?? Lang.T("Buscando…", "Looking…") : OnOff(false);
            toggle.Enabled = true;
            changed?.Invoke(toggle.On);
        };
    }

    private static async Task LoadBrightness(ScreenInfo screen, (Border Tile, VolumeSlider Slider) display)
    {
        var level = await Task.Run(() => Brightness.Get(screen));
        if (level is not { } value) return;
        display.Slider.Value = value;
        display.Tile.Visibility = Visibility.Visible;
    }

    private static void Open(string uri)
    {
        DockMenu.CloseAll();
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    // ---------------------------------------------------------------- Pieces

    private static Border Tile(UIElement child) => new()
    {
        CornerRadius = new CornerRadius(12),
        Background = TileFill,
        BorderBrush = TileBorder,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(3),
        Child = child,
    };

    /// <summary>A round button with a glyph: blue when on, grey when off.</summary>
    private static Border Circle(string glyph, double size = 28) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = OffFill,
        Child = new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = size * 0.47,
            Foreground = Text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    /// <summary>A switch line: round button, name and state; the button turns it on or off.</summary>
    private sealed class Toggle
    {
        private readonly Border _circle;
        private readonly TextBlock _subtitle;
        private bool _on;
        private bool _enabled = true;

        public FrameworkElement Element { get; }
        public event Action<bool>? Changed;

        public Toggle(string glyph, string title, string subtitle)
        {
            _circle = Circle(glyph);
            _circle.Cursor = Cursors.Hand;
            _circle.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!_enabled) return;
                On = !On;
                Changed?.Invoke(On);
            };
            _subtitle = new TextBlock { Text = subtitle, FontFamily = TextFont, FontSize = 11, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            texts.Children.Add(new TextBlock { Text = title, FontFamily = TextFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Text });
            texts.Children.Add(_subtitle);
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(_circle, Dock.Left);
            line.Children.Add(_circle);
            line.Children.Add(texts);
            Element = line;
            Paint();
        }

        public bool On
        {
            get => _on;
            set
            {
                _on = value;
                Paint();
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                _circle.Opacity = value ? 1 : 0.55;
            }
        }

        public string Subtitle
        {
            get => _subtitle.Text;
            set => _subtitle.Text = value;
        }

        private void Paint()
        {
            _circle.Background = _on ? Theme.Brush(Theme.Accent) : OffFill;
            ((TextBlock)_circle.Child).Foreground = _on ? Brushes.White : Text;
        }
    }

    /// <summary>A small tile: a glyph and a word, that does something and closes the panel.</summary>
    private static Border Small(string glyph, string label, Action click)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var circle = Circle(glyph, 26);
        circle.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(circle);
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = TextFont,
            FontSize = 11,
            Foreground = Text,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        });
        var tile = Tile(stack);
        tile.Padding = new Thickness(4, 8, 4, 7);
        tile.Cursor = Cursors.Hand;
        tile.MouseEnter += (_, _) => tile.Background = Theme.Brush(Theme.HoverFill);
        tile.MouseLeave += (_, _) => tile.Background = TileFill;
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return tile;
    }

    /// <summary>A tile with a title and a slider, with a glyph on its left.</summary>
    private static (Border Tile, VolumeSlider Slider) SliderTile(string title, string glyph, double value, Action<double> changed)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontFamily = TextFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Text, Margin = new Thickness(0, 0, 0, 6) });
        var row = new DockPanel();
        var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var slider = new VolumeSlider(value, width: PanelWidth - 56);
        slider.ValueChanged += changed;
        row.Children.Add(slider);
        stack.Children.Add(row);
        return (Tile(stack), slider);
    }

    // ---------------------------------------------------------------- What's playing

    /// <summary>The song or video playing in any app (Windows' media controls), with its picture and buttons.</summary>
    private sealed class NowPlaying
    {
        private readonly Image _art = new() { Width = 44, Height = 44, Stretch = Stretch.UniformToFill };
        private readonly TextBlock _title = new() { FontFamily = TextFont, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _artist = new() { FontFamily = TextFont, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _playGlyph;
        private GlobalSystemMediaTransportControlsSession? _session;

        public Border Tile { get; }

        public NowPlaying()
        {
            _title.Foreground = Text;
            _artist.Foreground = Dim;
            var artBox = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(6),
                Background = OffFill,
                ClipToBounds = true,
                Child = _art,
                Clip = new RectangleGeometry(new Rect(0, 0, 44, 44), 6, 6),
            };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
            texts.Children.Add(_title);
            texts.Children.Add(_artist);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(Button("\uE892", () => _session?.TrySkipPreviousAsync()));
            var play = Button("\uE768", () => _session?.TryTogglePlayPauseAsync());
            _playGlyph = (TextBlock)play.Child;
            buttons.Children.Add(play);
            buttons.Children.Add(Button("\uE893", () => _session?.TrySkipNextAsync()));

            var line = new DockPanel();
            DockPanel.SetDock(artBox, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            line.Children.Add(artBox);
            line.Children.Add(buttons);
            line.Children.Add(texts);
            Tile = ControlCenter.Tile(line);
            Tile.Visibility = Visibility.Collapsed; // until something is found playing
        }

        private static Border Button(string glyph, Action click)
        {
            var button = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = IconFont,
                    FontSize = 14,
                    Foreground = Text,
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

        public async Task Load()
        {
            try
            {
                var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _session = manager.GetCurrentSession();
                if (_session is null) return;
                await Show();
                // It keeps up while the panel is open: the next song, paused or playing.
                var dispatcher = Tile.Dispatcher;
                _session.MediaPropertiesChanged += (_, _) => dispatcher.BeginInvoke(async () => await Show());
                _session.PlaybackInfoChanged += (_, _) => dispatcher.BeginInvoke(ShowPlayback);
            }
            catch (Exception)
            {
                // No media controls on this PC: the tile stays hidden.
            }
        }

        private async Task Show()
        {
            if (_session is null) return;
            var props = await _session.TryGetMediaPropertiesAsync();
            if (string.IsNullOrWhiteSpace(props.Title)) return;
            _title.Text = props.Title;
            _artist.Text = string.IsNullOrWhiteSpace(props.Artist) ? AppName(_session.SourceAppUserModelId) : props.Artist;
            _art.Source = props.Thumbnail is null ? null : await Picture(props.Thumbnail);
            ShowPlayback();
            Tile.Visibility = Visibility.Visible;
        }

        private void ShowPlayback()
        {
            var playing = _session?.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _playGlyph.Text = playing ? "\uE769" : "\uE768";
        }

        private static string AppName(string id)
        {
            var name = DockItems.NameFor(Shell.AppsFolderPrefix + id);
            return name.Contains('!') || name.Contains('\\') ? System.IO.Path.GetFileNameWithoutExtension(id) : name;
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
                image.DecodePixelWidth = 96;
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
}

/// <summary>The PC's radios (Wi-Fi, Bluetooth), to turn them on and off like Windows' quick settings.</summary>
internal static class Radios
{
    private static IReadOnlyList<Radio>? _radios;

    public static async Task<Radio?> Find(RadioKind kind)
    {
        try
        {
            if (_radios is null)
            {
                if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return null;
                _radios = await Radio.GetRadiosAsync();
            }
            return _radios.FirstOrDefault(r => r.Kind == kind);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>Windows' light or dark mode, for apps and for Windows itself, as its Settings sets it.</summary>
internal static class DarkMode
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsOn => Registry.CurrentUser.OpenSubKey(Key)?.GetValue("AppsUseLightTheme") is int light && light == 0;

    public static void Set(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        catch (Exception)
        {
            return;
        }
        // Every window is told, as Settings does; some may be slow to answer, so not on the main thread.
        Task.Run(() => SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 300, out _));
    }

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}

/// <summary>
/// A screen's brightness over DDC/CI, which most external screens understand (a laptop's own screen doesn't:
/// then there's no slider). Screens answer slowly, so changes go out one at a time, the latest one winning.
/// </summary>
internal static class Brightness
{
    private static readonly object Gate = new();
    private static (ScreenInfo Screen, double Value)? _pending;
    private static bool _sending;

    /// <summary>The brightness from 0 to 1, or null if the screen doesn't say. Slow: call it off the main thread.</summary>
    public static double? Get(ScreenInfo screen)
    {
        double? result = null;
        WithMonitors(screen, handle =>
        {
            if (result is null && GetMonitorBrightness(handle, out var min, out var current, out var max) && max > min)
                result = (current - min) / (double)(max - min);
        });
        return result;
    }

    public static void Set(ScreenInfo screen, double value)
    {
        lock (Gate)
        {
            _pending = (screen, Math.Clamp(value, 0, 1));
            if (_sending) return;
            _sending = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                (ScreenInfo Screen, double Value) next;
                lock (Gate)
                {
                    if (_pending is not { } p)
                    {
                        _sending = false;
                        return;
                    }
                    next = p;
                    _pending = null;
                }
                WithMonitors(next.Screen, handle =>
                {
                    if (GetMonitorBrightness(handle, out var min, out _, out var max) && max > min)
                        SetMonitorBrightness(handle, (uint)Math.Round(min + (max - min) * next.Value));
                });
            }
        });
    }

    private static void WithMonitors(ScreenInfo screen, Action<IntPtr> use)
    {
        var center = new POINT { X = screen.Bounds.X + screen.Bounds.Width / 2, Y = screen.Bounds.Y + screen.Bounds.Height / 2 };
        var monitor = MonitorFromPoint(center, 2);
        if (monitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0) return;
        var monitors = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, monitors)) return;
        try
        {
            foreach (var m in monitors) use(m.Handle);
        }
        finally
        {
            DestroyPhysicalMonitors(count, monitors);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
}
