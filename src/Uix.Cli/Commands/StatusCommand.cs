using System.CommandLine;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

internal static class StatusCommand
{
    public static Command Create()
    {
        var pipe = new Option<string>("--pipe") { Description = "Private pipe of a daemon started with 'uix daemon --pipe NAME'." };
        var command = new Command("status", "Show whether a daemon is running in this session (does not start one).");
        command.Options.Add(pipe);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var pipeName = parseResult.GetValue(pipe);
            try
            {
                await using var client = await ClientFactory.ConnectAsync("status", autoStart: false, cancellationToken, pipeName);
                Console.Out.WriteLine($"running: Uix daemon {client.Server.ServerVersion}, protocol {client.Server.ProtocolVersion}");
                Console.Out.WriteLine($"pipe:    \\\\.\\pipe\\{pipeName ?? ProtocolInfo.CurrentPipeName}");
                Console.Out.WriteLine($"drivers: {string.Join(", ", client.Server.Drivers)}; capabilities: {string.Join(", ", client.Server.Capabilities)}");
                foreach (var driver in client.Server.DriverStatus?.Where(d => d.State != DriverState.Ready || d.Detail is not null) ?? [])
                {
                    // e.g. "  java: unavailable – the Java Access Bridge is not enabled …", "  cdp: ready – http://127.0.0.1:9222 (msedge.exe …)"
                    // (SPEC-PHASE3 §10)
                    Console.Out.WriteLine($"  {driver.Tech}: {driver.State.ToString().ToLowerInvariant()}{(driver.Detail is { } detail ? " – " + detail : "")}");
                }

                var actions = client.Server.ActionPolicy;
                Console.Out.WriteLine(actions is { Enabled: true }
                    // S29b: the techs, too – `web` acts only with allowedOrigins in the policy (SPEC-PHASE6 §8.3).
                    ? $"actions: enabled for {string.Join(", ", actions.Processes)}; modes {string.Join(", ", actions.Modes)}; sensitive input {actions.SensitiveInput}; techs {string.Join(", ", actions.Techs)}"
                    : "actions: disabled (read-only)");
                Console.Out.WriteLine($"log:     {DaemonCommand.LogFilePath} (background mode only)");
                return 0;
            }
            catch (DaemonNotRunningException)
            {
                Console.Out.WriteLine("not running");
                return 1;
            }
        });
        return command;
    }
}
