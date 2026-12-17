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

    /// <summary>Hide the Windows taskbar while CDock runs. It comes back when CDock quits.</summary>
    public bool HideTaskbar { get; set; } = true;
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
            new PinnedApp { Name = "Bloc de notas", Path = @"%WINDIR%\System32\notepad.exe" },
        };

        return new DockConfig
        {
            Apps = candidates.Where(a => File.Exists(Environment.ExpandEnvironmentVariables(a.Path))).ToList(),
        };
    }
}
