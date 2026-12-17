using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CDock;

/// <summary>An app pinned to the dock.</summary>
public sealed class PinnedApp
{
    /// <summary>Name shown in the tooltip.</summary>
    public string Name { get; set; } = "";

    /// <summary>Path to an .exe, a shortcut (.lnk), a folder or a URI. Environment variables are allowed.</summary>
    public string Path { get; set; } = "";

    /// <summary>Optional command-line arguments.</summary>
    public string? Arguments { get; set; }
}

/// <summary>Dock settings, stored as JSON in %AppData%\CDock\config.json.</summary>
public sealed class DockConfig
{
    public int IconSize { get; set; } = 48;

    /// <summary>How big the icon under the mouse grows (1 = no magnification).</summary>
    public double Magnification { get; set; } = 1.6;

    /// <summary>Slide the dock away until the mouse touches the bottom of the screen.</summary>
    public bool AutoHide { get; set; }

    /// <summary>Hide the Windows taskbar while CDock runs. It comes back when CDock quits.</summary>
    public bool HideTaskbar { get; set; } = true;

    /// <summary>The Windows key opens CDock's Launchpad instead of the Start menu.</summary>
    public bool LaunchpadOnWinKey { get; set; } = true;

    /// <summary>Show the menu bar across the top of the screen.</summary>
    public bool ShowMenuBar { get; set; } = true;

    /// <summary>The menu bar lives on the desktop, under every window, instead of always on top.</summary>
    public bool MenuBarOnlyOnDesktop { get; set; }


    /// <summary>Ids of apps the user hid from the Launchpad.</summary>
    public HashSet<string> HiddenApps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<PinnedApp> Apps { get; set; } = [];

    public static string FolderPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CDock");

    public static string FilePath => System.IO.Path.Combine(FolderPath, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Loads the config, creating it with default apps the first time.</summary>
    public static DockConfig Load()
    {
        if (File.Exists(FilePath))
        {
            var config = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(FilePath), JsonOptions) ?? new DockConfig();
            config.IconSize = Math.Clamp(config.IconSize, 24, 128);
            config.Magnification = Math.Clamp(config.Magnification, 1, 2.5);
            config.HiddenApps = new HashSet<string>(config.HiddenApps, StringComparer.OrdinalIgnoreCase);
            return config;
        }

        var defaults = CreateDefault();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        Directory.CreateDirectory(FolderPath);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    private static DockConfig CreateDefault()
    {
        var candidates = new[]
        {
            new PinnedApp { Name = "Explorador de archivos", Path = @"%WINDIR%\explorer.exe" },
            new PinnedApp { Name = "Microsoft Edge", Path = @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" },
            // Windows 11's Notepad is a Store app; pin it by its app id so the open one matches.
            new PinnedApp { Name = "Bloc de notas", Path = CDock.Shell.AppsFolderPrefix + "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" },
        };

        return new DockConfig
        {
            Apps = candidates.Where(a => CDock.Shell.Exists(Environment.ExpandEnvironmentVariables(a.Path))).ToList(),
        };
    }
}
