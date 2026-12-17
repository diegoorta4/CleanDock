using Microsoft.Win32;

namespace CleanDock;

/// <summary>Opening CleanDock when Windows starts: an entry in the user's own startup list (no admin rights).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CleanDock";

    private static string? Exe => Environment.ProcessPath;

    public static bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool on)
    {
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

    /// <summary>If CleanDock was moved since the option was turned on, the entry follows it to where it is now.</summary>
    public static void FollowMove()
    {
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
}
