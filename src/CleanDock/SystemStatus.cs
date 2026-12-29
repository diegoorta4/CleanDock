using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanDock;

/// <summary>Battery, network and volume, read straight from Windows for the menu bar.</summary>
internal static class SystemStatus
{
    // ---------------------------------------------------------------- Battery

    /// <summary>Battery charge (0–100) and whether it's plugged in, or null on a PC without a battery.</summary>
    public static (int Percent, bool Charging)? Battery()
    {
        if (!GetSystemPowerStatus(out var status)) return null;
        if ((status.BatteryFlag & 128) != 0 || status.BatteryFlag == 255 || status.BatteryLifePercent > 100) return null;
        return (status.BatteryLifePercent, status.ACLineStatus == 1);
    }

    // ---------------------------------------------------------------- Network

    internal enum NetworkKind { None, Wifi, Ethernet }

    /// <summary>How the PC is connected; for Wi-Fi, also the signal (0–100) and the network name.</summary>
    public static (NetworkKind Kind, int Signal, string? Name) Network()
    {
        var wifi = WifiConnection();
        if (wifi is { } w) return (NetworkKind.Wifi, w.Signal, w.Ssid);

        try
        {
            var wired = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                && n.GetIPProperties().GatewayAddresses.Count > 0);
            if (wired) return (NetworkKind.Ethernet, 100, null);
        }
        catch (NetworkInformationException) { }

        return (NetworkKind.None, 0, null);
    }

    private static IntPtr _wlan;

    private static (int Signal, string Ssid)? WifiConnection()
    {
        if (_wlan == IntPtr.Zero && WlanOpenHandle(2, IntPtr.Zero, out _, out _wlan) != 0) return null;
        if (WlanEnumInterfaces(_wlan, IntPtr.Zero, out var list) != 0) return null;
        try
        {
            var count = Marshal.ReadInt32(list);
            for (var i = 0; i < count; i++)
            {
                // WLAN_INTERFACE_INFO: GUID (16) + description (256 WCHARs) + state (4), after an 8-byte header.
                var item = list + 8 + i * 532;
                var state = Marshal.ReadInt32(item + 16 + 512);
                if (state != 1) continue; // wlan_interface_state_connected

                var guid = Marshal.PtrToStructure<Guid>(item);
                if (WlanQueryInterface(_wlan, ref guid, 7, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0) continue;
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: state (4), mode (4), profile name (512), then the association:
                    // SSID length (4) + SSID (32), BSS type (4), BSSID (6 + 2 padding), PHY type (4), PHY index (4),
                    // signal quality (4).
                    var ssidLength = Math.Min(32, Marshal.ReadInt32(data + 520));
                    var ssid = new byte[ssidLength];
                    Marshal.Copy(data + 524, ssid, 0, ssidLength);
                    var signal = Marshal.ReadInt32(data + 576);
                    return (Math.Clamp(signal, 0, 100), Encoding.UTF8.GetString(ssid));
                }
                finally
                {
                    WlanFreeMemory(data);
                }
            }
        }
        finally
        {
            WlanFreeMemory(list);
        }
        return null;
    }

    // ---------------------------------------------------------------- Volume

    private static IAudioEndpointVolume? _endpoint;
    private static DateTime _endpointTime;

    /// <summary>The speakers' volume (0–1) and whether they're muted, or null without an audio device.</summary>
    public static (float Level, bool Muted)? Volume()
    {
        var endpoint = Endpoint();
        if (endpoint is null) return null;
        try
        {
            endpoint.GetMasterVolumeLevelScalar(out var level);
            endpoint.GetMute(out var muted);
            return (level, muted);
        }
        catch (COMException)
        {
            _endpoint = null;
            return null;
        }
    }

    /// <summary>Changes the volume by <paramref name="delta"/> (−1 to 1); unmutes when turned up.</summary>
    public static void ChangeVolume(float delta)
    {
        var endpoint = Endpoint();
        if (endpoint is null) return;
        try
        {
            var context = Guid.Empty;
            endpoint.GetMasterVolumeLevelScalar(out var level);
            endpoint.SetMasterVolumeLevelScalar(Math.Clamp(level + delta, 0, 1), ref context);
            if (delta > 0) endpoint.SetMute(false, ref context);
        }
        catch (COMException)
        {
            _endpoint = null;
        }
    }

    /// <summary>Sets the volume (0–1); turning it up from silence unmutes.</summary>
    public static void SetVolume(float level)
    {
        var endpoint = Endpoint();
        if (endpoint is null) return;
        try
        {
            var context = Guid.Empty;
            endpoint.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref context);
            endpoint.SetMute(level <= 0.005f, ref context);
        }
        catch (COMException)
        {
            _endpoint = null;
        }
    }

    public static void ToggleMute()
    {
        var endpoint = Endpoint();
        if (endpoint is null) return;
        try
        {
            var context = Guid.Empty;
            endpoint.GetMute(out var muted);
            endpoint.SetMute(!muted, ref context);
        }
        catch (COMException)
        {
            _endpoint = null;
        }
    }

    /// <summary>The default speakers, looked up again every few seconds in case the user switched device.</summary>
    private static IAudioEndpointVolume? Endpoint()
    {
        if (_endpoint is not null && DateTime.Now - _endpointTime < TimeSpan.FromSeconds(5)) return _endpoint;
        try
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) != 0) return _endpoint = null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var volume);
            _endpointTime = DateTime.Now;
            return _endpoint = (IAudioEndpointVolume)volume;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return _endpoint = null;
        }
    }

    // ---------------------------------------------------------------- Win32 and COM

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr handle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out int dataSize, out IntPtr data, IntPtr opcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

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

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float levelDb);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
