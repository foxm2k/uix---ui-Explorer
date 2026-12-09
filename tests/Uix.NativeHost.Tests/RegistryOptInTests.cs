using System.Text.RegularExpressions;
using Microsoft.Win32;
using Uix.Cli.Extension;

namespace Uix.NativeHost.Tests;

/// <summary>
/// The only test that writes the real HKCU (SPEC-PHASE6 §13, invariant 25): opt-in with <c>UIX_TEST_REGISTRY=1</c> (announce it to the
/// user first), only below <c>HKCU\Software\Chromium\NativeMessagingHosts</c>, with a unique name <c>uix.test.&lt;guid&gt;</c> (never
/// <c>uix.bridge</c>), deleted in <c>finally</c>; orphans of aborted earlier runs are removed at the start. Everything else about
/// <c>uix ext</c> is tested in a private app hive (<see cref="ProcessTests"/>).
/// </summary>
// Excluded from CI explicitly (--filter-not-trait "Category=Registry"); it also skips itself without UIX_TEST_REGISTRY=1.
[Trait("Category", "Registry")]
public sealed partial class RegistryOptInTests
{
    private const string Hosts = @"Software\Chromium\NativeMessagingHosts";

    [GeneratedRegex(@"^uix\.test\.[0-9a-f]{16,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex TestName();

    [Fact]
    public void Install_status_and_uninstall_work_in_the_real_hkcu_with_a_unique_test_name()
    {
        if (Environment.GetEnvironmentVariable("UIX_TEST_REGISTRY") != "1")
        {
            Assert.Skip(@"Writes HKCU\Software\Chromium\NativeMessagingHosts: only with UIX_TEST_REGISTRY=1, after announcing it.");
        }

        var createdChromium = Registry.CurrentUser.OpenSubKey(@"Software\Chromium") is null;
        var createdHosts = Registry.CurrentUser.OpenSubKey(Hosts) is null;
        RemoveOrphans();
        var name = "uix.test." + Guid.NewGuid().ToString("N");
        var bridgeBefore = Registry.CurrentUser.OpenSubKey(Hosts + @"\uix.bridge")?.GetValue("") as string;
        using var temp = new TempFolder();
        var installer = new ExtInstaller(Registry.CurrentUser, temp.Path, System.IO.Path.GetDirectoryName(Paths.HostExe)!, name);
        var chromium = BrowserTarget.Select(["chromium"]);
        try
        {
            var manifest = installer.Install(chromium, []);
            using (var key = Registry.CurrentUser.OpenSubKey(Hosts + @"\" + name))
            {
                Assert.Equal(manifest, key?.GetValue(""));
            }

            var status = installer.Status().Single(s => s.Browser == "chromium");
            Assert.True(status.Problem is null, status.Problem);
            Assert.True(status.HostExists);

            installer.Uninstall(chromium);
            Assert.Null(Registry.CurrentUser.OpenSubKey(Hosts + @"\" + name));
            Assert.Equal(bridgeBefore, Registry.CurrentUser.OpenSubKey(Hosts + @"\uix.bridge")?.GetValue("") as string); // never touched
        }
        finally
        {
            using (var hosts = Registry.CurrentUser.OpenSubKey(Hosts, writable: true))
            {
                hosts?.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            }

            // Keys this test created itself go again when they are empty.
            DeleteIfCreatedAndEmpty(createdHosts, Hosts);
            DeleteIfCreatedAndEmpty(createdChromium, @"Software\Chromium");
        }

        Assert.Null(Registry.CurrentUser.OpenSubKey(Hosts + @"\" + name));
    }

    [Fact]
    public void The_installer_refuses_any_other_host_name()
    {
        using var temp = new TempFolder();
        foreach (var name in new[] { "com.example.other", "uix.bridge2", "uix.test.", "uix.test.XYZ" })
        {
            Assert.Throws<ArgumentException>(() => new ExtInstaller(Registry.CurrentUser, temp.Path, temp.Path, name));
        }
    }

    private static void RemoveOrphans()
    {
        using var hosts = Registry.CurrentUser.OpenSubKey(Hosts, writable: true);
        foreach (var orphan in hosts?.GetSubKeyNames().Where(n => TestName().IsMatch(n)) ?? [])
        {
            hosts!.DeleteSubKeyTree(orphan, throwOnMissingSubKey: false);
        }
    }

    private static void DeleteIfCreatedAndEmpty(bool created, string path)
    {
        if (!created)
        {
            return;
        }

        using (var key = Registry.CurrentUser.OpenSubKey(path))
        {
            if (key is not { SubKeyCount: 0, ValueCount: 0 })
            {
                return;
            }
        }

        Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
