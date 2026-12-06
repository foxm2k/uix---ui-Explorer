using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Registry;

namespace Uix.Platform.Windows;

/// <summary>
/// A private registry hive in a file (<c>RegLoadAppKey</c>, S28): needs no admin rights, is invisible to other processes and is
/// gone with its file. Tests of <c>uix ext install</c> write there instead of into HKCU (invariant 25, SPEC-PHASE6 §13).
/// </summary>
public static class AppHive
{
    private const uint KeyAllAccess = 0xF003F;

    /// <summary>Loads (or creates) the hive file and returns its root key; disposing the key unloads the hive.</summary>
    public static unsafe RegistryKey Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        HKEY key;
        WIN32_ERROR status;
        fixed (char* file = path)
        {
            status = PInvoke.RegLoadAppKey(file, &key, KeyAllAccess, 0, 0);
        }

        if (status != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new IOException($"RegLoadAppKey failed for '{path}': {status}.");
        }

        return RegistryKey.FromHandle(new SafeRegistryHandle((nint)key.Value, ownsHandle: true));
    }
}
