using System.CommandLine;
using Uix.Daemon;
using Uix.Driver.Uia;
using Uix.Platform.Windows;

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
        var automation = new Option<string>("--automation")
        {
            Description = "UI Automation backend: uia3 (default, native COM) or uia2 (managed System.Windows.Automation).",
            DefaultValueFactory = _ => "uia3",
        };
        automation.AcceptOnlyFromAmong("uia3", "uia2");
        var command = new Command("daemon", "Run the Uix daemon in this session (foreground; Ctrl+C stops it).");
        command.Options.Add(background);
        command.Options.Add(automation);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var exit = await RunAsync(parseResult.GetValue(background), parseResult.GetValue(automation), cancellationToken);

            // Everything is released (log, pipe, discovery file, single-instance object): end without the DLL detach phase,
            // which a native thread stopped while holding a lock (e.g. a worker in UI Automation) can make spin forever.
            ProcessExit.TerminateCurrent(exit);
            return exit;
        });
        return command;
    }

    private static async Task<int> RunAsync(bool inBackground, string? automation, CancellationToken cancellationToken)
    {
        using var log = inBackground ? TextWriterLog.OpenFile(LogFilePath) : new TextWriterLog(Console.Error);
        try
        {
            var kind = automation == "uia2" ? UiaAutomationKind.Uia2 : UiaAutomationKind.Uia3;
            var exit = await DaemonHost.RunAsync(new DaemonHostOptions(log, Automation: kind), cancellationToken);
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
    }
}
