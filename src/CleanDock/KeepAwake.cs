using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// Keeps the PC and its screen awake (no sleep, no screen off) for a while or until turned off, like a coffee
/// for the computer. Lasts only while CleanDock runs; Windows goes back to its own power settings after.
/// </summary>
internal static class KeepAwake
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(15) };
    private static bool _hooked;

    public static bool IsOn { get; private set; }

    /// <summary>When it turns itself off; null while on with no end.</summary>
    public static DateTime? Until { get; private set; }

    /// <summary>The length picked (60, 120), or null for no end.</summary>
    public static int? Minutes { get; private set; }

    public static event Action? Changed;

    /// <summary>Turns it on, for some minutes or (null) until turned off.</summary>
    public static void Start(int? minutes)
    {
        if (!_hooked)
        {
            _hooked = true;
            Timer.Tick += (_, _) => { if (Until is { } end && DateTime.Now >= end) Stop(); };
        }
        IsOn = true;
        Minutes = minutes;
        Until = minutes is { } m ? DateTime.Now.AddMinutes(m) : null;
        // Called on the UI thread, which lives as long as CleanDock: the request lasts until it's cleared.
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        if (Until is null) Timer.Stop(); else Timer.Start();
        Changed?.Invoke();
    }

    public static void Stop()
    {
        Timer.Stop();
        if (!IsOn) return;
        IsOn = false;
        Until = null;
        Minutes = null;
        SetThreadExecutionState(ES_CONTINUOUS);
        Changed?.Invoke();
    }

    /// <summary>"Off", "Until 15:30" or "Until turned off".</summary>
    public static string Describe() =>
        !IsOn ? Lang.T("Desactivado", "Off")
        : Until is { } end ? Lang.T("Hasta las ", "Until ") + end.ToString("t", Lang.Culture)
        : Lang.T("Hasta que lo apagues", "Until turned off");

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
