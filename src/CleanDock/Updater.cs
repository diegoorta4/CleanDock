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
/// a glass notice says what's new, with "Update" and "Later". Update does it all by itself, with a progress bar
/// and never a web page: it downloads the new CleanDock.exe next to this one, checks it, swaps the files (a
/// running .exe can be renamed, not overwritten) and starts the new copy, which waits for this one to quit.
/// Where this folder can't be written (Program Files), the new copy goes to the user's own programs folder and
/// "Open when Windows starts" follows it. Not in the Store version, which the Store keeps up to date, nor in a
/// development build (its .exe isn't the single file published on GitHub).
/// </summary>
internal static class Updater
{
    private const string LatestRelease = "https://api.github.com/repos/diegoorta4/CleanDock/releases/latest";
    public const string AfterUpdateArgument = "--after-update";

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal);
    private static Func<DockConfig>? _config;
    private static bool _busy;

    /// <summary>Not in the Store version (the Store updates it), nor in a development build.</summary>
    public static bool Available => !StorePackage.IsPackaged && !IsDevelopmentBuild;

    private static bool IsDevelopmentBuild =>
        Environment.ProcessPath is not { } exe || File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "CleanDock.dll"));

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
            if (release is null || release.ExeUrl is null)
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

    /// <summary>Whether CleanDock may write in its own folder (not in Program Files without being an administrator).</summary>
    private static bool CanWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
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

    /// <summary>The user's own programs folder, always theirs to write: where the update goes when its folder isn't.</summary>
    private static string OwnProgramsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CleanDock");

    private static async void Install(Release release)
    {
        if (release.ExeUrl is null || Environment.ProcessPath is not { } exe) return;

        var folder = Path.GetDirectoryName(exe)!;
        var target = exe;
        if (!CanWrite(folder))
        {
            folder = OwnProgramsFolder;
            target = Path.Combine(folder, "CleanDock.exe");
            if (!CanWrite(folder))
            {
                Failed(release);
                return;
            }
        }
        var download = Path.Combine(folder, "CleanDock.update.exe");
        var old = Path.Combine(folder, "CleanDock.old.exe");

        var dialog = ConfirmDialog.Progress(
            Lang.T($"Actualizando a CleanDock {release.Version}", $"Updating to CleanDock {release.Version}"),
            Lang.T("Descargando…", "Downloading…"), "\uE896");
        var progress = new Progress<double>(f => dialog.Report(f,
            Lang.T($"Descargando… {f * 100:0} %", $"Downloading… {f * 100:0}%")));
        try
        {
            // Up to three tries: a dropped connection shouldn't send anyone looking for the file by hand.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await Task.Run(() => Download(release, download, progress));
                    break;
                }
                catch (Exception) when (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
                }
            }
            dialog.Report(1, Lang.T("Instalando…", "Installing…"));

            // Swap: the running .exe can be renamed, and the new one takes its name (and its place in Startup).
            if (File.Exists(old)) File.Delete(old);
            if (File.Exists(target)) File.Move(target, old);
            try
            {
                File.Move(download, target);
            }
            catch
            {
                if (File.Exists(old)) File.Move(old, target); // put it back as it was
                throw;
            }
            if (target != exe && AutoStart.IsOn) AutoStart.SetTo(target); // it opens the new copy from now on

            var start = new ProcessStartInfo(target) { UseShellExecute = false };
            start.ArgumentList.Add(AfterUpdateArgument);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(start);
            dialog.Report(1, Lang.T("Abriendo la versión nueva…", "Opening the new version…"));
            Application.Current.Shutdown(); // gives the taskbar and everything back, as on any quit
        }
        catch (Exception)
        {
            try { if (File.Exists(download)) File.Delete(download); } catch (Exception) { }
            dialog.Finish();
            Failed(release);
        }
    }

    /// <summary>Downloads the release's .exe and checks it's the whole, right file.</summary>
    private static async Task Download(Release release, string download, IProgress<double> progress)
    {
        using var http = NewClient(TimeSpan.FromMinutes(10));
        using (var response = await http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var from = await response.Content.ReadAsStreamAsync();
            await using var to = File.Create(download);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            var lastReport = 0.0;
            while ((read = await from.ReadAsync(buffer)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (total > 0 && (double)done / total - lastReport >= 0.01)
                {
                    lastReport = (double)done / total;
                    progress.Report(lastReport);
                }
            }
            if (total > 0 && done != total) throw new IOException("The download was cut short.");
        }

        // The right file, whole: a Windows program of a sensible size, with the version it says.
        var bytes = new byte[2];
        await using (var check = File.OpenRead(download)) _ = await check.ReadAsync(bytes);
        var info = FileVersionInfo.GetVersionInfo(download);
        if (new FileInfo(download).Length < 20_000_000 || bytes[0] != 'M' || bytes[1] != 'Z'
            || !(info.ProductVersion ?? "").StartsWith(release.Version.ToString(), StringComparison.Ordinal))
            throw new InvalidDataException("The download isn't the expected CleanDock.exe.");
    }

    /// <summary>It couldn't: try again now, or it asks again tomorrow. Never a web page to go and download from.</summary>
    private static void Failed(Release release) =>
        ConfirmDialog.Ask(Lang.T("No se ha podido actualizar", "Couldn't update"),
            _ => Lang.T("Mira la conexión a internet y vuelve a intentarlo. Si no, CleanDock lo intentará otra vez mañana.",
                "Check the internet connection and try again. Otherwise CleanDock will try again tomorrow."),
            Lang.T("Reintentar", "Try Again"), "\uE783", 0, () => Install(release), cancel: Lang.T("Más tarde", "Later"));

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
