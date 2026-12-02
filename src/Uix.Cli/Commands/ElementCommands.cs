using System.CommandLine;

namespace Uix.Cli.Commands;

/// <summary><c>uix path</c>, <c>uix props</c>, <c>uix at</c>: read-only element queries.</summary>
internal static class ElementCommands
{
    public static Command Path()
    {
        var id = new Argument<string>("elementId") { Description = "Element id from pick/tree output, e.g. e:42." };
        var view = CliOutput.ViewOption();
        var json = CliOutput.JsonOption();
        var command = new Command("path", "Print the path from the desktop down to an element (tree.ancestors).");
        command.Arguments.Add(id);
        command.Options.Add(view);
        command.Options.Add(json);
        command.SetAction((parse, ct) => CliOutput.RunAsync("path", async (client, token) =>
        {
            var result = await client.TreeAncestorsAsync(parse.GetValue(id)!, CliOutput.ParseView(parse.GetValue(view)), token);
            for (var i = 0; i < result.Nodes.Count; i++)
            {
                var node = result.Nodes[i];
                Console.Out.WriteLine(parse.GetValue(json)
                    ? $"{{\"depth\":{i},\"node\":{CliOutput.Json(node)}}}"
                    : new string(' ', i * 2) + CliOutput.Describe(node));
            }

            return CliOutput.ExitOk;
        }, ct));
        return command;
    }

    public static Command Props()
    {
        var id = new Argument<string>("elementId") { Description = "Element id from pick/tree output, e.g. e:42." };
        var json = CliOutput.JsonOption();
        var command = new Command("props", "Print all properties and supported patterns of an element (element.properties).");
        command.Arguments.Add(id);
        command.Options.Add(json);
        command.SetAction((parse, ct) => CliOutput.RunAsync("props", async (client, token) =>
        {
            var result = await client.ElementPropertiesAsync(parse.GetValue(id)!, token);
            if (parse.GetValue(json))
            {
                Console.Out.WriteLine(CliOutput.Json(result));
                return CliOutput.ExitOk;
            }

            var width = result.Properties.Count == 0 ? 0 : Math.Min(40, result.Properties.Max(p => p.Name.Length));
            foreach (var property in result.Properties)
            {
                Console.Out.WriteLine($"{property.Name.PadRight(width)}  {CliOutput.Truncate(property.Value ?? "", 120)}");
            }

            Console.Out.WriteLine();
            Console.Out.WriteLine($"patterns: {(result.Patterns.Count == 0 ? "(none)" : string.Join(", ", result.Patterns))}");
            return CliOutput.ExitOk;
        }, ct));
        return command;
    }

    public static Command At()
    {
        var x = new Argument<int>("x") { Description = "Physical screen x." };
        var y = new Argument<int>("y") { Description = "Physical screen y." };
        var json = CliOutput.JsonOption();
        var tech = new Option<string?>("--tech") { Description = "Only an element of this driver (e.g. cdp, msaa, java); default: UIA or the driver that owns the window." };
        var command = new Command("at", "Print the element at a physical screen point (element.fromPoint), without hooks.");
        command.Arguments.Add(x);
        command.Arguments.Add(y);
        command.Options.Add(json);
        command.Options.Add(tech);
        command.SetAction((parse, ct) => CliOutput.RunAsync("at", async (client, token) =>
        {
            var result = await client.ElementFromPointAsync(parse.GetValue(x), parse.GetValue(y), parse.GetValue(tech), token);
            Console.Out.WriteLine(parse.GetValue(json) ? CliOutput.Json(result) : CliOutput.Describe(result.Node));
            return CliOutput.ExitOk;
        }, ct));
        return command;
    }
}
