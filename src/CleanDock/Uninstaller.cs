using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CleanDock;

/// <summary>
/// Uninstalls an app from the Launchpad.
/// Store apps are removed directly (like Windows' own "Uninstall"). Classic programs are looked up in
/// Windows' list of installed programs (the same one Settings › Apps uses) and their own uninstaller runs.
/// </summary>
internal static class Uninstaller
{
    public enum Kind { Store, Program, Unknown }

    /// <summary>What uninstalling this app would do.</summary>
    public static (Kind Kind, string? Command) Find(LaunchApp app)
    {
        if (PackageFamily(app.Id) is not null) return (Kind.Store, null);
        var command = FindProgram(app);
        return command is null ? (Kind.Unknown, null) : (Kind.Program, command);
    }

    /// <summary>Removes a Store app; returns an error message, or null if it went well. Slow: run it off the UI thread.</summary>
    public static string? RemoveStoreApp(LaunchApp app)
    {
        var family = PackageFamily(app.Id);
        if (family is null) return Lang.T("No es una app de la Store.", "It isn't a Store app.");
        // Windows PowerShell's Get-AppxPackage can't search by family name: filter the list instead.
        // Errors come back in UTF-8, so accents read right.
        var script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; "
                   + $"$p = Get-AppxPackage | Where-Object {{ $_.PackageFamilyName -eq '{family.Replace("'", "''")}' }}; "
                   + "if (-not $p) { throw '" + Lang.T("No está instalada para este usuario.", "It isn't installed for this user.").Replace("'", "''") + "' }; $p | Remove-AppxPackage";
        var info = new ProcessStartInfo("powershell.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add(script);
        try
        {
            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? null : FirstLine(error) ?? Lang.T("Windows no ha dejado desinstalarla.", "Windows didn't allow it to be uninstalled.");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Starts a classic program's own uninstaller (Windows asks for permission if it needs it).</summary>
    public static void RunUninstaller(string command)
    {
        var (file, arguments) = Split(command);

        // Windows Installer programs: /I opens "modify or repair"; /X uninstalls.
        if (Path.GetFileName(file).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            arguments = arguments.Replace("/I", "/X", StringComparison.OrdinalIgnoreCase);

        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- Store apps

    /// <summary>"Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" → "Microsoft.WindowsCalculator_8wekyb3d8bbwe".</summary>
    private static string? PackageFamily(string id)
    {
        var bang = id.IndexOf('!');
        if (bang <= 0) return null;
        var family = id[..bang];
        return family.Contains('_') && !family.Contains('\\') ? family : null;
    }

    // ---------------------------------------------------------------- Classic programs

    private static readonly (RegistryKey Root, string Path)[] UninstallKeys =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];

    /// <summary>The uninstall command of the installed program that best matches the app (by name or folder).</summary>
    private static string? FindProgram(LaunchApp app)
    {
        var exe = ProgramPath(app.Id) ?? ShortcutTarget(app.Name);
        var exeFolder = exe is null ? null : Path.GetDirectoryName(exe);
        var name = app.Name.Trim();

        string? best = null;
        var bestScore = 0;
        foreach (var (root, path) in UninstallKeys)
        {
            using var list = root.OpenSubKey(path);
            if (list is null) continue;
            foreach (var subName in list.GetSubKeyNames())
            {
                using var entry = list.OpenSubKey(subName);
                if (entry?.GetValue("UninstallString") is not string command || string.IsNullOrWhiteSpace(command)) continue;
                if (entry.GetValue("SystemComponent") is int hidden && hidden == 1) continue; // parts of something else

                var display = (entry.GetValue("DisplayName") as string ?? "").Trim();
                var location = (entry.GetValue("InstallLocation") as string ?? "").Trim().Trim('"').TrimEnd('\\');
                var icon = (entry.GetValue("DisplayIcon") as string ?? "").Split(',')[0].Trim('"');

                var score = 0;
                if (display.Equals(name, StringComparison.CurrentCultureIgnoreCase)) score = 4;
                else if (exe is not null && location.Length > 3 && exe.StartsWith(location + "\\", StringComparison.OrdinalIgnoreCase)) score = 3;
                else if (exeFolder is not null && icon.Length > 0 && string.Equals(Path.GetDirectoryName(icon), exeFolder, StringComparison.OrdinalIgnoreCase)) score = 2;
                else if (name.Length >= 4 && display.Length >= 4
                         && (display.StartsWith(name, StringComparison.CurrentCultureIgnoreCase) || name.StartsWith(display, StringComparison.CurrentCultureIgnoreCase))) score = 1;
                else if (name.Length >= 5 && ContainsWords(display, name)) score = 1; // "Mozilla Firefox (x64 es-ES)" for "Firefox"

                if (score > bestScore)
                {
                    bestScore = score;
                    best = command;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// The program's file, from its Start menu id when that is a path ("{known folder id}\Opera\launcher.exe"
    /// or a full path). Null for ids that aren't paths.
    /// </summary>
    private static string? ProgramPath(string id)
    {
        if (id.Length > 38 && id[0] == '{' && id[37] == '}' && Guid.TryParse(id[..38], out var folderId))
        {
            if (SHGetKnownFolderPath(ref folderId, 0, IntPtr.Zero, out var pathPtr) != 0) return null;
            try { return Path.Combine(Marshal.PtrToStringUni(pathPtr)!, id[39..]); }
            finally { Marshal.FreeCoTaskMem(pathPtr); }
        }
        return Path.IsPathFullyQualified(id) ? id : null;
    }

    /// <summary>The program a Start menu shortcut with this name opens (its file name is the name the Start menu shows).</summary>
    private static string? ShortcutTarget(string name)
    {
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        ];
        foreach (var folder in folders.Where(Directory.Exists))
        {
            try
            {
                var lnk = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories)
                    .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.CurrentCultureIgnoreCase));
                if (lnk is not null && Shell.ResolveShortcut(lnk) is { } target && File.Exists(target)) return target;
            }
            catch (Exception)
            {
                // A folder we can't read: try the next.
            }
        }
        return null;
    }

    /// <summary>True if <paramref name="text"/> has <paramref name="words"/> as whole words ("Visual Studio Code" in "Microsoft Visual Studio Code").</summary>
    private static bool ContainsWords(string text, string words)
    {
        var at = text.IndexOf(words, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) return false;
        var end = at + words.Length;
        return (at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end]));
    }

    /// <summary>Splits a command line into the program and its arguments.</summary>
    private static (string File, string Arguments) Split(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 0) return (command[1..end], command[(end + 1)..].Trim());
        }
        var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? (command[..(exe + 4)], command[(exe + 4)..].Trim()) : (command, "");
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
