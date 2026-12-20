using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>An app the Launchpad can open.</summary>
internal sealed class LaunchApp(string name, string id)
{
    public string Name { get; } = name;

    /// <summary>The Start menu's id for the app; it opens as <c>shell:AppsFolder\&lt;id&gt;</c>.</summary>
    public string Id { get; } = id;

    public string Target => Shell.AppsFolderPrefix + Id;
}

/// <summary>
/// The apps installed on the PC, as the Start menu lists them, minus clutter: Windows' admin tools,
/// manuals, web links and uninstallers. Icons are loaded once and kept.
/// </summary>
internal static class AppCatalog
{
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static List<LaunchApp> _apps = [];
    private static DateTime _loadedAt = DateTime.MinValue;

    // Programs in Windows' own folders (System32, SysWOW64, Windows): consoles and admin tools.
    private static readonly string[] SystemFolders =
    [
        "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", // System32
        "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", // SysWOW64
        "{F38BF404-1D43-42F2-9305-67DE0B28FC23}", // Windows
    ];

    private static readonly string[] HiddenExtensions = [".msc", ".txt", ".html", ".htm", ".chm", ".pdf", ".bat", ".url"];

    // Admin tools whose ids don't give them away (Spanish and English names).
    private static readonly HashSet<string> HiddenNames = new(StringComparer.CurrentCultureIgnoreCase)
    {
        "Administración de equipos", "Computer Management", "Directiva de seguridad local", "Local Security Policy",
        "Monitor de recursos", "Resource Monitor", "Monitor de rendimiento", "Performance Monitor",
        "Programador de tareas", "Task Scheduler", "Visor de eventos", "Event Viewer",
        "Herramientas de Windows", "Windows Tools", "Ejecutar", "Run", "Panel de control", "Control Panel",
        "Conexión a Escritorio remoto", "Remote Desktop Connection", "Windows Media Player Legacy",
        "Servicios de componentes", "Component Services",
    };

    /// <summary>The apps, sorted by name, without the ones the user hid.</summary>
    public static IReadOnlyList<LaunchApp> Apps(ICollection<string> hiddenIds)
    {
        // New installs show up: re-read the list (cheap) if it's more than a minute old.
        if (DateTime.Now - _loadedAt > TimeSpan.FromMinutes(1)) Reload();
        return _apps.Where(a => !hiddenIds.Contains(a.Id)).ToList();
    }

    /// <summary>Reads the list again next time (after installing or uninstalling something).</summary>
    public static void Forget() => _loadedAt = DateTime.MinValue;

    public static ImageSource? Icon(LaunchApp app)
    {
        if (!Icons.TryGetValue(app.Id, out var icon)) Icons[app.Id] = icon = Shrink(Shell.GetIcon(app.Target));
        return icon;
    }

    /// <summary>
    /// Kept at the size the Launchpad shows them (96 DIPs, a little more while dragged), not the 256 px Windows
    /// gives: a quarter of the memory for every installed app. Shrunk smoothly from the large one, so the edges
    /// stay clean (asking Windows for a small icon gives rough ones).
    /// </summary>
    private static ImageSource? Shrink(System.Windows.Media.Imaging.BitmapSource? icon)
    {
        if (icon is null) return null;
        var size = (int)Math.Ceiling(108 * Screens.Scale);
        if (icon.PixelWidth <= size) return icon;
        var visual = new System.Windows.Media.DrawingVisual();
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, System.Windows.Media.BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen()) dc.DrawImage(icon, new System.Windows.Rect(0, 0, size, size * (double)icon.PixelHeight / icon.PixelWidth));
        var small = new System.Windows.Media.Imaging.RenderTargetBitmap(size, (int)Math.Ceiling(size * (double)icon.PixelHeight / icon.PixelWidth), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        small.Render(visual);
        small.Freeze();
        return small;
    }

    /// <summary>Loads the list and, a few at a time while CleanDock is idle, every icon, so the Launchpad opens at once.</summary>
    public static void WarmUp(Dispatcher dispatcher)
    {
        Reload();
        var queue = new Queue<LaunchApp>(_apps);
        void Next()
        {
            for (var i = 0; i < 4 && queue.Count > 0; i++) Icon(queue.Dequeue());
            if (queue.Count > 0) dispatcher.BeginInvoke(Next, DispatcherPriority.ApplicationIdle);
        }
        dispatcher.BeginInvoke(Next, DispatcherPriority.ApplicationIdle);
    }

    private static void Reload()
    {
        _apps = Shell.ListApps()
            .Where(a => IsUseful(a.Name, a.Id))
            .GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace))
            .Select(a => new LaunchApp(a.Name, a.Id))
            .ToList();
        _loadedAt = DateTime.Now;
    }

    private static bool IsUseful(string name, string id)
    {
        if (HiddenNames.Contains(name)) return false;
        if (SystemFolders.Any(f => id.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return false;
        if (HiddenExtensions.Any(e => id.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return false;
        if (id.Contains("://")) return false; // web pages, manuals
        var lower = name.ToLowerInvariant();
        return !(lower.Contains("desinstal") || lower.Contains("uninstall") || lower.Contains("léame") || lower.Contains("readme")
              || lower.Contains("error reporter") || lower.Contains("app recovery") || lower.Contains("reload configuration")
              || lower.Contains("a prueba de errores") || lower.Contains("safe mode") || lower.Contains("navegación privada")
              || lower.Contains("private browsing"));
    }

    /// <summary>True if the name contains the text, ignoring case and accents ("camara" finds "Cámara").</summary>
    public static bool Matches(LaunchApp app, string text) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(app.Name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    public static bool StartsWith(LaunchApp app, string text) =>
        CultureInfo.CurrentCulture.CompareInfo.IsPrefix(app.Name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
}
