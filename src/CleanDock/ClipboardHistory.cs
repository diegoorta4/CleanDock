using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>One thing that was copied: text, a picture (kept as PNG) or some files.</summary>
internal sealed class ClipboardEntry
{
    public required DateTime When { get; set; }
    public string? Text { get; init; }
    public byte[]? Png { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public string[]? Files { get; init; }

    private ImageSource? _thumb;

    /// <summary>A small picture for the list (decoded once, only when shown).</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumb is not null || Png is null) return _thumb;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = new MemoryStream(Png);
                image.DecodePixelHeight = 48;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                _thumb = image;
            }
            catch (Exception) { }
            return _thumb;
        }
    }

    public bool SameAs(ClipboardEntry other) =>
        Text is not null ? Text == other.Text
        : Files is not null ? other.Files is not null && Files.SequenceEqual(other.Files, StringComparer.OrdinalIgnoreCase)
        : Png is not null && other.Png is not null && Png.AsSpan().SequenceEqual(other.Png);
}

/// <summary>
/// What was copied lately, for Spotlight's clipboard (Ctrl+4 in it), like macOS Tahoe's. Kept only in memory,
/// never on disk, for the time picked in Settings (30 minutes, 8 hours or 7 days while CleanDock runs).
/// Anything an app marks as private (password managers do) is left out.
/// </summary>
internal static class ClipboardHistory
{
    private const int MaxEntries = 100;
    private const int MaxPictures = 10;
    private const int MaxTextLength = 200_000;
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    private static readonly List<ClipboardEntry> Items = [];
    private static readonly DispatcherTimer Prune = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMinutes(1) };
    private static HwndSource? _listener;
    private static TimeSpan _keep;

    public static bool IsOn => _listener is not null;

    /// <summary>The entries, newest first, with the old ones gone.</summary>
    public static IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            DropOld();
            return Items.ToList();
        }
    }

    /// <summary>"off", "30m", "8h" or "7d".</summary>
    public static void Apply(string setting)
    {
        _keep = setting switch
        {
            "30m" => TimeSpan.FromMinutes(30),
            "8h" => TimeSpan.FromHours(8),
            "7d" => TimeSpan.FromDays(7),
            _ => TimeSpan.Zero,
        };
        if (_keep == TimeSpan.Zero)
        {
            Stop();
            return;
        }
        DropOld();
        if (_listener is not null) return;
        var parameters = new HwndSourceParameters("CleanDock clipboard") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }; // HWND_MESSAGE: no window to see
        _listener = new HwndSource(parameters);
        _listener.AddHook(Hook);
        AddClipboardFormatListener(_listener.Handle);
        Prune.Tick -= OnPrune;
        Prune.Tick += OnPrune;
        Prune.Start();
    }

    private static void OnPrune(object? sender, EventArgs e) => DropOld();

    private static void Stop()
    {
        Prune.Stop();
        Items.Clear();
        if (_listener is null) return;
        RemoveClipboardFormatListener(_listener.Handle);
        _listener.Dispose();
        _listener = null;
    }

    public static void Remove(ClipboardEntry entry) => Items.Remove(entry);

    public static void Clear() => Items.Clear();

    /// <summary>Puts an entry back on the clipboard (it then moves to the top of the list).</summary>
    public static bool Copy(ClipboardEntry entry)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (entry.Text is { } text) Clipboard.SetText(text);
                else if (entry.Files is { } files)
                {
                    var list = new StringCollection();
                    list.AddRange(files);
                    Clipboard.SetFileDropList(list);
                }
                else if (entry.Png is { } png)
                {
                    var decoder = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    Clipboard.SetImage(decoder.Frames[0]);
                }
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(40); // another app has the clipboard open for a moment
            }
            catch (Exception)
            {
                return false;
            }
        }
        return false;
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => Read(0));
        return IntPtr.Zero;
    }

    private static void Read(int attempt)
    {
        if (_listener is null) return;
        ClipboardEntry? entry;
        try
        {
            if (IsPrivate()) return;
            entry = Take();
        }
        catch (COMException)
        {
            // The app that copied still has the clipboard open: try again in a moment.
            if (attempt < 4)
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
                timer.Tick += (_, _) => { timer.Stop(); Read(attempt + 1); };
                timer.Start();
            }
            return;
        }
        catch (Exception)
        {
            return;
        }
        if (entry is null) return;
        var same = Items.FindIndex(e => e.SameAs(entry));
        if (same >= 0)
        {
            // Copied again (or put back from the list): to the top, with the new time.
            var old = Items[same];
            Items.RemoveAt(same);
            old.When = entry.When;
            Items.Insert(0, old);
            return;
        }
        Items.Insert(0, entry);
        if (entry.Png is not null)
        {
            var pictures = Items.Where(e => e.Png is not null).Skip(MaxPictures).ToList();
            foreach (var p in pictures) Items.Remove(p);
        }
        if (Items.Count > MaxEntries) Items.RemoveRange(MaxEntries, Items.Count - MaxEntries);
    }

    private static ClipboardEntry? Take()
    {
        var now = DateTime.Now;
        if (Clipboard.ContainsFileDropList())
        {
            var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
            return files.Length == 0 ? null : new ClipboardEntry { When = now, Files = files };
        }
        if (Clipboard.ContainsText())
        {
            var text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength) return null;
            return new ClipboardEntry { When = now, Text = text };
        }
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
        {
            // Pictures are kept as PNG: a screenshot is a few hundred KB instead of tens of MB.
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return new ClipboardEntry { When = now, Png = stream.ToArray(), PixelWidth = image.PixelWidth, PixelHeight = image.PixelHeight };
        }
        return null;
    }

    /// <summary>
    /// Apps mark what shouldn't be kept: password managers, and Windows' own rules for clipboard history.
    /// </summary>
    private static bool IsPrivate()
    {
        if (Has("ExcludeClipboardContentFromMonitorProcessing") || Has("Clipboard Viewer Ignore")) return true;
        if (Has("CanIncludeInClipboardHistory"))
        {
            try
            {
                if (Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream stream && stream.Length >= 4)
                {
                    var bytes = new byte[4];
                    stream.ReadExactly(bytes);
                    return BitConverter.ToInt32(bytes) == 0;
                }
            }
            catch (Exception) { }
            return true; // can't tell: better left out
        }
        return false;

        static bool Has(string format) => IsClipboardFormatAvailable(RegisterClipboardFormat(format));
    }

    private static void DropOld()
    {
        if (_keep == TimeSpan.Zero) return;
        var limit = DateTime.Now - _keep;
        Items.RemoveAll(e => e.When < limit);
    }

    /// <summary>"Now", "5 min ago", "2 h ago", "yesterday", or the date.</summary>
    public static string Ago(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return Lang.T("Ahora", "Now");
        if (span.TotalHours < 1) return Lang.T($"Hace {(int)span.TotalMinutes} min", $"{(int)span.TotalMinutes} min ago");
        if (span.TotalDays < 1) return Lang.T($"Hace {(int)span.TotalHours} h", $"{(int)span.TotalHours} h ago");
        if (span.TotalDays < 2) return Lang.T("Ayer", "Yesterday");
        return when.ToString("d", Lang.Culture);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
}
