using System.Windows.Media;
using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// CleanDock's look: light or dark glass, how see-through it is and whether it blurs. Every window reads its
/// colors here when it's made; <see cref="Changed"/> tells the ones that stay open to redraw.
/// </summary>
internal static class Theme
{
    private static string _mode = "dark";
    private static double _transparency = 0.5;

    public static bool IsLight { get; private set; }
    public static bool Blur { get; private set; } = true;

    /// <summary>Raised after the look changed (settings, or Windows switching light/dark in "auto").</summary>
    public static event Action? Changed;

    static Theme()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (_mode != "auto" || e.Category != UserPreferenceCategory.General) return;
            var light = SystemUsesLight();
            if (light == IsLight) return;
            IsLight = light;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke());
        };
    }

    /// <summary>Takes the look from the settings; tells the open windows if it changed.</summary>
    public static void Apply(DockConfig config)
    {
        var light = config.Theme switch { "light" => true, "dark" => false, _ => SystemUsesLight() };
        var changed = light != IsLight || config.Blur != Blur || Math.Abs(config.Transparency - _transparency) > 0.001 || config.Theme != _mode;
        _mode = config.Theme;
        IsLight = light;
        Blur = config.Blur;
        _transparency = config.Transparency;
        if (changed) Changed?.Invoke();
    }

    /// <summary>Windows' own setting for the taskbar and Start (Settings › Personalization › Colors).</summary>
    private static bool SystemUsesLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is int value && value == 1;

    // ---------------------------------------------------------------- Colors

    /// <summary>
    /// A glass tint: the standard alpha at the middle of the transparency setting, twice as strong at
    /// "less transparent", none at "fully transparent".
    /// </summary>
    private static byte Tint(byte standard) => (byte)Math.Clamp(Math.Round(standard * 2 * (1 - _transparency)), 0, 255);

    /// <summary>Text and icons on the glass.</summary>
    public static Color TextColor => IsLight ? Color.FromArgb(0xF0, 0x1D, 0x1D, 0x1F) : Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF);

    /// <summary>The dock's glass and its thin border.</summary>
    public static Color DockFill => IsLight ? Color.FromArgb(Tint(0x8C), 0xF4, 0xF4, 0xF6) : Color.FromArgb(Tint(0x40), 0xFF, 0xFF, 0xFF);
    public static Color DockBorder => IsLight ? Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF);

    /// <summary>The menu bar's glass.</summary>
    public static Color BarFill => IsLight ? Color.FromArgb(Tint(0x78), 0xF4, 0xF4, 0xF6) : Color.FromArgb(Tint(0x1A), 0x12, 0x12, 0x16);

    /// <summary>A soft highlight under the mouse on the bar, and a stronger one while its menu is open.</summary>
    public static Color HoverFill => IsLight ? Color.FromArgb(0x1C, 0x00, 0x00, 0x00) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
    public static Color PressedFill => IsLight ? Color.FromArgb(0x2C, 0x00, 0x00, 0x00) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);

    /// <summary>Menus, previews and the settings window.</summary>
    public static Color PanelFill => IsLight ? Color.FromArgb(Tint(0xB4), 0xF6, 0xF6, 0xF7) : Color.FromArgb(Tint(0xB8), 0x1E, 0x1E, 0x20);
    public static Color PanelBorder => IsLight ? Color.FromArgb(0x30, 0x00, 0x00, 0x00) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
    public static Color Separator => IsLight ? Color.FromArgb(0x24, 0x00, 0x00, 0x00) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);

    /// <summary>The blue of a highlighted menu line, and the white text on it.</summary>
    public static Color Accent => Color.FromRgb(0x0A, 0x64, 0xD9);

    /// <summary>A slider's empty track; the filled part and the knob are white in both themes, like the Mac.</summary>
    public static Color SliderTrack => IsLight ? Color.FromArgb(0x30, 0x00, 0x00, 0x00) : Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF);
    public static Color SliderFill => IsLight ? Color.FromRgb(0x0A, 0x64, 0xD9) : Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF);

    public static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
