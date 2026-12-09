using System.CommandLine;
using System.Text.Json;
using Uix.Cli.Extension;
using Uix.Client;
using Uix.Platform.Windows;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary>
/// <c>uix ext install|uninstall|status</c> (SPEC-PHASE6 §4.2): registers the native host of the browser extension, only below HKCU and
/// only when the user runs this command (invariant 25). The hidden options <c>--registry-hive</c> and <c>--root</c> point it at a
/// private app hive and a temporary folder (tests, never HKCU).
/// </summary>
internal static class ExtCommand
{
    public static Command Create()
    {
        var hive = new Option<string>("--registry-hive") { Hidden = true, Description = "Tests: write into this private registry hive file instead of HKCU." };
        var root = new Option<string>("--root") { Hidden = true, Description = "Tests: folder instead of %LOCALAPPDATA%\\Uix." };
        var browsers = new Option<string[]>("--browser") { Description = "edge, chrome, chromium or all (default: edge and chrome).", AllowMultipleArgumentsPerToken = true };
        var extensionIds = new Option<string[]>("--extension-id") { Description = "Also allow this extension id (e.g. your own build of the extension).", AllowMultipleArgumentsPerToken = true };
        var json = new Option<bool>("--json") { Description = "Machine-readable output." };

        var install = new Command("install", "Copy the native host to %LOCALAPPDATA%\\Uix\\native-host and register it for the browsers (HKCU only).");
        install.Options.Add(browsers);
        install.Options.Add(extensionIds);
        install.Options.Add(hive);
        install.Options.Add(root);
        install.SetAction(parseResult => Run(parseResult.GetValue(hive), parseResult.GetValue(root), installer =>
        {
            var manifest = installer.Install(BrowserTarget.Select(parseResult.GetValue(browsers) ?? []), parseResult.GetValue(extensionIds) ?? []);
            Console.Out.WriteLine($"installed: {manifest}");
            foreach (var browser in BrowserTarget.Select(parseResult.GetValue(browsers) ?? []))
            {
                Console.Out.WriteLine($"  {browser.Name}: HKCU\\{browser.RegistryPath}\\{Protocol.Bridge.BridgeInfo.HostName}");
            }

            // Release package: the production bundle sits in extension/ next to uix.exe; in a source build under artifacts/.
            var bundled = Path.Combine(AppContext.BaseDirectory, "extension");
            Console.Out.WriteLine($"Load the extension ({(File.Exists(Path.Combine(bundled, "manifest.json")) ? bundled : "artifacts/browser-extension/prod")}) and grant it site access in its popup.");
            return 0;
        }));

        var uninstall = new Command("uninstall", "Remove the registration and unused host copies.");
        uninstall.Options.Add(browsers);
        uninstall.Options.Add(hive);
        uninstall.Options.Add(root);
        uninstall.SetAction(parseResult => Run(parseResult.GetValue(hive), parseResult.GetValue(root), installer =>
        {
            installer.Uninstall(BrowserTarget.Select(parseResult.GetValue(browsers) is { Length: > 0 } names ? names : ["all"]));
            Console.Out.WriteLine("uninstalled");
            return 0;
        }));

        var status = new Command("status", "Show the registration per browser and, if a daemon runs, the connected browser sessions (read-only).");
        var pipe = new Option<string>("--pipe") { Description = "Private pipe of a daemon started with 'uix daemon --pipe NAME'." };
        status.Options.Add(json);
        status.Options.Add(pipe);
        status.Options.Add(hive);
        status.Options.Add(root);
        status.SetAction(async (parseResult, cancellationToken) =>
        {
            var (web, daemon) = await WebStatusAsync(parseResult.GetValue(pipe), cancellationToken);
            return Run(parseResult.GetValue(hive), parseResult.GetValue(root), installer =>
            {
                var registrations = installer.Status();
                var versions = installer.InstalledVersions();
                if (parseResult.GetValue(json))
                {
                    Console.Out.WriteLine(JsonSerializer.Serialize(new { browsers = registrations, hostCopies = versions, daemon, web }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                    return 0;
                }

                foreach (var r in registrations)
                {
                    Console.Out.WriteLine(r.Problem is null
                        ? $"{r.Browser}: installed – {r.HostPath} (origins: {string.Join(", ", r.Origins)})"
                        : $"{r.Browser}: {r.Problem}{(r.ManifestPath is { } m ? $" ({m})" : "")}");
                }

                Console.Out.WriteLine($"host copies: {(versions.Count == 0 ? "none" : string.Join(", ", versions))}");
                Console.Out.WriteLine(web is null ? $"daemon: {daemon}" : $"web: {web.State.ToString().ToLowerInvariant()}{(web.Detail is { } d ? " – " + d : "")}");
                return 0;
            });
        });

        var command = new Command("ext", "Manage the native host of the Uix browser extension (driver web::).");
        command.Subcommands.Add(install);
        command.Subcommands.Add(uninstall);
        command.Subcommands.Add(status);
        return command;
    }

    private static int Run(string? hivePath, string? rootPath, Func<ExtInstaller, int> action)
    {
        try
        {
            if (hivePath is null)
            {
                if (rootPath is not null)
                {
                    // --root is a test option: it never combines with the real HKCU (a registration pointing into a temp folder).
                    throw new ArgumentException("--root is only allowed together with --registry-hive.");
                }

                return action(ExtInstaller.ForCurrentUser());
            }

            using var hiveRoot = AppHive.Load(Path.GetFullPath(hivePath));
            return action(new ExtInstaller(hiveRoot, rootPath ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(hivePath))!, "uix-root"), AppContext.BaseDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"uix ext: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The <c>web</c> driver status of a running daemon (never starts one); without one (or one that does not answer) <c>null</c> and
    /// why. The registration part of <c>status</c> works without a daemon.
    /// </summary>
    private static async Task<(DriverStatus? Web, string Daemon)> WebStatusAsync(string? pipe, CancellationToken cancellationToken)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await using var client = await ClientFactory.ConnectAsync("ext status", autoStart: false, deadline.Token, pipe).WaitAsync(deadline.Token);
            return (client.Server.DriverStatus?.FirstOrDefault(d => d.Tech == "web"), "running");
        }
        catch (DaemonNotRunningException)
        {
            return (null, "not running");
        }
        catch (Exception ex) when (ex is UixRpcException or TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, $"not reachable ({ex.GetType().Name})");
        }
    }
}
