using System.CommandLine;
using System.Text.Json;
using StreamJsonRpc;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary>Shared formatting, options and error handling of the read-only CLI commands.</summary>
internal static class CliOutput
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitInterrupted = 130;

    /// <summary><c>--pipe</c> of read-only commands: a private daemon (<c>uix daemon --pipe NAME</c>), never auto-started.</summary>
    public static Option<string?> PipeOption() =>
        new("--pipe") { Description = "Private pipe of a daemon started with 'uix daemon --pipe NAME' (no auto-start)." };

    public static Option<bool> JsonOption() =>
        new("--json") { Description = "Machine-readable output: one compact JSON object per line (NDJSON)." };

    public static Option<string> ViewOption() =>
        new Option<string>("--view") { Description = "Tree view: control (default), raw or content.", DefaultValueFactory = _ => "control" }
            .AcceptOnlyFromAmong("control", "raw", "content");

    public static TreeView ParseView(string? view) => view switch
    {
        "raw" => TreeView.Raw,
        "content" => TreeView.Content,
        _ => TreeView.Control,
    };

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, UixJson.Options);

    /// <summary>One-line description: <c>role "name" aid=… class=… @x,y wxh process[pid] e:N</c>.</summary>
    public static string Describe(NodeSummary n)
    {
        // Elements of other drivers carry their tech (SPEC-PHASE3 §10): cdp:button "OK" …
        var parts = new List<string> { string.Equals(n.Tech, "uia", StringComparison.OrdinalIgnoreCase) ? n.Role : $"{n.Tech}:{n.Role}" };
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
            parts.Add($"class={Truncate(cls, 40)}");
        }

        if (n.Rect is { } r)
        {
            parts.Add($"@{r.X},{r.Y} {r.Width}x{r.Height}");
        }

        if (n.IsOffscreen)
        {
            parts.Add("offscreen");
        }

        parts.Add($"{n.Process ?? "?"}[{n.Pid}]");
        parts.Add(n.ElementId);
        return string.Join("  ", parts);
    }

    public static string Truncate(string value, int max)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length <= max ? value : value[..(max - 1)] + "…";
    }

    /// <summary>Protocol error name for display, e.g. <c>ElementStale</c>.</summary>
    public static string ErrorName(int code) => code switch
    {
        UixErrorCodes.InvalidParams => "InvalidParams",
        UixErrorCodes.SelectorSyntax => "SelectorSyntax",
        UixErrorCodes.ElementStale => "ElementStale",
        UixErrorCodes.Timeout => "Timeout",
        UixErrorCodes.AccessDenied => "AccessDenied",
        UixErrorCodes.PickerBusy => "PickerBusy",
        UixErrorCodes.NotFound => "NotFound",
        UixErrorCodes.UnsupportedTech => "UnsupportedTech",
        UixErrorCodes.NotCapturable => "NotCapturable",
        _ => ProtocolMethods.ErrorCodes.FirstOrDefault(e => e.Value == code).Key ?? $"error {code}",
    };

    public static string Describe(UixRpcException ex) => $"{ErrorName(ex.Code)}: {ex.Message}";

    /// <summary>Connects, runs <paramref name="body"/> and turns the usual failures into a message and exit code 1.</summary>
    /// <param name="pipe">Private pipe (<c>--pipe</c>, no auto-start); <c>null</c> = the session's daemon, started if needed.</param>
    public static async Task<int> RunAsync(string command, Func<UixClient, CancellationToken, Task<int>> body, CancellationToken cancellationToken, string? pipe = null)
    {
        try
        {
            await using var client = await ClientFactory.ConnectAsync(command, autoStart: true, cancellationToken, pipe);
            return await body(client, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("uix: interrupted");
            return ExitInterrupted;
        }
        catch (UixRpcException ex)
        {
            Console.Error.WriteLine($"uix: {Describe(ex)}");
            return ExitError;
        }
        catch (Exception ex) when (ex is DaemonNotRunningException or IOException or ConnectionLostException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"uix: {ex.Message}");
            return ExitError;
        }
    }
}
