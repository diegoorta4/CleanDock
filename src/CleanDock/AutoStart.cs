using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// Opens CleanDock when Windows starts. The plain .exe uses the user's Run key;
/// the Store package uses its startup task, which Windows also lists in Settings › Apps › Startup.
/// </summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CleanDock";

    private static string? Exe => Environment.ProcessPath;

    public static bool IsOn
    {
        get
        {
#if STORE
            if (StorePackage.IsPackaged) return StartupTaskIsOn();
#endif
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool on)
    {
#if STORE
        if (StorePackage.IsPackaged)
        {
            SetStartupTask(on);
            return;
        }
#endif
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on && Exe is { } exe) key.SetValue(ValueName, $"\"{exe}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // A locked-down PC: the switch simply stays as it was.
        }
    }

    /// <summary>Opens this copy at startup from now on (an update that had to go to another folder).</summary>
    public static void SetTo(string exe)
    {
        if (StorePackage.IsPackaged) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(ValueName, $"\"{exe}\"");
        }
        catch
        {
            // A locked-down PC: it keeps opening the copy it had.
        }
    }

    /// <summary>If CleanDock was moved since the option was turned on, the entry follows it to where it is now.</summary>
    public static void FollowMove()
    {
        if (StorePackage.IsPackaged) return; // The package's startup task always knows where it is.
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is not string command || Exe is not { } exe) return;
            var path = command.Trim().Trim('"');
            if (!System.IO.File.Exists(path)) key.SetValue(ValueName, $"\"{exe}\"");
        }
        catch
        {
        }
    }

#if STORE
    /// <summary>The same id as the startup task in store/AppxManifest.xml.</summary>
    private const string TaskId = "CleanDockStartup";

    private static Windows.ApplicationModel.StartupTask? StartupTask()
    {
        try
        {
            return Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool StartupTaskIsOn() =>
        StartupTask()?.State is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;

    private static void SetStartupTask(bool on)
    {
        try
        {
            var task = StartupTask();
            if (task is null) return;
            // If the user turned it off in Windows' Settings, only they can turn it back on there; the switch then stays off.
            if (on) task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
            else task.Disable();
        }
        catch (Exception)
        {
        }
    }
#endif
}
