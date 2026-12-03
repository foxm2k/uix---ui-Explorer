using System.CommandLine;
using System.Diagnostics;
using Uix.Client;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Driver.Uia;
using Uix.Platform.Windows;

namespace Uix.Cli.Commands;

internal static class DaemonCommand
{
    /// <summary>Invalid start options (e.g. <c>--allow-actions</c> without an allowlist, an invalid policy).</summary>
    public const int ExitInvalidOptions = 2;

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
        var allowActions = new Option<bool>("--allow-actions")
        {
            Description = "Enable action.* (click, type, …) for the processes on the allowlist. Without it the daemon is read-only.",
        };
        var allowProcess = new Option<string[]>("--allow-process")
        {
            Description = "Process that actions may target: image name (app.exe) or full path; 'app.exe!' confirms a guarded process. Repeatable.",
            AllowMultipleArgumentsPerToken = false,
        };
        var policy = new Option<string>("--policy")
        {
            Description = "Policy file with only the 'actions' section (instead of %LOCALAPPDATA%\\Uix\\config.json).",
        };
        var noHardware = new Option<bool>("--no-hardware") { Description = "Allow only semantic actions (no SendInput)." };
        var allowSensitive = new Option<bool>("--allow-sensitive-input") { Description = "Allow typing into sensitive fields (passwords)." };
        var auditLog = new Option<string>("--audit-log") { Description = "Audit log file (default %LOCALAPPDATA%\\Uix\\logs\\actions.log)." };
        var noFlash = new Option<bool>("--no-action-flash") { Description = "Do not flash a highlight on the target before an action." };
        var replace = new Option<bool>("--replace") { Description = "Ask a daemon already running on the pipe to shut down and take over." };
        var exitWith = new Option<int?>("--exit-with") { Description = "End the daemon when the process with this id ends." };
        var pipe = new Option<string>("--pipe") { Description = "Private pipe name (no discovery file; clients must name it too)." };

        var command = new Command("daemon", "Run the Uix daemon in this session (foreground; Ctrl+C stops it).");
        foreach (var option in new Option[] { background, automation, allowActions, allowProcess, policy, noHardware, allowSensitive, auditLog, noFlash, replace, exitWith, pipe })
        {
            command.Options.Add(option);
        }

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var start = new ActionStartOptions
            {
                AllowActions = parseResult.GetValue(allowActions),
                AllowProcesses = parseResult.GetValue(allowProcess) ?? [],
                PolicyFile = parseResult.GetValue(policy),
                NoHardware = parseResult.GetValue(noHardware),
                AllowSensitiveInput = parseResult.GetValue(allowSensitive),
                AuditLog = parseResult.GetValue(auditLog),
                NoActionFlash = parseResult.GetValue(noFlash),
            };
            var exit = await RunAsync(
                parseResult.GetValue(background), parseResult.GetValue(automation), start, parseResult.GetValue(replace), parseResult.GetValue(exitWith),
                parseResult.GetValue(pipe), cancellationToken);

            // Everything is released (log, pipe, discovery file, single-instance object): end without the DLL detach phase,
            // which a native thread stopped while holding a lock (e.g. a worker in UI Automation) can make spin forever.
            ProcessExit.TerminateCurrent(exit);
            return exit;
        });
        return command;
    }

    private static async Task<int> RunAsync(
        bool inBackground, string? automation, ActionStartOptions start, bool replace, int? exitWith, string? pipe, CancellationToken cancellationToken)
    {
        using var log = inBackground ? TextWriterLog.OpenFile(LogFilePath) : new TextWriterLog(Console.Error);
        ActionPolicy actions;
        try
        {
            actions = ActionPolicyLoader.Load(start);
        }
        catch (ActionPolicyException ex)
        {
            return Invalid($"invalid action policy: {ex.Message}");
        }

        int Invalid(string message)
        {
            log.Error(message);
            if (inBackground)
            {
                Console.Error.WriteLine($"uix daemon: {message}");
            }

            return ExitInvalidOptions;
        }

        if (pipe is { Length: 0 } || pipe?.IndexOfAny(['\\', '/']) >= 0)
        {
            return Invalid("--pipe: give a plain pipe name without \\\\.\\pipe\\");
        }

        if (string.Equals(pipe, Protocol.ProtocolInfo.CurrentPipeName, StringComparison.OrdinalIgnoreCase))
        {
            pipe = null; // the session pipe: same single-instance object and discovery file as without --pipe
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Process? watched = null;
        if (exitWith is { } watchedPid)
        {
            try
            {
                watched = Process.GetProcessById(watchedPid);
            }
            catch (ArgumentException)
            {
                return Invalid($"--exit-with: no process with id {watchedPid}");
            }

            _ = watched.WaitForExitAsync(lifetime.Token).ContinueWith(
                t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        log.Info($"process {watchedPid} ended (--exit-with): stopping");
                        lifetime.Cancel();
                    }
                },
                TaskScheduler.Default);
        }

        try
        {
            var kind = automation == "uia2" ? UiaAutomationKind.Uia2 : UiaAutomationKind.Uia3;
            Func<CancellationToken, Task>? shutdownRunning = replace ? ct => ShutdownRunningAsync(pipe, ct) : null;
            var exit = await DaemonHost.RunAsync(
                new DaemonHostOptions(log, PipeName: pipe, Automation: kind, Actions: actions, ShutdownRunning: shutdownRunning), lifetime.Token);
            if (exit == DaemonHost.ExitAlreadyRunning && !inBackground)
            {
                Console.Error.WriteLine("A Uix daemon is already running. Use 'uix status' or 'uix stop' (or --replace).");
            }

            return exit;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return DaemonHost.ExitOk;
        }
        catch (Exception ex)
        {
            log.Error($"daemon crashed: {ex}");
            return 1;
        }
        finally
        {
            watched?.Dispose();
        }
    }

    private static async Task ShutdownRunningAsync(string? pipe, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await UixClient.ConnectAsync(
                new UixClientOptions
                {
                    ClientName = "uix-cli/daemon --replace",
                    AutoStart = false,
                    PipeName = pipe ?? Protocol.ProtocolInfo.CurrentPipeName,
                    ConnectTimeout = TimeSpan.FromSeconds(2),
                },
                cancellationToken);
            await client.ShutdownAsync(cancellationToken);
        }
        catch (DaemonNotRunningException)
        {
            // It is just ending, or hangs without listening: the host waits for the single-instance object either way.
        }
    }
}
