using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace CleanDock;

/// <summary>A drive that can be ejected: a USB stick, a memory card or a disk plugged in by USB.</summary>
internal sealed record ExternalDrive(string Root, string Label, long Size, long Free)
{
    /// <summary>"USB DISK (E:)", as File Explorer names it.</summary>
    public string Name => $"{(string.IsNullOrWhiteSpace(Label) ? DefaultLabel : Label)} ({Root.TrimEnd('\\')})";

    private static string DefaultLabel => Lang.T("Unidad USB", "USB Drive");
}

/// <summary>
/// Watches for drives that can be ejected and ejects them the way File Explorer does ("Eject" on the drive),
/// so Windows itself makes sure nothing is still writing, and says so if a file is still open.
/// </summary>
internal static class ExternalDrives
{
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
    private static readonly Dictionary<string, bool> UsbByVolume = new(StringComparer.OrdinalIgnoreCase);
    private static bool _scanning;

    /// <summary>The drives plugged in now (on the UI thread).</summary>
    public static IReadOnlyList<ExternalDrive> Current { get; private set; } = [];

    /// <summary>A drive was plugged in or removed.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (Timer.IsEnabled) return;
        Timer.Tick += (_, _) => Scan();
        Timer.Start();
        Scan();
    }

    /// <summary>Looks again now (after an eject, so the button goes away at once).</summary>
    public static void Scan()
    {
        if (_scanning) return;
        _scanning = true;
        // Off the UI thread: a slow card reader or a sleeping disk can take a moment to answer.
        Task.Run(Find).ContinueWith(t =>
        {
            _scanning = false;
            var found = t.IsCompletedSuccessfully ? t.Result : [];
            var same = found.Select(d => (d.Root, d.Label, d.Size)).SequenceEqual(Current.Select(d => (d.Root, d.Label, d.Size)));
            Current = found; // the free space may change while copying: kept up to date, without telling anyone
            if (!same) Changed?.Invoke();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static List<ExternalDrive> Find()
    {
        var list = new List<ExternalDrive>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                if (!drive.IsReady) continue; // an empty card reader
                if (drive.DriveType == DriveType.Fixed && !IsUsb(drive.Name)) continue; // the PC's own disks
                if (string.Equals(drive.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new ExternalDrive(drive.Name, drive.VolumeLabel, drive.TotalSize, drive.AvailableFreeSpace));
            }
            catch (Exception) { } // removed while looking
        }
        return list;
    }

    /// <summary>Whether a fixed drive is a disk on USB (an external disk), asked once per drive letter and volume.</summary>
    private static bool IsUsb(string root)
    {
        var key = root + VolumeSerial(root);
        lock (UsbByVolume)
            if (UsbByVolume.TryGetValue(key, out var known)) return known;
        var usb = BusType(root) == BusTypeUsb;
        lock (UsbByVolume) UsbByVolume[key] = usb;
        return usb;
    }

    private static uint VolumeSerial(string root) =>
        GetVolumeInformation(root, null, 0, out var serial, out _, out _, null, 0) ? serial : 0;

    private static int BusType(string root)
    {
        using var handle = CreateFile(@"\\.\" + root.TrimEnd('\\'), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return -1;
        var query = new byte[12]; // STORAGE_PROPERTY_QUERY: StorageDeviceProperty, PropertyStandardQuery
        var buffer = new byte[1024];
        if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buffer, buffer.Length, out var got, IntPtr.Zero) || got < 32) return -1;
        return BitConverter.ToInt32(buffer, 28); // STORAGE_DEVICE_DESCRIPTOR.BusType
    }

    /// <summary>
    /// Ejects it as File Explorer's "Eject" does. If a file on it is still open, Windows says so in its own
    /// message and the drive stays.
    /// </summary>
    public static void Eject(ExternalDrive drive)
    {
        var thread = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type is null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic computer = shell.NameSpace(17); // "This PC"
                dynamic? item = computer?.ParseName(drive.Root);
                item?.InvokeVerb("Eject");
            }
            catch (Exception) { }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // The button goes as soon as Windows lets the drive go.
        var app = Application.Current;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 8; i++)
            {
                await Task.Delay(750);
                app?.Dispatcher.BeginInvoke(Scan);
            }
        });
    }

    /// <summary>"14,2 GB libres de 32 GB".</summary>
    public static string Space(ExternalDrive drive) =>
        Lang.T($"{Size(drive.Free)} libres de {Size(drive.Size)}", $"{Size(drive.Free)} free of {Size(drive.Size)}");

    private static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; }
        return (value >= 100 || unit == 0 ? value.ToString("0", Lang.Culture) : value.ToString("0.#", Lang.Culture)) + " " + units[unit];
    }

    private const int BusTypeUsb = 7;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, int inSize, byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformation(string root, char[]? name, int nameSize, out uint serial, out uint maxComponent, out uint flags, char[]? fileSystem, int fileSystemSize);
}
