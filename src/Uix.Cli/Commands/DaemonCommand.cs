using System.CommandLine;
using Uix.Daemon;

namespace Uix.Cli.Commands;

internal static class DaemonCommand
{
    public static readonly string LogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "logs", "daemon.log");

    public static Command Create()
    {
        var background = new Option<bool>("--background")
        {
            Description = $"Run without console output and log to {LogFilePath} (used by auto-start).",
        };
        var command = new Command("daemon", "Run the Uix daemon in this session (foreground; Ctrl+C stops it).");
        command.Options.Add(background);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var inBackground = parseResult.GetValue(background);
            using var log = inBackground ? TextWriterLog.OpenFile(LogFilePath) : new TextWriterLog(Console.Error);
            try
            {
                var exit = await DaemonHost.RunAsync(new DaemonHostOptions(log), cancellationToken);
                if (exit == DaemonHost.ExitAlreadyRunning && !inBackground)
                {
                    Console.Error.WriteLine("A Uix daemon is already running. Use 'uix status' or 'uix stop'.");
                }

                return exit;
            }
            catch (Exception ex)
            {
                log.Error($"daemon crashed: {ex}");
                return 1;
            }
        });
        return command;
    }
}
