using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanDock;

/// <summary>An app that has sound open on the default speakers: its exe, its name and its own volume.</summary>
internal sealed record AppSound(string ExePath, string Name, float Level, bool Muted, bool Playing);

/// <summary>
/// The volume of each app, like Windows' volume mixer (Core Audio audio sessions on the default speakers).
/// An app with several sessions (browsers open one per tab or process) counts once; changing its volume
/// changes all of them.
/// </summary>
internal static class AppVolume
{
    /// <summary>The apps with sound open, playing first, then by name. Empty without speakers or on error.</summary>
    public static List<AppSound> List()
    {
        var apps = new Dictionary<string, AppSound>(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, volume, playing) in Sessions())
        {
            try
            {
                volume.GetMasterVolume(out var level);
                volume.GetMute(out var muted);
                if (apps.TryGetValue(exe, out var known))
                    apps[exe] = known with { Level = Math.Max(known.Level, level), Muted = known.Muted && muted, Playing = known.Playing || playing };
                else
                    apps[exe] = new AppSound(exe, NameOf(exe), level, muted, playing);
            }
            catch (COMException)
            {
            }
        }
        return [.. apps.Values.OrderByDescending(a => a.Playing).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The volume of one app (0–1) and whether it's muted, or null if it has no sound open.</summary>
    public static AppSound? Of(IEnumerable<string> exePaths)
    {
        var wanted = new HashSet<string>(exePaths.Where(p => !string.IsNullOrEmpty(p)), StringComparer.OrdinalIgnoreCase);
        return wanted.Count == 0 ? null : List().FirstOrDefault(a => wanted.Contains(a.ExePath));
    }

    /// <summary>Sets an app's volume (0–1) in all its sessions; all the way down mutes it, up again unmutes.</summary>
    public static void Set(string exePath, float level)
    {
        level = Math.Clamp(level, 0, 1);
        var context = Guid.Empty;
        foreach (var (exe, volume, _) in Sessions())
        {
            if (!exe.Equals(exePath, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                volume.SetMasterVolume(level, ref context);
                volume.SetMute(level <= 0.005f, ref context);
            }
            catch (COMException)
            {
            }
        }
    }

    /// <summary>Every live session on the default speakers, with the exe of its process (not CleanDock's or the system sounds).</summary>
    private static IEnumerable<(string Exe, ISimpleAudioVolume Volume, bool Playing)> Sessions()
    {
        var found = new List<(string, ISimpleAudioVolume, bool)>();
        try
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) != 0) return found;
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var managerObject);
            var manager = (IAudioSessionManager2)managerObject;
            if (manager.GetSessionEnumerator(out var sessions) != 0) return found;
            sessions.GetCount(out var count);
            var own = Environment.ProcessId;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    if (sessions.GetSession(i, out var control) != 0) continue;
                    if (control is not IAudioSessionControl2 control2 || control is not ISimpleAudioVolume volume) continue;
                    if (control2.IsSystemSoundsSession() == 0) continue; // S_OK means it is
                    control2.GetState(out var state);
                    if (state == 2 /* expired */) continue;
                    control2.GetProcessId(out var pid);
                    if (pid == 0 || pid == own) continue;
                    var exe = ExeOf(pid);
                    if (exe is null) continue;
                    found.Add((exe, volume, state == 1 /* active */));
                }
                catch (COMException)
                {
                }
            }
        }
        catch (COMException)
        {
        }
        catch (InvalidCastException)
        {
        }
        return found;
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The app's name as it describes itself ("Google Chrome", "Spotify"), or the exe's name.</summary>
    private static string NameOf(string exe)
    {
        if (Names.TryGetValue(exe, out var name)) return name;
        try
        {
            var description = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim();
            name = string.IsNullOrEmpty(description) || description.Length > 40 ? Path.GetFileNameWithoutExtension(exe) : description;
        }
        catch (Exception)
        {
            name = Path.GetFileNameWithoutExtension(exe);
        }
        return Names[exe] = name;
    }

    private static string? ExeOf(uint pid)
    {
        var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // ---------------------------------------------------------------- Win32 and COM

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        void GetState(out int state);
        void GetDisplayName(out IntPtr name);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        void GetIconPath(out IntPtr path);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        void GetGroupingParam(out Guid grouping);
        void SetGroupingParam(ref Guid grouping, ref Guid context);
        void RegisterAudioSessionNotification(IntPtr notify);
        void UnregisterAudioSessionNotification(IntPtr notify);
        // IAudioSessionControl2
        void GetSessionIdentifier(out IntPtr id);
        void GetSessionInstanceIdentifier(out IntPtr id);
        void GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        void SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

/// <summary>The row of one app in a menu: its icon, its name and a slider for its volume.</summary>
internal static class AppVolumeRow
{
    private static readonly Dictionary<string, System.Windows.Media.ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    public static System.Windows.FrameworkElement Build(AppSound app, double sliderWidth, bool showName = true)
    {
        var text = Theme.Brush(Theme.TextColor);
        var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 2, 0, 2) };

        if (!Icons.TryGetValue(app.ExePath, out var icon)) Icons[app.ExePath] = icon = Shell.GetIcon(app.ExePath, 64);
        row.Children.Add(new System.Windows.Controls.Image
        {
            Source = icon,
            Width = 22,
            Height = 22,
            Margin = new System.Windows.Thickness(0, 0, 8, 0),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        });
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(row.Children[0], System.Windows.Media.BitmapScalingMode.HighQuality);

        var column = new System.Windows.Controls.StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center };
        if (showName)
        {
            column.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = app.Name,
                Foreground = text,
                Opacity = app.Playing ? 0.85 : 0.55,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                TextTrimming = System.Windows.TextTrimming.CharacterEllipsis,
                MaxWidth = sliderWidth,
                Margin = new System.Windows.Thickness(9, 0, 0, -2),
            });
        }
        var slider = new VolumeSlider(app.Muted ? 0 : app.Level, sliderWidth);
        slider.ValueChanged += value => AppVolume.Set(app.ExePath, (float)value);
        column.Children.Add(slider);
        row.Children.Add(column);
        return row;
    }
}
