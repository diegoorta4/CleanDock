using System.Runtime.InteropServices;

namespace CleanDock;

/// <summary>
/// The Microsoft Store copy runs inside an MSIX package. A few things work differently there:
/// opening at sign-in goes through the package's startup task instead of the Run key.
/// The Store build (dotnet publish -p:Store=true) defines STORE and can use the Windows APIs for it.
/// </summary>
internal static class StorePackage
{
    private const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, char[]? name);

    /// <summary>True when CleanDock was installed from its MSIX package (the Store), false for the plain .exe.</summary>
    public static bool IsPackaged { get; } = Check();

    private static bool Check()
    {
        try
        {
            var length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch (Exception)
        {
            return false; // Windows too old to know about packages.
        }
    }

    /// <summary>
    /// The package's data folder by its real path (%LocalAppData%\Packages\<family>\LocalState), or null for the plain .exe.
    /// Files written there are the same inside and outside the package, so the watchdog (Windows PowerShell) finds the notes.
    /// </summary>
    public static string? DataFolder { get; } = FindDataFolder();

    private static string? FindDataFolder()
    {
        if (!IsPackaged) return null;
        try
        {
            return Windows.Storage.ApplicationData.Current.LocalFolder.Path;
        }
        catch (Exception)
        {
            return null; // Then %AppData%\CleanDock, as before.
        }
    }

#if STORE
    /// <summary>
    /// If the package is removed or updated while the dock is open, Windows ends it without warning, and the watchdog with it:
    /// give the taskbar back first.
    /// </summary>
    public static void WatchForRemoval(Action restore)
    {
        if (!IsPackaged) return;
        try
        {
            var catalog = Windows.ApplicationModel.PackageCatalog.OpenForCurrentPackage();
            var me = Windows.ApplicationModel.Package.Current.Id.FullName;
            catalog.PackageUninstalling += (_, args) =>
            {
                if (args.Package?.Id.FullName == me) restore();
            };
            catalog.PackageUpdating += (_, args) =>
            {
                if (args.SourcePackage?.Id.FullName == me) restore();
            };
            _catalog = catalog; // Kept alive, so the events keep coming.
        }
        catch (Exception)
        {
            // Not available: the watchdog and the restore at exit still cover the usual cases.
        }
    }

    private static Windows.ApplicationModel.PackageCatalog? _catalog;
#endif
}
