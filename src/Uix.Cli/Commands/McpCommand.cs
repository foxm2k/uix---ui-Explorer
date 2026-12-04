using System.CommandLine;
using Uix.Client;
using Uix.Mcp;
using Uix.Protocol;

namespace Uix.Cli.Commands;

/// <summary><c>uix mcp</c>: MCP server on stdio for AI agents (SPEC §7, SPEC-PHASE4 §9). stdout carries MCP messages only.</summary>
internal static class McpCommand
{
    /// <summary>Invalid options (e.g. <c>--allow-actions</c> without <c>--allow-process</c>); nothing was served.</summary>
    public const int ExitInvalidOptions = 2;

    public static Command Create()
    {
        var verbose = new Option<bool>("--verbose") { Description = "Log debug details to stderr." };
        var pipe = new Option<string?>("--pipe") { Description = "Daemon pipe name (tests); implies --no-autostart." };
        var noAutoStart = new Option<bool>("--no-autostart") { Description = "Do not start a daemon when none is running." };
        var allowActions = new Option<bool>("--allow-actions")
        {
            Description = "Also offer the action tools (uix_click, uix_type, …) for the processes of --allow-process. They need a daemon " +
                          "started with 'uix daemon --allow-actions'; an auto-started daemon stays read-only.",
        };
        var allowProcess = new Option<string[]>("--allow-process")
        {
            Description = "Process the action tools may act on: image name (app.exe) or full path; repeatable. Sent as processScope " +
                          "with every action, so the daemon acts only where its own allowlist agrees.",
            AllowMultipleArgumentsPerToken = false,
        };
        var command = new Command("mcp", "Run an MCP server on stdin/stdout (for AI agents such as Claude Code). Logs go to stderr.");
        command.Options.Add(verbose);
        command.Options.Add(pipe);
        command.Options.Add(noAutoStart);
        command.Options.Add(allowActions);
        command.Options.Add(allowProcess);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            // From here on stdout belongs to the MCP transport alone (raw stdout stream below). Anything that still
            // writes to Console.Out by accident lands on stderr instead of corrupting the protocol.
            var stderr = Console.Error;
            Console.SetOut(stderr);

            var processes = ActionProcesses(parseResult.GetValue(allowActions), parseResult.GetValue(allowProcess) ?? [], out var problem);
            if (problem is not null)
            {
                await stderr.WriteLineAsync($"uix mcp: {problem}");
                return ExitInvalidOptions;
            }

            var pipeName = parseResult.GetValue(pipe);
            var options = new McpHostOptions
            {
                Client = new UixClientOptions
                {
                    ClientName = "uix-mcp",
                    PipeName = pipeName ?? ProtocolInfo.CurrentPipeName,

                    // Invariant 8/21: the auto-started daemon is read-only, also with --allow-actions.
                    AutoStart = pipeName is null && !parseResult.GetValue(noAutoStart),
                },
                Log = stderr,
                Verbose = parseResult.GetValue(verbose),
                ActionProcesses = processes,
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

    /// <summary>
    /// The MCP allowlist (SPEC-PHASE4 §9): <c>null</c> without <c>--allow-actions</c>; an error for <c>--allow-actions</c> without
    /// a process, a process without <c>--allow-actions</c>, or an entry the daemon's <c>processScope</c> would not take (empty,
    /// a pattern or a guarded confirmation with <c>!</c>, which only the daemon's own allowlist can give).
    /// </summary>
    internal static IReadOnlyList<string>? ActionProcesses(bool allowActions, IReadOnlyList<string> processes, out string? problem)
    {
        problem = null;
        if (!allowActions)
        {
            if (processes.Count > 0)
            {
                problem = "--allow-process needs --allow-actions (without it uix mcp is read-only and offers no action tools).";
            }

            return null;
        }

        if (processes.Count == 0)
        {
            problem = "--allow-actions needs at least one --allow-process <app.exe>: the processes the action tools may act on.";
            return null;
        }

        var list = new List<string>();
        foreach (var raw in processes)
        {
            var entry = raw.Trim();
            if (entry.Length == 0 || entry.IndexOfAny(['*', '?', '!', '"', '<', '>', '|']) >= 0)
            {
                problem = $"--allow-process '{raw}' is not an image name (app.exe) or full path; no patterns, and a '!' confirmation " +
                          "belongs in the daemon's allowlist only.";
                return null;
            }

            if (!list.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(entry);
            }
        }

        return list;
    }
}
