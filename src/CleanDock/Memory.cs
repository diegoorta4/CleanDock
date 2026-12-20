using System.Runtime;
using System.Windows;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// Gives memory back to Windows after the big windows close (Launchpad, Settings, Mission Control, the widget
/// gallery...): what they used is collected and handed back, instead of staying reserved until it's needed again.
/// </summary>
internal static class Memory
{
    private static DispatcherTimer? _soon;

    public static void Watch()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.UnloadedEvent, new RoutedEventHandler((_, _) => TrimSoon()));
        TrimSoon(TimeSpan.FromSeconds(20)); // once the start-up work (icons, the app list) is done
    }

    /// <summary>A few seconds after the last window closed (so a burst of menus counts once).</summary>
    public static void TrimSoon(TimeSpan? after = null)
    {
        _soon ??= new DispatcherTimer(DispatcherPriority.ApplicationIdle);
        _soon.Stop();
        _soon.Interval = after ?? TimeSpan.FromSeconds(4);
        _soon.Tick -= Trim;
        _soon.Tick += Trim;
        _soon.Start();
    }

    private static void Trim(object? sender, EventArgs e)
    {
        _soon?.Stop();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
