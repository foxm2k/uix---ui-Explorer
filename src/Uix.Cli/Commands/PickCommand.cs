using System.CommandLine;
using System.Text.Json;
using StreamJsonRpc;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

internal static class PickCommand
{
    public const int ExitPicked = 0;
    public const int ExitError = 1;
    public const int ExitCancelled = 2;
    public const int ExitInterrupted = 130;

    private static readonly JsonSerializerOptions s_pretty = new(UixJson.Options) { WriteIndented = true };

    public static Command Create()
    {
        var json = new Option<bool>("--json") { Description = "Print every notification as one JSON line (NDJSON) instead of text." };
        var tech = new Option<string?>("--tech") { Description = "Preferred driver while hovering (e.g. cdp, msaa; Java windows show Java elements anyway); where it has nothing, the UIA element is shown." };
        var command = new Command("pick", "Start the live picker: hover to highlight, click to pick, Esc to cancel, F2 to pause 3 s (e.g. to open a menu).");
        command.Options.Add(json);
        command.Options.Add(tech);
        command.SetAction((parseResult, cancellationToken) => RunAsync(parseResult.GetValue(json), parseResult.GetValue(tech), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(bool json, string? tech, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await ClientFactory.ConnectAsync("pick", autoStart: true, cancellationToken);
            var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var output = new Lock();

            client.PickerHover += n => Print(output, json, "hover", n, () => "  hover   " + CliOutput.Describe(n.Node));
            client.PickerPicked += n =>
            {
                Print(output, json, "picked", n, () => "picked:   " + CliOutput.Describe(n.Node) + Environment.NewLine +
                                                     "path:     " + DescribePath(n.Ancestors) + Environment.NewLine +
                                                     "selector: " + DescribeSelector(n) + Environment.NewLine +
                                                     JsonSerializer.Serialize(n.Node, s_pretty));
                done.TrySetResult(ExitPicked);
            };
            client.PickerPaused += n => Print(output, json, "paused", n,
                () => $"  paused  {n.DurationMs / 1000.0:0.#} s (F2) – clicks go to the app now, e.g. to open a menu; picking resumes afterwards");
            client.PickerCancelled += n =>
            {
                Print(output, json, "cancelled", n, () => $"cancelled ({n.Reason.ToString().ToLowerInvariant()})");
                done.TrySetResult(ExitCancelled);
            };
            _ = client.Completion.ContinueWith(_ =>
            {
                if (done.TrySetResult(ExitError))
                {
                    Console.Error.WriteLine("uix: connection to the daemon was lost");
                }
            }, TaskScheduler.Default);

            await client.PickerStartAsync(tech, cancellationToken);
            if (!json)
            {
                Console.Error.WriteLine($"uix: picker active (daemon {client.Server.ServerVersion}) – hover to highlight, click to pick, F2 to pause 3 s, Esc to cancel, Ctrl+C to quit.");
            }

            // Ctrl+C: we simply drop the connection; the daemon must then cancel the picker on its own (safety rule).
            return await done.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("uix: interrupted");
            return ExitInterrupted;
        }
        catch (Client.UixRpcException ex)
        {
            Console.Error.WriteLine($"uix: {CliOutput.Describe(ex)}");
            return ExitError;
        }
        catch (Exception ex) when (ex is Client.DaemonNotRunningException or IOException or ConnectionLostException)
        {
            Console.Error.WriteLine($"uix: {ex.Message}");
            return ExitError;
        }
    }

    private static void Print<T>(Lock gate, bool json, string kind, T notification, Func<string> text)
    {
        lock (gate)
        {
            Console.Out.WriteLine(json
                ? $"{{\"event\":\"{kind}\",\"data\":{JsonSerializer.Serialize(notification, UixJson.Options)}}}"
                : text());
            Console.Out.Flush();
        }
    }

    internal static string DescribeSelector(PickerPickedNotification picked) => picked.Selector switch
    {
        null => "(could not be generated in time; use 'uix generate <elementId>')",
        var text when picked.Unique == false => text + "   (not unique)",
        var text => text,
    };

    /// <summary><c>window "App" &gt; pane &gt; button "OK"</c> (without the desktop).</summary>
    internal static string DescribePath(IReadOnlyList<NodeSummary> path) =>
        path.Count == 0
            ? "(unknown)"
            : string.Join(" > ", path.Skip(path.Count > 1 ? 1 : 0)
                .Select(n => n.Name is { } name ? $"{n.Role} \"{CliOutput.Truncate(name, 30)}\"" : n.Role));
}
