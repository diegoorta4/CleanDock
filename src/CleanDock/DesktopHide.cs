using System.Windows;
using System.Windows.Media.Animation;

namespace CleanDock;

/// <summary>
/// A click on an empty spot of the desktop hides everything on it (icons, stacks and widgets) and leaves just the
/// wallpaper; another click on the desktop brings it all back. The click is seen by DesktopMenu's mouse hook (on
/// File Explorer's desktop) or by the stacks' own layer. Nothing is moved: it's only hidden.
/// </summary>
internal static class DesktopHide
{
    private static Func<DockConfig>? _config;
    private static DateTime _lastToggle;
    private static System.Windows.Threading.DispatcherTimer? _keepHidden;

    public static bool IsHidden { get; private set; }

    public static void Init(Func<DockConfig> config) => _config = config;

    public static bool Enabled => _config?.Invoke().HideDesktopOnClick == true;

    /// <summary>A single left click landed on empty desktop.</summary>
    public static void ClickedEmpty()
    {
        if (!Enabled) return;
        // The second click of a double-click isn't another toggle.
        if ((DateTime.UtcNow - _lastToggle).TotalMilliseconds < DoubleClickTime) return;
        _lastToggle = DateTime.UtcNow;
        if (IsHidden) Reveal();
        else Conceal();
    }

    public static void Toggle()
    {
        if (IsHidden) Reveal();
        else Conceal();
    }

    public static void Conceal()
    {
        if (IsHidden) return;
        IsHidden = true;
        if (DesktopStacks.IsOn) DesktopStacks.SetHidden(true);
        else DesktopIcons.Hide();
        DesktopWidgets.SetHidden(true);
        // File Explorer shows its icons again after a refresh or a restart.
        _keepHidden ??= new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _keepHidden.Tick -= KeepHidden;
        _keepHidden.Tick += KeepHidden;
        _keepHidden.Start();
    }

    /// <summary>Shows everything again (also before the stacks are turned on or off, and when the option is turned off).</summary>
    public static void Reveal()
    {
        if (!IsHidden) return;
        IsHidden = false;
        _keepHidden?.Stop();
        if (DesktopStacks.IsOn) DesktopStacks.SetHidden(false);
        else DesktopIcons.Restore();
        DesktopWidgets.SetHidden(false);
    }

    private static void KeepHidden(object? sender, EventArgs e)
    {
        if (IsHidden && !DesktopStacks.IsOn) DesktopIcons.Hide();
    }

    /// <summary>Fades a window out and hides it, or shows it and fades it in.</summary>
    public static void Fade(Window window, bool hide)
    {
        var to = hide ? 0.0 : 1.0;
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(hide ? 180 : 220)) { EasingFunction = new QuadraticEase() };
        if (hide) fade.Completed += (_, _) => { if (IsHidden) window.Hide(); };
        else if (!window.IsVisible)
        {
            window.Opacity = 0;
            try { window.Show(); }
            catch (InvalidOperationException) { return; } // being closed
        }
        window.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private static int DoubleClickTime => (int)GetDoubleClickTime();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
