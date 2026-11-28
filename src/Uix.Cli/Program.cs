using System.CommandLine;
using System.Text;
using Uix.Cli.Commands;

Console.OutputEncoding = Encoding.UTF8;

var root = new RootCommand("Uix – UI explorer & selector daemon");
root.Subcommands.Add(DaemonCommand.Create());
root.Subcommands.Add(PickCommand.Create());
root.Subcommands.Add(StatusCommand.Create());
root.Subcommands.Add(StopCommand.Create());

return await root.Parse(args).InvokeAsync();
