using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CleanDock;

/// <summary>The screen edge the dock sits on.</summary>
internal enum DockEdge { Bottom, Left, Right }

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

/// <summary>A folder in the dock, by the Trash, that opens as a fan or a grid of its files, newest first (a Mac "stack").</summary>
public sealed class StackFolder
{
    /// <summary>The folder. Environment variables are allowed.</summary>
    public string Path { get; set; } = "";

    /// <summary>"added" (newest first), "modified", "name" or "kind".</summary>
    public string Sort { get; set; } = "added";

    /// <summary>"auto" (a fan for a few files, a grid for more), "fan" or "grid".</summary>
    public string View { get; set; } = "auto";

    /// <summary>"folder" (the folder's own icon) or "stack" (the first files piled up).</summary>
    public string Display { get; set; } = "folder";

    internal string FullPath
    {
        get
        {
            var path = Environment.ExpandEnvironmentVariables(Path).TrimEnd('\\', '/');
            return path.EndsWith(':') ? path + "\\" : path; // a whole drive keeps its backslash
        }
    }
}

/// <summary>A folder of apps in the Launchpad (drag one app onto another to make one).</summary>
public sealed class LaunchpadFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "";

    /// <summary>The apps' Start menu ids, in the folder's order.</summary>
    public List<string> Apps { get; set; } = [];
}

/// <summary>Dock settings, stored as JSON in %AppData%\CleanDock\config.json.</summary>
public sealed class DockConfig
{
    public int IconSize { get; set; } = 52;

    /// <summary>How big the icon under the mouse grows (1 = no magnification).</summary>
    public double Magnification { get; set; } = 1.45;

    /// <summary>Slide the dock away until the mouse touches the bottom of the screen.</summary>
    public bool AutoHide { get; set; } = true;

    /// <summary>With auto-hide: the dock stays in sight while the desktop is in front.</summary>
    public bool ShowOnDesktop { get; set; } = true;

    /// <summary>A thin line in the dock, like the Mac's: "none", "trash" (before the folders and the Trash) or "all" (also before the open apps that aren't kept).</summary>
    public string Separators { get; set; } = "trash";

    /// <summary>How round the dock's corners are: "small" (like Windows' windows), "medium" or "large".</summary>
    public string DockCorners { get; set; } = "medium";

    /// <summary>The colour of the dot under open apps: "white", "black" or "auto" (black on the light theme).</summary>
    public string DotColor { get; set; } = "white";

    /// <summary>Hide the Windows taskbar while CleanDock runs. It comes back when CleanDock quits.</summary>
    public bool HideTaskbar { get; set; } = true;

    /// <summary>The Windows key opens CleanDock's Launchpad instead of the Start menu.</summary>
    public bool LaunchpadOnWinKey { get; set; } = true;

    /// <summary>Windows+Tab opens Mission Control (every window spread out) instead of Windows' Task View.</summary>
    public bool MissionControlOnWinTab { get; set; } = true;

    /// <summary>Space in File Explorer shows the selected file large (Quick Look), like the Mac's Finder.</summary>
    public bool QuickLookOnSpace { get; set; } = true;

    /// <summary>Alt+Space opens Spotlight (apps, settings, files and sums), instead of the window's own menu.</summary>
    public bool SpotlightOnAltSpace { get; set; } = true;

    /// <summary>How long Spotlight's clipboard keeps what was copied: off, 30m, 8h or 7d (only in memory).</summary>
    public string ClipboardHistory { get; set; } = "8h";

    /// <summary>The Mac's desktop stacks: the desktop's files gathered into piles down the right side (nothing is moved).</summary>
    public bool DesktopStacks { get; set; }

    /// <summary>How the desktop stacks are grouped: "kind", "modified" or "added" (the date created).</summary>
    public string DesktopStacksGroupBy { get; set; } = "modified";

    /// <summary>A right-click on the desktop's empty space shows CleanDock's Mac-style menu (Use Stacks, New Folder…).</summary>
    public bool DesktopMenu { get; set; } = true;

    /// <summary>A click on an empty spot of the desktop hides its icons, stacks and widgets; another click shows them.</summary>
    public bool HideDesktopOnClick { get; set; }

    /// <summary>Desktop icons pushed by File Explorer when the work area changes (the taskbar hidden or back) go back where they were.</summary>
    public bool KeepDesktopIcons { get; set; } = true;

    /// <summary>Windows+Shift+3, 4 and 5 take screenshots, like the Mac's Cmd+Shift+3, 4 and 5.</summary>
    public bool ScreenshotKeys { get; set; } = true;

    /// <summary>Where screenshots go: "desktop", "documents", "pictures", "clipboard" or a folder's path.</summary>
    public string ScreenshotSaveTo { get; set; } = "desktop";

    /// <summary>Seconds the screenshot bar waits before taking the picture: 0, 5 or 10.</summary>
    public int ScreenshotTimer { get; set; }

    /// <summary>What the screenshot bar picks when it opens: "screen", "window" or "area" (the last one used).</summary>
    public string ScreenshotMode { get; set; } = "area";

    /// <summary>A small picture of the screenshot in the corner for a few seconds, to open it, drag it or delete it.</summary>
    public bool ScreenshotThumbnail { get; set; } = true;

    /// <summary>Pictures of a window get rounded corners and a soft shadow on a see-through background, like the Mac's.</summary>
    public bool ScreenshotShadow { get; set; } = true;

    /// <summary>A camera click when a screenshot is taken.</summary>
    public bool ScreenshotSound { get; set; } = true;

    /// <summary>Show the menu bar across the top of the screen.</summary>
    public bool ShowMenuBar { get; set; } = true;

    /// <summary>The menu bar lives on the desktop, under every window, instead of always on top.</summary>
    public bool MenuBarOnlyOnDesktop { get; set; } = true;

    /// <summary>Blur what's behind the menu bar (on its own, apart from the dock's glass).</summary>
    public bool MenuBarBlur { get; set; } = false;

    /// <summary>A dock on every screen, all alike; off: only on the main screen.</summary>
    public bool DockOnAllScreens { get; set; } = true;

    /// <summary>With an app full screen, pushing the pointer against the top edge slides the menu bar down over it, like the Mac.</summary>
    public bool MenuBarInFullScreen { get; set; } = false;

    /// <summary>An eject button in the menu bar while a USB stick, a memory card or an external disk is plugged in.</summary>
    public bool EjectInMenuBar { get; set; } = true;

    /// <summary>A note at hand in the menu bar.</summary>
    public bool QuickNoteInMenuBar { get; set; } = true;

    /// <summary>A pomodoro timer in the menu bar, and its lengths in minutes.</summary>
    public bool PomodoroInMenuBar { get; set; } = true;
    public int PomodoroFocus { get; set; } = 25;
    public int PomodoroBreak { get; set; } = 5;

    /// <summary>A menu bar on every screen; off: only on the main screen.</summary>
    public bool MenuBarOnAllScreens { get; set; } = true;

    /// <summary>Which edge of the screen the dock sits on: "bottom", "left" or "right".</summary>
    public string Position { get; set; } = "bottom";

    internal DockEdge Edge => Position switch { "left" => DockEdge.Left, "right" => DockEdge.Right, _ => DockEdge.Bottom };

    /// <summary>"dark", "light" or "auto" (follows Windows' own light or dark mode).</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>"es", "en" or "auto" (follows Windows' display language).</summary>
    public string Language { get; set; } = "auto";

    /// <summary>How see-through the glass is, 0 (barely) to 1 (almost clear); 0.5 is the standard look.</summary>
    public double Transparency { get; set; } = 0.5;

    /// <summary>Blur what's behind the glass.</summary>
    public bool Blur { get; set; } = true;

    /// <summary>The Trash (the Recycle Bin) at the end of the dock, like the Mac.</summary>
    public bool TrashInDock { get; set; } = true;

    /// <summary>The paper-crumpling sound when files are dropped on the Trash.</summary>
    public bool TrashSound { get; set; } = true;

    /// <summary>How windows minimize into the dock and come back: "genie", "scale", "pop", "glide" or "none".</summary>
    public string WindowAnimation { get; set; } = "genie";

    /// <summary>How fast that animation is: "fast", "normal" or "slow".</summary>
    public string AnimationSpeed { get; set; } = "slow";

    /// <summary>The Mac-style volume overlay when the volume changes (it takes over the volume keys).</summary>
    public bool VolumeHud { get; set; } = true;

    /// <summary>Shaking the mouse makes the pointer big for a moment, to find it (like the Mac).</summary>
    public bool ShakeToFind { get; set; } = true;

    /// <summary>Once a day, ask GitHub whether there's a newer CleanDock, and offer to update (not in the Store version: the Store updates it).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Ids of apps the user hid from the Launchpad.</summary>
    public HashSet<string> HiddenApps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<PinnedApp> Apps { get; set; } = [];

    /// <summary>The Launchpad's own order: app ids and "folder:&lt;id&gt;"; apps not listed follow by name. Empty: all by name.</summary>
    public List<string> LaunchpadOrder { get; set; } = [];

    /// <summary>The Launchpad's folders of apps.</summary>
    public List<LaunchpadFolder> LaunchpadFolders { get; set; } = [];

    /// <summary>What pushing the pointer into each corner of the screen does; nothing, to start with.</summary>
    public HotCornerSettings HotCorners { get; set; } = new();

    /// <summary>Folders by the Trash; none unless the user adds some (Settings › Stacks).</summary>
    public List<StackFolder> Stacks { get; set; } = [];

    /// <summary>The widgets on the desktop.</summary>
    public List<WidgetInfo> Widgets { get; set; } = [];

    /// <summary>
    /// %AppData%\CleanDock; in the Store package, the package's own data folder, by its real path: without
    /// unvirtualizedResources, %AppData% there is a private copy the watchdog outside the package can't see.
    /// </summary>
    public static string FolderPath { get; } = StorePackage.DataFolder ??
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDock");

    public static string FilePath => System.IO.Path.Combine(FolderPath, "config.json");

    /// <summary>The app was called CDock before: its settings folder moves over the first time.</summary>
    public static void MoveOldFolder()
    {
        try
        {
            var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CDock");
            if (System.IO.Directory.Exists(old) && !System.IO.Directory.Exists(FolderPath)) System.IO.Directory.Move(old, FolderPath);
        }
        catch
        {
            // Then it starts afresh: never a reason not to start.
        }
    }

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
            config.Transparency = Math.Clamp(config.Transparency, 0, 1);
            if (config.Position is not ("bottom" or "left" or "right")) config.Position = "bottom";
            if (config.Theme is not ("dark" or "light" or "auto")) config.Theme = "dark";
            if (config.Language is not ("es" or "en" or "auto")) config.Language = "auto";
            config.Stacks ??= [];
            config.ScreenshotSaveTo = string.IsNullOrWhiteSpace(config.ScreenshotSaveTo) ? "desktop" : config.ScreenshotSaveTo;
            if (config.DesktopStacksGroupBy is not ("kind" or "modified" or "added")) config.DesktopStacksGroupBy = "modified";
            if (config.WindowAnimation is not ("genie" or "scale" or "pop" or "glide" or "none")) config.WindowAnimation = "genie";
            if (config.AnimationSpeed is not ("fast" or "normal" or "slow")) config.AnimationSpeed = "slow";
            if (config.Separators is not ("none" or "trash" or "all")) config.Separators = "trash";
            if (config.DockCorners is not ("small" or "medium" or "large")) config.DockCorners = "medium";
            if (config.DotColor is not ("white" or "black" or "auto")) config.DotColor = "white";
            config.ScreenshotTimer = config.ScreenshotTimer >= 10 ? 10 : config.ScreenshotTimer >= 5 ? 5 : 0;
            config.LaunchpadOrder ??= [];
            config.LaunchpadFolders ??= [];
            config.LaunchpadFolders.RemoveAll(f => f is null || f.Apps is null || f.Apps.Count == 0);
            config.HotCorners ??= new HotCornerSettings();
            config.HotCorners.Clean();
            foreach (var stack in config.Stacks)
            {
                if (stack.Sort is not ("added" or "modified" or "name" or "kind")) stack.Sort = "added";
                if (stack.View is not ("auto" or "fan" or "grid")) stack.View = "auto";
                if (stack.Display is not ("stack" or "folder")) stack.Display = "folder";
            }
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
            new PinnedApp { Name = Lang.T("Explorador de archivos", "File Explorer"), Path = @"%WINDIR%\explorer.exe" },
            new PinnedApp { Name = "Microsoft Edge", Path = @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" },
            // Windows 11's Notepad is a Store app; pin it by its app id so the open one matches.
            new PinnedApp { Name = Lang.T("Bloc de notas", "Notepad"), Path = CleanDock.Shell.AppsFolderPrefix + "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" },
        };

        return new DockConfig
        {
            Apps = candidates.Where(a => CleanDock.Shell.Exists(Environment.ExpandEnvironmentVariables(a.Path))).ToList(),
        };
    }
}
