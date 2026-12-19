using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// The new version notice. Shortly after starting and then once a day, it asks GitHub for the latest release
/// (nothing of the user's is sent: only a plain request for the release list's newest entry). If it's newer,
/// a glass notice says what's new, with "Update" and "Later". Update downloads the new CleanDock.exe next to
/// this one, checks it, swaps the files (a running .exe can be renamed, not overwritten) and starts the new
/// copy, which waits for this one to quit. Not in the Store version, which the Store keeps up to date, nor in
/// a development build (its .exe isn't the single file published on GitHub).
/// </summary>
internal static class Updater
{
    private const string LatestRelease = "https://api.github.com/repos/diegoorta4/CleanDock/releases/latest";
    private const string ReleasesPage = "https://github.com/diegoorta4/CleanDock/releases/latest";
    public const string AfterUpdateArgument = "--after-update";

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal);
    private static Func<DockConfig>? _config;
    private static bool _busy;

    /// <summary>Not in the Store version: the Store updates it.</summary>
    public static bool Available => !StorePackage.IsPackaged;

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    /// <summary>Checks 30 seconds after starting, then once a day, while the setting is on.</summary>
    public static void Start(Func<DockConfig> config)
    {
        if (!Available) return;
        _config = config;
        Timer.Interval = TimeSpan.FromSeconds(30);
        Timer.Tick += (_, _) =>
        {
            Timer.Interval = TimeSpan.FromHours(24);
            if (_config().CheckForUpdates) Check(manual: false);
        };
        Timer.Start();
    }

    private sealed record Release(Version Version, string Notes, string? ExeUrl);

    /// <summary>Asks GitHub. manual: from the settings' button, so it also says when it's up to date or couldn't check.</summary>
    public static async void Check(bool manual)
    {
        if (_busy || !Available) return;
        _busy = true;
        try
        {
            var release = await Task.Run(Fetch);
            if (release is null)
            {
                if (manual) Tell(Lang.T("No se ha podido comprobar", "Couldn't check"),
                    Lang.T("Mira la conexión a internet y vuelve a intentarlo.", "Check the internet connection and try again."), "\uE783");
                return;
            }
            if (release.Version <= Current)
            {
                if (manual) Tell(Lang.T("CleanDock está al día", "CleanDock is up to date"),
                    Lang.T($"Tienes la última versión, la {Current}.", $"You have the latest version, {Current}."), "\uE73E");
                return;
            }
            Offer(release);
        }
        finally
        {
            _busy = false;
        }
    }

    private static void Tell(string title, string detail, string glyph) =>
        ConfirmDialog.Ask(title, _ => detail, Lang.T("Aceptar", "OK"), glyph, 0, () => { }, cancel: "");

    private static Release? Fetch()
    {
        try
        {
            using var http = NewClient(TimeSpan.FromSeconds(15));
            using var json = JsonDocument.Parse(http.GetStringAsync(LatestRelease).GetAwaiter().GetResult());
            var root = json.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            var notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
            string? exe = null;
            if (root.TryGetProperty("assets", out var assets))
                foreach (var asset in assets.EnumerateArray())
                    if (string.Equals(asset.GetProperty("name").GetString(), "CleanDock.exe", StringComparison.OrdinalIgnoreCase))
                        exe = asset.GetProperty("browser_download_url").GetString();
            return new Release(new Version(version.Major, version.Minor, Math.Max(0, version.Build)), notes, exe);
        }
        catch (Exception)
        {
            return null; // offline, GitHub busy: it tries again tomorrow
        }
    }

    /// <summary>A plain client: a generic name, nothing about the user or the PC.</summary>
    private static HttpClient NewClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"CleanDock/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private static void Offer(Release release) =>
        ConfirmDialog.Ask(
            Lang.T($"Hay una versión nueva: CleanDock {release.Version}", $"A new version is out: CleanDock {release.Version}"),
            _ => Highlights(release.Notes) + Lang.T(" CleanDock se cerrará y se volverá a abrir solo.", " CleanDock will close and open again by itself."),
            Lang.T("Actualizar", "Update"), "\uE896", 0, () => Install(release), cancel: Lang.T("Más tarde", "Later"));

    /// <summary>"Novedades: Calendario y Barra de menú…", from the bold names in the notes' section in the user's language.</summary>
    private static string Highlights(string notes)
    {
        var heading = Lang.T("## Novedades", "## New");
        var start = notes.IndexOf(heading, StringComparison.Ordinal);
        if (start < 0) return Lang.T("Trae mejoras y arreglos.", "It brings improvements and fixes.");
        var section = notes[(start + heading.Length)..];
        var end = section.IndexOf("\n##", StringComparison.Ordinal);
        if (end >= 0) section = section[..end];
        var names = Regex.Matches(section, @"^\s*-\s*\*\*(.+?)\*\*", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Take(3).ToList();
        if (names.Count == 0) return Lang.T("Trae mejoras y arreglos.", "It brings improvements and fixes.");
        var and = Lang.T(" y ", " and ");
        var list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + and + names[^1];
        return Lang.T("Novedades: ", "New: ") + list + ".";
    }

    /// <summary>Only the single CleanDock.exe from GitHub replaces itself, and only where it may write.</summary>
    private static bool CanReplaceItself(string exe)
    {
        var folder = Path.GetDirectoryName(exe)!;
        if (File.Exists(Path.Combine(folder, "CleanDock.dll"))) return false; // a development build
        try
        {
            var probe = Path.Combine(folder, $".cleandock-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async void Install(Release release)
    {
        var exe = Environment.ProcessPath;
        if (release.ExeUrl is null || exe is null || !CanReplaceItself(exe))
        {
            OpenReleasesPage();
            return;
        }

        var folder = Path.GetDirectoryName(exe)!;
        var download = Path.Combine(folder, "CleanDock.update.exe");
        var old = Path.Combine(folder, "CleanDock.old.exe");
        try
        {
            await Task.Run(async () =>
            {
                using var http = NewClient(TimeSpan.FromMinutes(10));
                await using (var from = await http.GetStreamAsync(release.ExeUrl))
                await using (var to = File.Create(download))
                    await from.CopyToAsync(to);

                // The right file, whole: a Windows program of a sensible size, with the version it says.
                var bytes = new byte[2];
                await using (var check = File.OpenRead(download)) _ = await check.ReadAsync(bytes);
                var info = FileVersionInfo.GetVersionInfo(download);
                if (new FileInfo(download).Length < 20_000_000 || bytes[0] != 'M' || bytes[1] != 'Z'
                    || !(info.ProductVersion ?? "").StartsWith(release.Version.ToString(), StringComparison.Ordinal))
                    throw new InvalidDataException("The download isn't the expected CleanDock.exe.");
            });

            // Swap: the running .exe can be renamed, and the new one takes its name (and its place in Startup).
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(download, exe);
            }
            catch
            {
                File.Move(old, exe); // put it back as it was
                throw;
            }

            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add(AfterUpdateArgument);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(start);
            Application.Current.Shutdown(); // gives the taskbar and everything back, as on any quit
        }
        catch (Exception)
        {
            try { if (File.Exists(download)) File.Delete(download); } catch (Exception) { }
            ConfirmDialog.Ask(Lang.T("No se ha podido actualizar", "Couldn't update"),
                _ => Lang.T("Puedes descargar la versión nueva desde la web.", "You can download the new version from the website."),
                Lang.T("Abrir la web", "Open Website"), "\uE783", 0, OpenReleasesPage);
        }
    }

    private static void OpenReleasesPage()
    {
        try { Process.Start(new ProcessStartInfo(ReleasesPage) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    /// <summary>
    /// At start: after an update, waits for the old copy to quit (it holds the one-dock-at-a-time lock), then
    /// clears away its file. Every start also clears a copy left from an earlier update.
    /// </summary>
    public static void FinishUpdate(string[] args)
    {
        if (args.Length >= 2 && args[0] == AfterUpdateArgument && int.TryParse(args[1], out var pid))
        {
            try
            {
                using var previous = Process.GetProcessById(pid);
                previous.WaitForExit(20_000);
                Thread.Sleep(1500); // its watchdog gives the taskbar back first; this copy hides it again after
            }
            catch (Exception)
            {
                // Already gone.
            }
        }

        if (Environment.ProcessPath is not { } exe) return;
        var old = Path.Combine(Path.GetDirectoryName(exe)!, "CleanDock.old.exe");
        if (!File.Exists(old)) return;
        Task.Run(async () =>
        {
            for (var i = 0; i < 10; i++)
            {
                try
                {
                    File.Delete(old);
                    return;
                }
                catch (Exception)
                {
                    await Task.Delay(1000); // its watchdog may still be running from it for a moment
                }
            }
        });
    }
}
