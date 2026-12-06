using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Uix.Platform.Windows;
using Uix.Protocol.Bridge;

namespace Uix.NativeHost.Tests;

internal static class Paths
{
    public static string Root { get; } = FindRoot();

    public static string Pivot { get; } =
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";

    public static string UixExe => Path.Combine(Root, "artifacts", "bin", "Uix.Cli", Pivot, "uix.exe");

    public static string HostExe => Path.Combine(Root, "artifacts", "bin", "Uix.Cli", Pivot, "Uix.NativeHost.exe");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
    }
}

/// <summary>A temporary folder that is removed again (hive files may stay locked for a moment after unloading).</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "uix-nh-" + Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

/// <summary>
/// The real executables: <c>Uix.NativeHost.exe</c> and its alias <c>uix native-host</c> (origin check, exit codes, nothing on
/// stdout without a daemon) and <c>uix ext install/status/uninstall</c> against a private app hive (invariant 25: never HKCU).
/// </summary>
public class ProcessTests
{
    private static readonly string TestOrigin = BridgeInfo.OriginOf(BridgeInfo.TestExtensionId);
    private static readonly string ProdOrigin = BridgeInfo.OriginOf(BridgeInfo.ProductionExtensionId);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_foreign_origin_is_refused_with_exit_2(bool alias)
    {
        using var temp = new TempFolder();
        var result = await RunHostAsync(alias, temp, ["chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/", "--parent-window=0"], []);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Stdout);
        Assert.Contains("refused caller", File.ReadAllText(System.IO.Path.Combine(temp.Path, "host.log")), StringComparison.Ordinal);

        result = await RunHostAsync(alias, temp, [], []);
        Assert.Equal(2, result.Exit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_production_origin_runs_until_stdin_closes_and_writes_nothing_without_a_daemon(bool alias)
    {
        using var temp = new TempFolder();
        var result = await RunHostAsync(alias, temp, [ProdOrigin, "--parent-window=0"], []);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Stdout);
        var log = File.ReadAllText(System.IO.Path.Combine(temp.Path, "host.log"));
        Assert.Contains("stdin closed", log, StringComparison.Ordinal);

        result = await RunHostAsync(alias, temp, [ProdOrigin], [0, 0, 0, 0]);
        Assert.Equal(3, result.Exit);
    }

    [Fact]
    public void App_hive_keeps_values_in_its_file()
    {
        using var temp = new TempFolder();
        var file = System.IO.Path.Combine(temp.Path, "hive.dat");
        using (var root = AppHive.Load(file))
        using (var key = root.CreateSubKey(@"Software\Test"))
        {
            key.SetValue("", "value");
        }

        using (var root = AppHive.Load(file))
        using (var key = root.OpenSubKey(@"Software\Test"))
        {
            Assert.Equal("value", key?.GetValue(""));
        }
    }

    [Fact]
    public async Task Ext_install_status_and_uninstall_use_only_the_private_hive()
    {
        var hkcuBefore = HkcuRegistrations();
        using var temp = new TempFolder();
        var hive = System.IO.Path.Combine(temp.Path, "hive.dat");
        var root = System.IO.Path.Combine(temp.Path, "root");

        var install = await RunAsync(Paths.UixExe, ["ext", "install", "--browser", "all", "--extension-id", BridgeInfo.TestExtensionId, "--registry-hive", hive, "--root", root], null, []);
        Assert.True(install.Exit == 0, install.Stderr);
        var copies = Directory.GetDirectories(System.IO.Path.Combine(root, "native-host"));
        var copy = Assert.Single(copies);
        var manifestPath = System.IO.Path.Combine(copy, "uix.bridge.json");
        using (var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            Assert.Equal("uix.bridge", manifest.RootElement.GetProperty("name").GetString());
            Assert.Equal("stdio", manifest.RootElement.GetProperty("type").GetString());
            Assert.Equal(System.IO.Path.Combine(copy, "Uix.NativeHost.exe"), manifest.RootElement.GetProperty("path").GetString());
            Assert.Equal([ProdOrigin, TestOrigin], manifest.RootElement.GetProperty("allowed_origins").EnumerateArray().Select(e => e.GetString()));
        }

        Assert.True(File.Exists(System.IO.Path.Combine(copy, "Uix.NativeHost.exe")));
        Assert.True(File.Exists(System.IO.Path.Combine(copy, "Uix.Protocol.dll")));

        // A second install with the same files is idempotent (same copy).
        Assert.Equal(0, (await RunAsync(Paths.UixExe, ["ext", "install", "--browser", "all", "--extension-id", BridgeInfo.TestExtensionId, "--registry-hive", hive, "--root", root], null, [])).Exit);
        Assert.Equal(copies, Directory.GetDirectories(System.IO.Path.Combine(root, "native-host")));

        using (var hiveRoot = AppHive.Load(hive))
        {
            foreach (var path in new[] { @"Software\Microsoft\Edge", @"Software\Google\Chrome", @"Software\Chromium" })
            {
                using var key = hiveRoot.OpenSubKey(path + @"\NativeMessagingHosts\uix.bridge");
                Assert.Equal(manifestPath, key?.GetValue(""));
            }

            // Another vendor's host next to ours (invariant 25: never touched).
            using var foreign = hiveRoot.CreateSubKey(@"Software\Chromium\NativeMessagingHosts\com.example.other");
            foreign.SetValue("", @"C:\example\other.json");
        }

        // The installed copy accepts the extra origin from its manifest, still refuses others.
        using (var logs = new TempFolder())
        {
            var installedHost = System.IO.Path.Combine(copy, "Uix.NativeHost.exe");
            Assert.Equal(0, (await RunAsync(installedHost, [TestOrigin], logs, [])).Exit);
            Assert.Equal(2, (await RunAsync(Paths.HostExe, [TestOrigin], logs, [])).Exit); // the build output has no manifest
        }

        var status = await RunAsync(Paths.UixExe, ["ext", "status", "--json", "--pipe", PrivatePipe(), "--registry-hive", hive, "--root", root], null, []);
        Assert.True(status.Exit == 0, status.Stderr);
        using (var json = JsonDocument.Parse(status.Stdout))
        {
            Assert.Equal("not running", json.RootElement.GetProperty("daemon").GetString());
            var browsers = json.RootElement.GetProperty("browsers").EnumerateArray().ToList();
            Assert.Equal(["edge", "chrome", "chromium"], browsers.Select(b => b.GetProperty("browser").GetString()));
            Assert.All(browsers, b => Assert.Equal(JsonValueKind.Null, b.GetProperty("problem").ValueKind));
        }

        var uninstall = await RunAsync(Paths.UixExe, ["ext", "uninstall", "--registry-hive", hive, "--root", root], null, []);
        Assert.True(uninstall.Exit == 0, uninstall.Stderr);
        Assert.Empty(Directory.GetDirectories(System.IO.Path.Combine(root, "native-host")));
        using (var hiveRoot = AppHive.Load(hive))
        {
            foreach (var path in new[] { @"Software\Microsoft\Edge", @"Software\Google\Chrome", @"Software\Chromium" })
            {
                Assert.Null(hiveRoot.OpenSubKey(path + @"\NativeMessagingHosts\uix.bridge"));
            }

            using var foreign = hiveRoot.OpenSubKey(@"Software\Chromium\NativeMessagingHosts\com.example.other");
            Assert.Equal(@"C:\example\other.json", foreign?.GetValue(""));
        }

        Assert.Equal(hkcuBefore, HkcuRegistrations());
    }

    [Fact]
    public async Task Ext_rejects_bad_extension_ids_and_browsers_without_writing()
    {
        using var temp = new TempFolder();
        var hive = System.IO.Path.Combine(temp.Path, "hive.dat");
        var root = System.IO.Path.Combine(temp.Path, "root");
        Assert.Equal(1, (await RunAsync(Paths.UixExe, ["ext", "install", "--extension-id", "not-an-id", "--registry-hive", hive, "--root", root], null, [])).Exit);
        Assert.Equal(1, (await RunAsync(Paths.UixExe, ["ext", "install", "--browser", "firefox", "--registry-hive", hive, "--root", root], null, [])).Exit);
        Assert.False(Directory.Exists(System.IO.Path.Combine(root, "native-host")));

        // --root is a test option and never combines with the real HKCU (checked with the read-only status).
        var rootOnly = await RunAsync(Paths.UixExe, ["ext", "status", "--pipe", PrivatePipe(), "--root", root], null, []);
        Assert.Equal(1, rootOnly.Exit);
        Assert.Contains("--registry-hive", rootOnly.Stderr, StringComparison.Ordinal);
    }

    private static string PrivatePipe() => "uix.test.none." + Guid.NewGuid().ToString("N");

    /// <summary>Which of the three browser keys in the real HKCU hold <c>uix.bridge</c> (read-only).</summary>
    private static string HkcuRegistrations() => string.Join(",",
        new[] { @"Software\Microsoft\Edge", @"Software\Google\Chrome", @"Software\Chromium" }.Select(p =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(p + @"\NativeMessagingHosts\uix.bridge");
            return key is null ? "-" : "x";
        }));

    private static Task<ProcessResult> RunHostAsync(bool alias, TempFolder logs, string[] args, byte[] stdin) =>
        alias ? RunAsync(Paths.UixExe, ["native-host", .. args], logs, stdin) : RunAsync(Paths.HostExe, args, logs, stdin);

    private sealed record ProcessResult(int Exit, string Stdout, string Stderr);

    private static async Task<ProcessResult> RunAsync(string exe, string[] args, TempFolder? logs, byte[] stdin)
    {
        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // Never reach the session daemon: a private pipe nobody serves.
        start.Environment["UIX_PIPE"] = "uix.test.none." + Guid.NewGuid().ToString("N");
        if (logs is not null)
        {
            start.Environment["UIX_NATIVE_HOST_LOG"] = System.IO.Path.Combine(logs.Path, "host.log");
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(stdin, TestContext.Current.CancellationToken);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // the process already exited (refused origin)
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }
}
