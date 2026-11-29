using System.CommandLine;
using System.Text;
using Uix.Cli.Commands;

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
root.Subcommands.Add(StatusCommand.Create());
root.Subcommands.Add(StopCommand.Create());
root.Subcommands.Add(McpCommand.Create());

return await root.Parse(args).InvokeAsync();
