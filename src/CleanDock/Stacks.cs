using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>A file or folder inside a stack.</summary>
internal sealed record StackFile(string Path, string Name, bool IsFolder, DateTime Added, DateTime Modified);

/// <summary>
/// Folders in the dock, like the Mac's stacks: what's in them (sorted), their icon (the folder's, or the newest
/// files piled up) and a watch on them, so the icon keeps up and hops when a download lands.
/// </summary>
internal static class Stacks
{
    /// <summary>Files still being downloaded or written: not shown, and they don't make the stack hop until they're done.</summary>
    private static readonly string[] Partial = [".crdownload", ".part", ".partial", ".opdownload", ".download", ".tmp", ".!ut"];

    private static bool IsPartial(string path) =>
        Partial.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder's name as File Explorer shows it ("Descargas" for Downloads in Spanish).</summary>
    public static string NameOf(string folder)
    {
        var name = Shell.GetDisplayName(folder);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        var plain = Path.GetFileName(folder.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(plain) ? folder : plain;
    }

    /// <summary>What's in the folder (hidden and half-downloaded files left out), in the stack's order.</summary>
    public static List<StackFile> Files(string folder, string sort)
    {
        var files = new List<StackFile>();
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (info is FileInfo && IsPartial(info.Name)) continue;
                var name = info is FileInfo && info.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(info.Name) : info.Name;
                // "Added": when it arrived in the folder. A downloaded or copied file is created there, so that's its creation time.
                files.Add(new StackFile(info.FullName, name, info is DirectoryInfo, info.CreationTime, info.LastWriteTime));
            }
        }
        catch (Exception)
        {
            // A folder that's gone or can't be read: an empty stack.
        }

        return sort switch
        {
            "name" => files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "modified" => files.OrderByDescending(f => f.Modified).ToList(),
            "kind" => files.OrderByDescending(f => f.IsFolder)
                .ThenBy(f => Path.GetExtension(f.Path), StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => files.OrderByDescending(f => f.Added).ToList(),
        };
    }

    // ---------------------------------------------------------------- Icons

    private static readonly Dictionary<string, ImageSource?> Piles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The stack's icon in the dock: the folder's own, or its first few files piled up, like the Mac.</summary>
    public static ImageSource? Icon(StackFolder stack)
    {
        var folder = stack.FullPath;
        var key = folder + "|" + stack.Display + "|" + stack.Sort;
        if (Piles.TryGetValue(key, out var cached)) return cached;

        ImageSource? icon = null;
        if (stack.Display == "stack")
        {
            var top = Files(folder, stack.Sort).Take(3).ToList();
            if (top.Count > 0) icon = Pile(top);
        }
        icon ??= Shell.GetIcon(folder);
        return Piles[key] = icon;
    }

    /// <summary>The first file in front, the next ones peeking out behind it, each turned a little.</summary>
    internal static ImageSource Pile(List<StackFile> top)
    {
        const int size = 256;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double[] angles = [0, -7, 6];
            double[] lifts = [0, 16, 30];
            for (var i = top.Count - 1; i >= 0; i--)
            {
                var side = size * (0.86 - 0.05 * i);
                // Only real previews: a PDF's "icon" is the browser that opens it, and the stack looked like that app.
                // Without one, a plain sheet with the file's extension (or a folder for a folder).
                var image = top[i].IsFolder ? Shell.GetIcon(top[i].Path) : Shell.GetIcon(top[i].Path, 256, previewOnly: true);
                if (image is null)
                {
                    dc.PushTransform(new RotateTransform(angles[i], size / 2.0, size - lifts[i] - 6 - side / 2));
                    Sheet(dc, top[i], new Rect((size - side * 0.78) / 2, size - side - lifts[i] - 6, side * 0.78, side));
                    dc.Pop();
                    continue;
                }
                var scale = Math.Min(side / image.PixelWidth, side / image.PixelHeight);
                var w = image.PixelWidth * scale;
                var h = image.PixelHeight * scale;
                var x = (size - w) / 2;
                var y = size - h - lifts[i] - 6;
                dc.PushTransform(new RotateTransform(angles[i], size / 2.0, y + h / 2));
                if (image.Format == PixelFormats.Bgr32)
                {
                    // A photo's preview: a white edge and a soft shadow, like a print on the pile.
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), null, new Rect(x - 3, y - 1, w + 6, h + 8), 6, 6);
                    dc.DrawRoundedRectangle(Brushes.White, null, new Rect(x - 5, y - 5, w + 10, h + 10), 5, 5);
                }
                dc.DrawImage(image, new Rect(x, y, w, h));
                dc.Pop();
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>A white page with a folded corner and the file's extension on it, like a document on the Mac's.</summary>
    private static void Sheet(DrawingContext dc, StackFile file, Rect r)
    {
        var fold = r.Width * 0.26;
        var page = new StreamGeometry();
        using (var g = page.Open())
        {
            g.BeginFigure(r.TopLeft, true, true);
            g.LineTo(new Point(r.Right - fold, r.Top), true, false);
            g.LineTo(new Point(r.Right, r.Top + fold), true, false);
            g.LineTo(r.BottomRight, true, false);
            g.LineTo(r.BottomLeft, true, false);
        }
        page.Freeze();
        dc.PushTransform(new TranslateTransform(0, 4));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), null, page); // its shadow
        dc.Pop();
        dc.DrawGeometry(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 2), page);

        var corner = new StreamGeometry();
        using (var g = corner.Open())
        {
            g.BeginFigure(new Point(r.Right - fold, r.Top), true, true);
            g.LineTo(new Point(r.Right - fold, r.Top + fold), true, false);
            g.LineTo(new Point(r.Right, r.Top + fold), true, false);
        }
        corner.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xDD, 0xDF, 0xE4)), null, corner);

        var ext = Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant();
        if (ext.Length is 0 or > 5) return;
        var text = new FormattedText(ext, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            r.Width * (ext.Length <= 3 ? 0.26 : 0.2), new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)), 1.0);
        dc.DrawText(text, new Point(r.Left + (r.Width - text.Width) / 2, r.Bottom - r.Height * 0.3 - text.Height / 2));
    }

    // Icons for the files in an open stack, made on a thread of their own so the stack opens at once.
    private static readonly BlockingCollection<(string Path, int Size, Action<ImageSource?> Done, Dispatcher Back)> Queue = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> FileIcons = new(StringComparer.OrdinalIgnoreCase);
    private static Thread? _worker;

    /// <summary>A file's icon (a picture's or document's preview where there is one), handed back on the UI thread.</summary>
    public static void LoadIcon(string path, int pixelSize, Action<ImageSource?> done)
    {
        var key = $"{path}|{pixelSize}|{SafeWriteTime(path).Ticks}";
        if (FileIcons.TryGetValue(key, out var cached))
        {
            done(cached);
            return;
        }

        if (_worker is null)
        {
            _worker = new Thread(() =>
            {
                foreach (var (p, s, d, back) in Queue.GetConsumingEnumerable())
                {
                    var k = $"{p}|{s}|{SafeWriteTime(p).Ticks}";
                    if (!FileIcons.TryGetValue(k, out var icon))
                    {
                        icon = Shell.GetIcon(p, s, preview: true) ?? Shell.GetIcon(p, s);
                        if (FileIcons.Count > 600) FileIcons.Clear(); // a cap on memory
                        FileIcons[k] = icon;
                    }
                    back.BeginInvoke(() => d(icon));
                }
            }) { IsBackground = true, Name = "Stack icons" };
            _worker.SetApartmentState(ApartmentState.STA);
            _worker.Start();
        }
        Queue.Add((path, pixelSize, done, Dispatcher.CurrentDispatcher));
    }

    private static DateTime SafeWriteTime(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception) { return default; }
    }

    // ---------------------------------------------------------------- Watching the folders

    /// <summary>A stack's folder changed (on the UI thread); <c>arrived</c>: a new file landed in it (a download that finished).</summary>
    public static event Action<string, bool>? Changed;

    private static readonly Dictionary<string, FileSystemWatcher> Watchers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DispatcherTimer Timer, bool Arrived)> Pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Watches exactly these folders (cheap to call often: only changes are acted on).</summary>
    public static void Watch(IEnumerable<string> folders)
    {
        var wanted = folders.Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in Watchers.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            Watchers[gone].Dispose();
            Watchers.Remove(gone);
        }

        var dispatcher = Dispatcher.CurrentDispatcher;
        foreach (var folder in wanted.Where(f => !Watchers.ContainsKey(f)))
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false,
                };
                watcher.Created += (_, e) => dispatcher.BeginInvoke(() => Touch(folder, !IsPartial(e.FullPath)));
                watcher.Deleted += (_, _) => dispatcher.BeginInvoke(() => Touch(folder, false));
                watcher.Changed += (_, _) => dispatcher.BeginInvoke(() => Touch(folder, false));
                // A browser renames "photo.jpg.crdownload" to "photo.jpg" when the download is done.
                watcher.Renamed += (_, e) => dispatcher.BeginInvoke(() => Touch(folder, IsPartial(e.OldFullPath) && !IsPartial(e.FullPath)));
                watcher.EnableRaisingEvents = true;
                Watchers[folder] = watcher;
            }
            catch (Exception)
            {
                // Not watchable (a network folder that's away): the stack still opens, its icon just doesn't keep up.
            }
        }
    }

    /// <summary>Changes come in bursts (a download writes many times): acted on once things settle.</summary>
    private static void Touch(string folder, bool arrived)
    {
        if (!Pending.TryGetValue(folder, out var pending))
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var hop = Pending[folder].Arrived;
                Pending.Remove(folder);
                foreach (var key in Piles.Keys.Where(k => k.StartsWith(folder + "|", StringComparison.OrdinalIgnoreCase)).ToList()) Piles.Remove(key);
                Changed?.Invoke(folder, hop);
            };
            pending = (timer, false);
        }
        Pending[folder] = (pending.Timer, pending.Arrived || arrived);
        pending.Timer.Stop();
        pending.Timer.Start();
    }

    /// <summary>Forgets the piled-up icons (after a change of order or of look).</summary>
    public static void ForgetIcons() => Piles.Clear();
}
