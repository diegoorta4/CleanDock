using System.Diagnostics;
using System.IO;

namespace CleanDock;

/// <summary>One icon in the dock: a pinned app, an open app, or both.</summary>
internal sealed class DockItem
{
    public required string Key { get; init; }
    public required string Name { get; init; }

    /// <summary>What to open (an .exe, shortcut, folder or "shell:AppsFolder\&lt;app id&gt;"), also used for the icon.</summary>
    public required string Target { get; init; }

    public string? Arguments { get; init; }

    /// <summary>The pinned entry from the config, or null if the app is only open.</summary>
    public PinnedApp? Pin { get; init; }

    /// <summary>The app's open windows, front-most first.</summary>
    public List<IntPtr> Windows { get; } = [];

    public bool IsRunning => Windows.Count > 0;

    /// <summary>The Trash at the end of the dock (the Recycle Bin), not an app.</summary>
    public bool IsTrash { get; init; }

    /// <summary>A folder by the Trash that opens as a fan or a grid of its files (a Mac "stack"), or null.</summary>
    public StackFolder? Stack { get; init; }

    public bool IsStack => Stack is not null;

    /// <summary>The stacks and the Trash sit a little apart from the apps, at the end of the dock.</summary>
    public bool IsRightSide => IsStack || IsTrash;
}

/// <summary>Works out the dock's items from the pinned apps and the open windows.</summary>
internal static class DockItems
{
    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps open, unpinned apps in the order they were first seen, so icons don't jump around.</summary>
    private static readonly List<string> RunningOrder = [];

    /// <summary>Pinned apps first (in config order), then open apps that aren't pinned.</summary>
    public static (List<DockItem> Pinned, List<DockItem> Others) Build(DockConfig config, List<AppWindow> windows)
    {
        // Group windows by app: Store apps by app id, the rest by program file.
        var groups = windows
            .GroupBy(w => w.AppId is not null ? "id:" + w.AppId.ToLowerInvariant() : "exe:" + w.ExePath.ToLowerInvariant())
            .ToList();
        var claimed = new HashSet<string>();

        var pinned = new List<DockItem>();
        foreach (var pin in config.Apps)
        {
            var target = Environment.ExpandEnvironmentVariables(pin.Path);
            var (appId, exePath) = ResolvePin(target);
            var item = new DockItem
            {
                Key = "pin:" + target.ToLowerInvariant(),
                Name = string.IsNullOrWhiteSpace(pin.Name) ? NameFor(target) : pin.Name,
                Target = target,
                Arguments = pin.Arguments,
                Pin = pin,
            };

            foreach (var group in groups)
            {
                var first = group.First();
                var matches = (appId is not null && string.Equals(appId, first.AppId, StringComparison.OrdinalIgnoreCase))
                    || (exePath is not null && string.Equals(exePath, first.ExePath, StringComparison.OrdinalIgnoreCase));
                if (matches && claimed.Add(group.Key)) item.Windows.AddRange(group.Select(w => w.Hwnd));
            }

            pinned.Add(item);
        }

        var open = groups.Where(g => !claimed.Contains(g.Key)).ToDictionary(g => g.Key);
        RunningOrder.RemoveAll(key => !open.ContainsKey(key));
        RunningOrder.AddRange(open.Keys.Where(key => !RunningOrder.Contains(key)));

        var others = new List<DockItem>();
        foreach (var key in RunningOrder)
        {
            var group = open[key];
            var first = group.First();
            var target = first.AppId is not null ? Shell.AppsFolderPrefix + first.AppId : first.ExePath;
            var item = new DockItem { Key = key, Name = NameFor(target), Target = target };
            item.Windows.AddRange(group.Select(w => w.Hwnd));
            others.Add(item);
        }

        return (pinned, others);
    }

    /// <summary>What a pinned entry runs: a Store app id, or a program file (following shortcuts).</summary>
    private static (string? AppId, string? ExePath) ResolvePin(string target)
    {
        if (target.StartsWith(Shell.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            return (target[Shell.AppsFolderPrefix.Length..], null);

        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return (null, Shell.ResolveShortcut(target));

        return (null, target);
    }

    /// <summary>A friendly name: the Store app's name, or the program's description.</summary>
    public static string NameFor(string target)
    {
        if (NameCache.TryGetValue(target, out var cached)) return cached;

        string? name = null;
        if (target.StartsWith(Shell.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            name = Shell.GetDisplayName(target);
        }
        else if (File.Exists(target))
        {
            try { name = FileVersionInfo.GetVersionInfo(target).FileDescription; }
            catch (Exception) { }
        }

        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(target);
        return NameCache[target] = name.Trim();
    }
}
