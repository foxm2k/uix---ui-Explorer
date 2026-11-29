using System.CommandLine;
using Uix.Client;
using Uix.Mcp;
using Uix.Protocol;

namespace Uix.Cli.Commands;

/// <summary><c>uix mcp</c>: MCP server on stdio for AI agents (SPEC §7). stdout carries MCP messages only.</summary>
internal static class McpCommand
{
    public static Command Create()
    {
        var verbose = new Option<bool>("--verbose") { Description = "Log debug details to stderr." };
        var pipe = new Option<string?>("--pipe") { Description = "Daemon pipe name (tests); implies --no-autostart." };
        var noAutoStart = new Option<bool>("--no-autostart") { Description = "Do not start a daemon when none is running." };
        var command = new Command("mcp", "Run an MCP server on stdin/stdout (for AI agents such as Claude Code). Logs go to stderr.");
        command.Options.Add(verbose);
        command.Options.Add(pipe);
        command.Options.Add(noAutoStart);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            // From here on stdout belongs to the MCP transport alone (raw stdout stream below). Anything that still
            // writes to Console.Out by accident lands on stderr instead of corrupting the protocol.
            var stderr = Console.Error;
            Console.SetOut(stderr);

            var pipeName = parseResult.GetValue(pipe);
            var options = new McpHostOptions
            {
                Client = new UixClientOptions
                {
                    ClientName = "uix-mcp",
                    PipeName = pipeName ?? ProtocolInfo.CurrentPipeName,
                    AutoStart = pipeName is null && !parseResult.GetValue(noAutoStart),
                },
                Log = stderr,
                Verbose = parseResult.GetValue(verbose),
            };
            try
            {
                await using var stdin = Console.OpenStandardInput();
                await using var stdout = Console.OpenStandardOutput();
                return await McpHost.RunAsync(stdin, stdout, options, cancellationToken);
            }
            catch (Exception ex)
            {
                await stderr.WriteLineAsync($"uix mcp: fatal: {ex}");
                return 1;
            }
        });
        return command;
    }
}
