using System.CommandLine;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary><c>uix snapshot</c> (SPEC-PHASE5 §5.7): the compact text snapshot of an element's subtree (<c>page.snapshot</c>).</summary>
internal static class SnapshotCommand
{
    public static Command Create()
    {
        var target = new Argument<string>("target") { Description = "Element id (e:42) or a selector that matches exactly one element (e.g. a window)." };
        var maxNodes = new Option<int?>("--max-nodes") { Description = $"Most nodes (1–{ProtocolLimits.MaxSnapshotNodes}, default {ProtocolLimits.DefaultSnapshotNodes})." };
        var maxChars = new Option<int?>("--max-chars")
        {
            Description = $"Longest text in characters ({ProtocolLimits.MinSnapshotChars}–{ProtocolLimits.MaxSnapshotChars}, default {ProtocolLimits.DefaultSnapshotChars}).",
        };
        var ocr = new Option<bool>("--ocr", "--include-ocr") { Description = "Also text found by OCR that no element names (ocr:line)." };
        var offscreen = new Option<bool>("--offscreen", "--include-offscreen") { Description = "Also elements that are not visible (scrolled away, hidden)." };
        var json = CliOutput.JsonOption();
        var pipe = CliOutput.PipeOption();

        var command = new Command(
            "snapshot",
            "Print a compact text view of an element's subtree for language models (page.snapshot): one line per node, interactive elements " +
            "with their e:N id. Exit 2 = the selector matches no or several elements.");
        command.Arguments.Add(target);
        foreach (var option in new Option[] { maxNodes, maxChars, ocr, offscreen, json, pipe })
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, ct) => CliOutput.RunAsync("snapshot", async (client, token) =>
        {
            var text = parse.GetValue(target)!;
            var asJson = parse.GetValue(json);
            var elementId = text;
            if (!ScreenshotCommand.ElementIdPattern().IsMatch(text))
            {
                (var resolved, var exit) = await ScreenshotCommand.ResolveSelectorAsync(client, text, asJson, token);
                if (resolved is null)
                {
                    return exit;
                }

                elementId = resolved;
            }

            var result = await client.PageSnapshotAsync(new PageSnapshotParams
            {
                ElementId = elementId,
                MaxNodes = parse.GetValue(maxNodes),
                MaxChars = parse.GetValue(maxChars),
                IncludeOcr = parse.GetValue(ocr) ? true : null,
                IncludeOffscreen = parse.GetValue(offscreen) ? true : null,
            }, token);
            if (asJson)
            {
                Console.Out.WriteLine(CliOutput.Json(result));
            }
            else
            {
                Console.Out.WriteLine(result.Text);
                foreach (var diagnostic in result.Diagnostics)
                {
                    Console.Error.WriteLine($"uix: {diagnostic.Severity.ToString().ToLowerInvariant()}: {diagnostic.Code}: {diagnostic.Message}");
                }
            }

            return CliOutput.ExitOk;
        }, ct, parse.GetValue(pipe)));
        return command;
    }
}
