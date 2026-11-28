using System.CommandLine;
using Uix.Client;

namespace Uix.Cli.Commands;

internal static class StopCommand
{
    public static Command Create()
    {
        var command = new Command("stop", "Ask the running daemon to shut down.");
        command.SetAction(async (_, cancellationToken) =>
        {
            try
            {
                await using var client = await ClientFactory.ConnectAsync("stop", autoStart: false, cancellationToken);
                await client.ShutdownAsync(cancellationToken);
                Console.Out.WriteLine("daemon is shutting down");
                return 0;
            }
            catch (DaemonNotRunningException)
            {
                Console.Out.WriteLine("not running");
                return 0;
            }
        });
        return command;
    }
}
