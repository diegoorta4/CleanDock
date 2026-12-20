<#
  CleanDock's watchdog for the Microsoft Store package (the plain .exe uses "CleanDock.exe --watchdog" instead).

  In a package, every copy of CleanDock.exe belongs to the app, and Task Manager's "End task" ends them all at once,
  the watchdog too. Windows PowerShell is not part of the package, so this survives: it waits for the dock to end and,
  if the dock didn't put things back, gives back the Windows taskbar with the user's setting and the minimize animation.
  The same steps as Watchdog.Run and Taskbar.RestoreFromDisk.

  powershell.exe -File watchdog.ps1 <dock's process id> <path of taskbar-state.txt>
#>
param([int]$DockId, [string]$StateFile, [switch]$Detached)

# Task Manager's "End task" also ends the programs the app started. So the first copy starts a second one and
# leaves at once: the second no longer hangs from CleanDock, and it is the one that waits.
if (-not $Detached) {
    $arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" $DockId `"$StateFile`" -Detached"
    Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $arguments -WindowStyle Hidden
    exit
}

try { Wait-Process -Id $DockId -ErrorAction Stop } catch { }

# The desktop icons, if the desktop stacks had hidden them (a note beside the taskbar's says so).
$iconsNote = Join-Path (Split-Path -Parent $StateFile) 'desktop-icons-hidden.txt'
if (Test-Path -LiteralPath $iconsNote) {
    Add-Type -Namespace CleanDock -Name Icons -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);

public static void Show()
{
    var view = IntPtr.Zero;
    var progman = FindWindow("Progman", null);
    if (progman != IntPtr.Zero) view = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
    var worker = IntPtr.Zero;
    while (view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
    var list = view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
    if (list != IntPtr.Zero) ShowWindow(list, 8); // SW_SHOWNA
}
'@
    [CleanDock.Icons]::Show()
    Remove-Item -LiteralPath $iconsNote -ErrorAction SilentlyContinue
}

if (-not (Test-Path -LiteralPath $StateFile)) { exit } # The dock already restored everything.
# Left on auto-hide on purpose at shutdown, for the next sign-in.
if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $StateFile) 'taskbar-keep.txt')) { exit }
$saved = 0
if (-not [int]::TryParse((Get-Content -LiteralPath $StateFile -Raw).Trim(), [ref]$saved)) { exit }

Add-Type -Namespace CleanDock -Name Native -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
[StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }
[StructLayout(LayoutKind.Sequential)] public struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
[DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO info, uint winIni);

public static void Restore(int state)
{
    var tray = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
    var data = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), hWnd = tray, lParam = (IntPtr)state };
    SHAppBarMessage(0xA, ref data); // ABM_SETSTATE: the user's own setting
    if (tray != IntPtr.Zero) ShowWindow(tray, 8); // SW_SHOWNA
    var other = IntPtr.Zero;
    while ((other = FindWindowEx(IntPtr.Zero, other, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) ShowWindow(other, 8);
}

public static void RestoreMinimizeAnimation()
{
    var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf(typeof(ANIMATIONINFO)) };
    if (!SystemParametersInfo(0x48, info.cbSize, ref info, 0) || info.iMinAnimate != 0) return; // SPI_GETANIMATION
    info.iMinAnimate = 1;
    SystemParametersInfo(0x49, info.cbSize, ref info, 0); // SPI_SETANIMATION
}
'@

[CleanDock.Native]::Restore($saved)
Remove-Item -LiteralPath $StateFile -ErrorAction SilentlyContinue

# The minimize animation, only if it's on in the user's settings but off right now (CleanDock turns it off around the genie).
$minAnimate = (Get-ItemProperty -Path 'HKCU:\Control Panel\Desktop\WindowMetrics' -Name MinAnimate -ErrorAction SilentlyContinue).MinAnimate
if ($minAnimate -eq '1') { [CleanDock.Native]::RestoreMinimizeAnimation() }
