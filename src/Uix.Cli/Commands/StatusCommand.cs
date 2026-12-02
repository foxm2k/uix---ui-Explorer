using System.CommandLine;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

internal static class StatusCommand
{
    public static Command Create()
    {
        var command = new Command("status", "Show whether a daemon is running in this session (does not start one).");
        command.SetAction(async (_, cancellationToken) =>
        {
            try
            {
                await using var client = await ClientFactory.ConnectAsync("status", autoStart: false, cancellationToken);
                Console.Out.WriteLine($"running: Uix daemon {client.Server.ServerVersion}, protocol {client.Server.ProtocolVersion}");
                Console.Out.WriteLine($"pipe:    \\\\.\\pipe\\{ProtocolInfo.CurrentPipeName}");
                Console.Out.WriteLine($"drivers: {string.Join(", ", client.Server.Drivers)}; capabilities: {string.Join(", ", client.Server.Capabilities)}");
                foreach (var driver in client.Server.DriverStatus?.Where(d => d.State != DriverState.Ready || d.Detail is not null) ?? [])
                {
                    // e.g. "  java: unavailable – the Java Access Bridge is not enabled …", "  cdp: ready – http://127.0.0.1:9222 (msedge.exe …)"
                    // (SPEC-PHASE3 §10)
                    Console.Out.WriteLine($"  {driver.Tech}: {driver.State.ToString().ToLowerInvariant()}{(driver.Detail is { } detail ? " – " + detail : "")}");
                }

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
