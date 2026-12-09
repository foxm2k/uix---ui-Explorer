using System.Diagnostics;
using Microsoft.Win32;

namespace Uix.Driver.Sap;

/// <summary>Client-side scripting settings of SAP GUI (<c>…\SAP Frontend Server\Security</c>); <c>null</c> = not set.</summary>
/// <param name="UserScripting"><c>0</c> = scripting is switched off in the SAP GUI options.</param>
/// <param name="WarnOnAttach">SAP GUI asks the user when a script attaches to a running session.</param>
/// <param name="WarnOnConnection">SAP GUI asks the user when a script opens a connection.</param>
public sealed record SapScriptingSettings(int? UserScripting, bool WarnOnAttach, bool WarnOnConnection);

/// <summary>
/// Facts for the driver status without any COM call (SPEC-PHASE6 §11.7): registry and process list only, all reads. Tests replace it.
/// </summary>
public interface ISapEnvironment
{
    /// <summary>SAP GUI for Windows is installed (its scripting ProgIDs or App Paths of <c>saplogon.exe</c>/<c>saplgpad.exe</c>).</summary>
    bool IsInstalled();

    /// <summary>Process ids of running processes with one of these images.</summary>
    IReadOnlyList<int> RunningProcesses(IReadOnlyCollection<string> images);

    SapScriptingSettings ReadScriptingSettings();
}

/// <summary>The real environment: HKLM/HKCU reads and the process list (never writes, never opens SAP GUI).</summary>
public sealed class WindowsSapEnvironment : ISapEnvironment
{
    private const string SecurityKey = @"Software\SAP\SAPGUI Front\SAP Frontend Server\Security";

    private static readonly string[] s_progIds = ["SapROTWr.SapROTWrapper", "Sapgui.ScriptingCtrl.1", "SAPGUI.ScriptingCtrl.1"];

    private static readonly string[] s_appPaths =
    [
        @"Software\Microsoft\Windows\CurrentVersion\App Paths\saplogon.exe",
        @"Software\Microsoft\Windows\CurrentVersion\App Paths\saplgpad.exe",
    ];

    public static WindowsSapEnvironment Instance { get; } = new();

    public bool IsInstalled()
    {
        try
        {
            foreach (var progId in s_progIds)
            {
                using var key = Registry.ClassesRoot.OpenSubKey(progId);
                if (key is not null)
                {
                    return true;
                }
            }

            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    foreach (var path in s_appPaths)
                    {
                        using var key = root.OpenSubKey(path);
                        if (key is not null)
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // unreadable: treat as not installed
        }

        return false;
    }

    public IReadOnlyList<int> RunningProcesses(IReadOnlyCollection<string> images)
    {
        var names = images.Select(i => Path.GetFileNameWithoutExtension(i)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<int>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (names.Contains(process.ProcessName))
                    {
                        result.Add(process.Id);
                    }
                }
                catch (InvalidOperationException)
                {
                    // exited meanwhile
                }
            }
        }

        return result;
    }

    /// <summary>Machine-wide values (administrator settings) win over the user's own.</summary>
    public SapScriptingSettings ReadScriptingSettings()
    {
        int? userScripting = null;
        bool? warnOnAttach = null;
        bool? warnOnConnection = null;
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(SecurityKey);
                if (key is null)
                {
                    continue;
                }

                userScripting ??= ReadInt(key, "UserScripting");
                warnOnAttach ??= ReadInt(key, "WarnOnAttach") is { } attach ? attach != 0 : null;
                warnOnConnection ??= ReadInt(key, "WarnOnConnection") is { } connection ? connection != 0 : null;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // unreadable hive: skip
            }
        }

        // SAP GUI's defaults: scripting on, both warnings on.
        return new SapScriptingSettings(userScripting, warnOnAttach ?? true, warnOnConnection ?? true);
    }

    private static int? ReadInt(RegistryKey key, string name) => key.GetValue(name) switch
    {
        int value => value,
        string text when int.TryParse(text, out var parsed) => parsed,
        _ => null,
    };
}
