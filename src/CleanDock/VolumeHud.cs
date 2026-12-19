using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// The Mac's volume overlay: a frosted square with a speaker and a row of 16 steps, low in the middle of the
/// screen, whenever the volume changes. The volume keys are taken over (so Windows' own flyout doesn't show
/// as well) and move the volume in the Mac's 16 steps; changes made any other way are noticed too.
/// </summary>
internal sealed class VolumeHud : Window
{
    private const int Steps = 16;
    private const double Side = 200;
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static VolumeHud? _window;
    private static bool _enabled;
    private static (float Level, bool Muted)? _last;
    private static readonly DispatcherTimer Poll = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };

    private readonly DispatcherTimer _hideSoon = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly Border _box = new();
    private readonly TextBlock _speaker = new()
    {
        FontFamily = IconFont,
        FontSize = 84,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 0, 22),
    };
    private readonly Canvas _bar = new() { Height = 7, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(22, 0, 22, 24) };
    private bool _shown;

    static VolumeHud()
    {
        Poll.Tick += (_, _) =>
        {
            var now = SystemStatus.Volume();
            _available = now is not null;
            if (now is { } v && _last is { } old && (Math.Abs(v.Level - old.Level) > 0.004f || v.Muted != old.Muted))
                Announce(v);
            _last = now;
        };
    }

    /// <summary>Turns the overlay (and the takeover of the volume keys) on or off, from the settings.</summary>
    public static void Enable(bool on)
    {
        if (on == _enabled) return;
        _enabled = on;
        if (on)
        {
            _last = SystemStatus.Volume();
            _available = _last is not null;
            Poll.Start();
            InstallKeys();
        }
        else
        {
            Poll.Stop();
            UninstallKeys();
            _window?.HideNow();
        }
    }

    /// <summary>
    /// For CleanDock's own volume slider: its panel already shows the level, so the change it just made
    /// isn't announced again.
    /// </summary>
    public static void Sync() => _last = SystemStatus.Volume();

    private static void Announce((float Level, bool Muted) volume)
    {
        if (!_enabled) return;
        _window ??= new VolumeHud();
        _window.Display(volume.Muted ? 0 : volume.Level, volume.Muted);
    }

    // ---------------------------------------------------------------- The window

    private VolumeHud()
    {
        Title = "CleanDock volume";
        Width = Side;
        Height = Side;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false; // the frosted glass and its rounded corners need a plain window
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;

        var grid = new Grid();
        grid.Children.Add(_speaker);
        grid.Children.Add(_bar);
        _box.Child = grid;
        Content = _box;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd, clickThrough: true);
            Native.MakeFrostedGlass(hwnd, roundCorners: true, blur: true);
        };
        _hideSoon.Tick += (_, _) =>
        {
            _hideSoon.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new QuadraticEase() };
            fade.Completed += (_, _) =>
            {
                if (!_hideSoon.IsEnabled) HideNow();
            };
            _box.BeginAnimation(OpacityProperty, fade);
        };
    }

    private void Display(float level, bool muted)
    {
        var light = Theme.IsLight;
        var ink = light ? Color.FromArgb(0xD0, 0x1D, 0x1D, 0x1F) : Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF);
        _box.Background = Theme.Brush(light ? Color.FromArgb(0xB0, 0xF2, 0xF2, 0xF4) : Color.FromArgb(0x90, 0x2A, 0x2A, 0x2E));
        _speaker.Foreground = Theme.Brush(ink);
        _speaker.Text = muted || level < 0.005f ? "\uE74F"
            : level < 0.34f ? "\uE993"
            : level < 0.67f ? "\uE994"
            : "\uE995";
        DrawBar(level, Theme.Brush(ink), Theme.Brush(light ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)));

        // Low in the middle of the screen, like the Mac: the screen the mouse is on.
        var screen = Screens.AtCursor().BoundsDip;
        Left = screen.Left + screen.Width / 2 - Side / 2;
        Top = screen.Top + screen.Height * 0.72 - Side / 2;

        _hideSoon.Stop();
        _hideSoon.Start();
        if (!_shown)
        {
            _shown = true;
            _box.BeginAnimation(OpacityProperty, null);
            _box.Opacity = 0;
            base.Show();
            _box.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        }
        else
        {
            _box.BeginAnimation(OpacityProperty, null); // a fade-out under way is cancelled
            _box.Opacity = 1;
        }
    }

    /// <summary>16 small blocks; the one at the level is filled only partly.</summary>
    private void DrawBar(float level, Brush filled, Brush empty)
    {
        _bar.Children.Clear();
        const double gap = 2;
        var width = (Side - 44 - gap * (Steps - 1)) / Steps;
        for (var i = 0; i < Steps; i++)
        {
            var x = i * (width + gap);
            var block = new Rectangle { Width = width, Height = 7, RadiusX = 1, RadiusY = 1, Fill = empty };
            Canvas.SetLeft(block, x);
            _bar.Children.Add(block);
            var part = Math.Clamp(level * Steps - i, 0, 1);
            if (part <= 0.02) continue;
            var fill = new Rectangle { Width = width * part, Height = 7, RadiusX = 1, RadiusY = 1, Fill = filled };
            Canvas.SetLeft(fill, x);
            _bar.Children.Add(fill);
        }
    }

    private void HideNow()
    {
        _hideSoon.Stop();
        _shown = false;
        Hide();
    }

    // ---------------------------------------------------------------- The volume keys

    private static IntPtr _hook;
    private static HookProc? _proc;
    private static volatile bool _available;

    private static void InstallKeys()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = KeyHook;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
    }

    public static void UninstallKeys()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private static IntPtr KeyHook(int code, IntPtr message, IntPtr data)
    {
        // Only with a working audio device: otherwise the keys stay Windows' own.
        if (code >= 0 && _available)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            if (key.vkCode is VK_VOLUME_MUTE or VK_VOLUME_DOWN or VK_VOLUME_UP)
            {
                if ((int)message is WM_KEYDOWN or WM_SYSKEYDOWN)
                    Application.Current.Dispatcher.BeginInvoke(() => Press(key.vkCode));
                return 1; // Windows never sees it, so its own flyout stays away
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    /// <summary>Up and down in the Mac's 16 steps; turning it up unmutes.</summary>
    private static void Press(uint key)
    {
        if (SystemStatus.Volume() is not { } now) return;
        if (key == VK_VOLUME_MUTE)
        {
            SystemStatus.ToggleMute();
        }
        else
        {
            var step = Math.Round((now.Muted && key == VK_VOLUME_UP ? 0 : now.Level) * Steps);
            step = Math.Clamp(step + (key == VK_VOLUME_UP ? 1 : -1), 0, Steps);
            SystemStatus.SetVolume((float)(step / Steps));
        }
        if (SystemStatus.Volume() is { } after)
        {
            _last = after;
            Announce(after);
        }
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint VK_VOLUME_MUTE = 0xAD;
    private const uint VK_VOLUME_DOWN = 0xAE;
    private const uint VK_VOLUME_UP = 0xAF;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr extraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
