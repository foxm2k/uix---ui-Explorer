using System.CommandLine;
using System.Text;
using Uix.Cli.Commands;

// S28: debug alias of the native host (SPEC-PHASE6 §4.1). Checked before anything touches the console: stdout carries only frames.
if (args.Length > 0 && args[0] == "native-host")
{
    return await Uix.NativeHost.NativeHostProgram.RunAsync(args[1..], CancellationToken.None);
}

Console.OutputEncoding = Encoding.UTF8;

var root = new RootCommand("Uix – UI explorer & selector daemon");
root.Subcommands.Add(DaemonCommand.Create());
root.Subcommands.Add(PickCommand.Create());
root.Subcommands.Add(TreeCommand.Create());
root.Subcommands.Add(ElementCommands.Path());
root.Subcommands.Add(ElementCommands.Props());
root.Subcommands.Add(ElementCommands.At());
root.Subcommands.Add(SelectorCommands.Validate());
root.Subcommands.Add(SelectorCommands.Highlight());
root.Subcommands.Add(SelectorCommands.Generate());
root.Subcommands.Add(ScreenshotCommand.Create());
root.Subcommands.Add(SnapshotCommand.Create());
foreach (var action in ActionCommands.All())
{
    root.Subcommands.Add(action);
}

root.Subcommands.Add(StatusCommand.Create());
root.Subcommands.Add(StopCommand.Create());
root.Subcommands.Add(McpCommand.Create());
root.Subcommands.Add(ExtCommand.Create());

// No response files: "uix type <selector> @text" must type "@text", never read (or name) a file of that name (invariant 19).
var parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
if (parse.Errors.Count > 0 && ActionCommands.HidesParseErrors(parse.CommandResult.Command))
{
    // The parser's messages quote the offending tokens, which may be parts of the text.
    Console.Error.WriteLine(ActionCommands.RedactedParseError(parse.CommandResult.Command));
    return 1;
}

return await parse.InvokeAsync();
