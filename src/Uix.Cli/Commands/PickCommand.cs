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
        var command = new Command("pick", "Start the live picker: hover to highlight, click to pick, Esc to cancel.");
        command.Options.Add(json);
        command.SetAction((parseResult, cancellationToken) => RunAsync(parseResult.GetValue(json), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(bool json, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await ClientFactory.ConnectAsync("pick", autoStart: true, cancellationToken);
            var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var output = new Lock();

            client.PickerHover += n => Print(output, json, "hover", n, () => "  hover   " + Describe(n.Node));
            client.PickerPicked += n =>
            {
                Print(output, json, "picked", n, () => "picked:  " + Describe(n.Node) + Environment.NewLine +
                                                     JsonSerializer.Serialize(n.Node, s_pretty));
                done.TrySetResult(ExitPicked);
            };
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

            await client.PickerStartAsync(cancellationToken);
            if (!json)
            {
                Console.Error.WriteLine($"uix: picker active (daemon {client.Server.ServerVersion}) – hover to highlight, click to pick, Esc to cancel, Ctrl+C to quit.");
            }

            // Ctrl+C: we simply drop the connection; the daemon must then cancel the picker on its own (safety rule).
            return await done.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("uix: interrupted");
            return ExitInterrupted;
        }
        catch (RemoteInvocationException ex) when (ex.ErrorCode == UixErrorCodes.PickerBusy)
        {
            Console.Error.WriteLine($"uix: {ex.Message}");
            return ExitError;
        }
        catch (Exception ex) when (ex is Client.DaemonNotRunningException or RemoteInvocationException or IOException)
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

    internal static string Describe(NodeSummary n)
    {
        var parts = new List<string> { n.Role.PadRight(10) };
        if (n.Name is { } name)
        {
            parts.Add($"\"{Truncate(name, 50)}\"");
        }

        if (n.AutomationId is { } aid)
        {
            parts.Add($"aid={aid}");
        }

        if (n.ClassName is { } cls)
        {
            parts.Add($"class={cls}");
        }

        if (n.Rect is { } r)
        {
            parts.Add($"@{r.X},{r.Y} {r.Width}x{r.Height}");
        }

        parts.Add($"{n.Process ?? "?"}[{n.Pid}]");
        parts.Add(n.ElementId);
        return string.Join("  ", parts);
    }

    private static string Truncate(string value, int max)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length <= max ? value : value[..(max - 1)] + "…";
    }
}
