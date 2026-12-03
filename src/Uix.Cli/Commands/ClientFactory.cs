using Uix.Client;

namespace Uix.Cli.Commands;

internal static class ClientFactory
{
    /// <param name="pipe">Private pipe (<c>--pipe</c>); never auto-starts a daemon there. <c>null</c> = the session's.</param>
    public static Task<UixClient> ConnectAsync(string command, bool autoStart, CancellationToken cancellationToken, string? pipe = null) =>
        UixClient.ConnectAsync(new UixClientOptions
        {
            ClientName = $"uix-cli/{command}",
            AutoStart = autoStart && pipe is null,
            PipeName = pipe ?? Uix.Protocol.ProtocolInfo.CurrentPipeName,
            Status = message => Console.Error.WriteLine($"uix: {message}"),
        }, cancellationToken);
}
