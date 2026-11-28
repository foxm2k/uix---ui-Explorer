using Uix.Client;

namespace Uix.Cli.Commands;

internal static class ClientFactory
{
    public static Task<UixClient> ConnectAsync(string command, bool autoStart, CancellationToken cancellationToken) =>
        UixClient.ConnectAsync(new UixClientOptions
        {
            ClientName = $"uix-cli/{command}",
            AutoStart = autoStart,
            Status = message => Console.Error.WriteLine($"uix: {message}"),
        }, cancellationToken);
}
