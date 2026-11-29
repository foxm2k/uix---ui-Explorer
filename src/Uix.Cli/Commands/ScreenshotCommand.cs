using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary><c>uix screenshot</c> (SPEC-PHASE2 §3.3): an element, a selector's single match or a rectangle as PNG file.</summary>
internal static partial class ScreenshotCommand
{
    public static Command Create()
    {
        var target = new Argument<string?>("target")
        {
            Description = "Element id (e:42) or a selector that matches exactly one element.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var rect = new Option<string?>("--rect") { Description = "Capture this rectangle 'x,y,width,height' in physical pixels instead." };
        var output = new Option<string>("--out", "-o")
        {
            Description = "PNG file to write, or '-' for the PNG bytes on stdout.",
            Required = true,
        };
        var padding = new Option<int?>("--padding") { Description = $"Pixels added on every side (0–{ProtocolLimits.MaxScreenshotPadding})." };
        var maxDimension = new Option<int?>("--max-dimension")
        {
            Description = $"Scale down so the longest edge is at most this many pixels ({ProtocolLimits.MinScreenshotDimension}–{ProtocolLimits.MaxScreenshotDimension}).",
        };
        var json = CliOutput.JsonOption();

        var command = new Command(
            "screenshot",
            "Capture an element or rectangle as PNG, as the user sees it (element.screenshot). Exit 2 = the selector matches no or several elements.");
        command.Arguments.Add(target);
        foreach (var option in new Option[] { rect, output, padding, maxDimension, json })
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, ct) => CliOutput.RunAsync("screenshot", async (client, token) =>
        {
            var text = parse.GetValue(target);
            var box = parse.GetValue(rect);
            var path = parse.GetValue(output)!;
            var asJson = parse.GetValue(json);
            if ((text is null) == (box is null))
            {
                Console.Error.WriteLine("uix: give either an element id / selector or --rect.");
                return CliOutput.ExitError;
            }

            var request = new ElementScreenshotParams { Padding = parse.GetValue(padding), MaxDimension = parse.GetValue(maxDimension) };
            if (box is not null)
            {
                if (SelectorCommands.ParseRect(box) is not { } r)
                {
                    Console.Error.WriteLine($"uix: --rect '{box}' is invalid; expected x,y,width,height.");
                    return CliOutput.ExitError;
                }

                request = request with { Rect = r };
            }
            else if (ElementIdPattern().IsMatch(text!))
            {
                request = request with { ElementId = text };
            }
            else
            {
                var (elementId, exit) = await ResolveSelectorAsync(client, text!, asJson, token);
                if (elementId is null)
                {
                    return exit;
                }

                request = request with { ElementId = elementId };
            }

            var result = await client.ElementScreenshotAsync(request, token);
            var png = Convert.FromBase64String(result.Data);
            var toStdout = path == "-";
            if (toStdout)
            {
                await using var stdout = Console.OpenStandardOutput();
                await stdout.WriteAsync(png, token);
            }
            else
            {
                await File.WriteAllBytesAsync(path, png, token);
            }

            var info = Console.Error;
            if (asJson && !toStdout)
            {
                Console.Out.WriteLine(CliOutput.Json(new ScreenshotOutput
                {
                    Path = Path.GetFullPath(path),
                    MimeType = result.MimeType,
                    Width = result.Width,
                    Height = result.Height,
                    Rect = result.Rect,
                    Scale = result.Scale,
                    Occluded = result.Occluded,
                }));
            }
            else
            {
                var r = result.Rect;
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"wrote {(toStdout ? "stdout" : path)} ({result.Width}x{result.Height}, rect={r.X},{r.Y},{r.Width},{r.Height}, scale={result.Scale})");
                (toStdout ? info : Console.Out).WriteLine(line);
            }

            if (result.Occluded == true)
            {
                info.WriteLine("uix: warning: occluded: another window covers part of the element; the image shows what is on top.");
            }

            return CliOutput.ExitOk;
        }, ct));
        return command;
    }

    /// <summary>
    /// The selector's single match; otherwise prints why and returns no id with the exit code: 1 for a syntax or semantic
    /// error (like <c>uix validate</c>), 2 for no or several matches.
    /// </summary>
    private static async Task<(string? ElementId, int Exit)> ResolveSelectorAsync(UixClient client, string text, bool json, CancellationToken token)
    {
        if (!await SelectorCommands.CheckAsync(client, text, json, token))
        {
            return (null, CliOutput.ExitError);
        }

        var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = text, MaxResults = 2 }, token);
        SelectorCommands.PrintDiagnostics(text, result.Diagnostics);
        if (result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return (null, CliOutput.ExitError);
        }

        switch (result.Count)
        {
            case 0:
                Console.Error.WriteLine("uix: the selector matches nothing");
                return (null, SelectorCommands.ExitNoMatch);
            case > 1:
                Console.Error.WriteLine($"uix: the selector matches {result.Count} elements; refine it (e.g. with :nth(n)) or pass an element id");
                return (null, SelectorCommands.ExitNoMatch);
            default:
                return (result.Matches[0].ElementId, CliOutput.ExitOk);
        }
    }

    [GeneratedRegex(@"^e:\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex ElementIdPattern();

    /// <summary><c>--json</c> line: the result without the image data, plus the written file.</summary>
    private sealed record ScreenshotOutput
    {
        public required string Path { get; init; }

        public required string MimeType { get; init; }

        public required int Width { get; init; }

        public required int Height { get; init; }

        public required Rect Rect { get; init; }

        public required double Scale { get; init; }

        public bool? Occluded { get; init; }
    }
}
