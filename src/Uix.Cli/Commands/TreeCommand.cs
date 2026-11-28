using System.CommandLine;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary><c>uix tree</c>: prints the element tree (lazy, via <c>tree.roots</c>/<c>tree.children</c>).</summary>
internal static class TreeCommand
{
    public static Command Create()
    {
        var root = new Option<string?>("--root") { Description = "Start at this elementId (from pick/tree output) instead of the desktop." };
        var depth = new Option<int>("--depth") { Description = "Levels below the start element to print.", DefaultValueFactory = _ => 2 };
        var view = CliOutput.ViewOption();
        var process = new Option<string?>("--process")
        {
            Description = "Only follow top-level windows of this process (e.g. notepad.exe); applies when starting at the desktop.",
        };
        var limit = new Option<int>("--limit") { Description = "Children shown per element.", DefaultValueFactory = _ => 50 };
        var json = CliOutput.JsonOption();

        var command = new Command("tree", "Print the UI element tree (read-only).");
        command.Options.Add(root);
        command.Options.Add(depth);
        command.Options.Add(view);
        command.Options.Add(process);
        command.Options.Add(limit);
        command.Options.Add(json);
        command.SetAction((parse, ct) => CliOutput.RunAsync("tree", (client, token) => RunAsync(client,
            new Settings(parse.GetValue(root), Math.Max(0, parse.GetValue(depth)), CliOutput.ParseView(parse.GetValue(view)),
                parse.GetValue(process), Math.Clamp(parse.GetValue(limit), 1, 5000), parse.GetValue(json)), token), ct));
        return command;
    }

    private static async Task<int> RunAsync(UixClient client, Settings settings, CancellationToken ct)
    {
        NodeSummary start;
        if (settings.Root is { } rootId)
        {
            var path = await client.TreeAncestorsAsync(rootId, settings.View, ct);
            start = path.Nodes[^1];
        }
        else
        {
            start = (await client.TreeRootsAsync(settings.View, ct)).Nodes[0];
        }

        var printer = new Printer(client, settings);
        printer.Print(start, 0);
        await printer.PrintChildrenAsync(start, 1, isDesktop: settings.Root is null, ct);
        return CliOutput.ExitOk;
    }

    private sealed record Settings(string? Root, int Depth, TreeView View, string? Process, int Limit, bool Json);

    private sealed class Printer(UixClient client, Settings settings)
    {
        public void Print(NodeSummary node, int level)
        {
            Console.Out.WriteLine(settings.Json
                ? $"{{\"depth\":{level},\"node\":{CliOutput.Json(node)}}}"
                : new string(' ', level * 2) + CliOutput.Describe(node));
        }

        public async Task PrintChildrenAsync(NodeSummary parent, int level, bool isDesktop, CancellationToken ct)
        {
            if (level > settings.Depth)
            {
                return;
            }

            // With --process the desktop level is filtered client-side, so it must not be truncated first.
            var filterByProcess = isDesktop && settings.Process is not null;
            TreeChildrenResult children;
            try
            {
                children = await client.TreeChildrenAsync(new TreeChildrenParams
                {
                    ElementId = parent.ElementId,
                    View = settings.View,
                    Limit = filterByProcess ? ProtocolLimits.MaxChildrenLimit : settings.Limit,
                }, ct);
            }
            catch (UixRpcException ex)
            {
                // e.g. AccessDenied for an elevated window or Timeout for a hung app: report and keep going.
                Note(level, CliOutput.Describe(ex), ex.Code);
                return;
            }

            var shown = 0;
            foreach (var child in children.Nodes)
            {
                if (isDesktop && settings.Process is { } process && !MatchesProcess(child, process))
                {
                    continue;
                }

                shown++;
                Print(child, level);
                await PrintChildrenAsync(child, level + 1, isDesktop: false, ct);
            }

            var hidden = children.Total - children.Nodes.Count;
            if (hidden > 0 && !settings.Json)
            {
                Console.Out.WriteLine($"{new string(' ', level * 2)}… {hidden} more (use --limit)");
            }

            if (isDesktop && settings.Process is not null && shown == 0)
            {
                Console.Error.WriteLine($"uix: no top-level window of process '{settings.Process}'");
            }
        }

        private void Note(int level, string message, int code)
        {
            if (settings.Json)
            {
                Console.Out.WriteLine($"{{\"depth\":{level},\"error\":{{\"code\":{code},\"message\":{CliOutput.Json(message)}}}}}");
            }
            else
            {
                Console.Out.WriteLine($"{new string(' ', level * 2)}! {message}");
            }
        }

        private static bool MatchesProcess(NodeSummary node, string process) =>
            node.Process is { } name &&
            (name.Equals(process, StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileNameWithoutExtension(name).Equals(process, StringComparison.OrdinalIgnoreCase));
    }
}
