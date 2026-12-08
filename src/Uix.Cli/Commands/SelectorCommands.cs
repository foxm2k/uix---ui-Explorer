using System.CommandLine;
using System.Globalization;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary><c>uix validate</c> and <c>uix highlight</c> (SPEC F2, F6, F7).</summary>
internal static class SelectorCommands
{
    /// <summary>The selector is valid but matches nothing (like grep).</summary>
    public const int ExitNoMatch = 2;

    public static Command Validate()
    {
        var selector = new Argument<string>("selector") { Description = "Selector, e.g. 'window[process=\"notepad.exe\"] >> document'." };
        var timeout = new Option<int>("--timeout")
        {
            Description = $"Evaluation budget in ms (1–{ProtocolLimits.MaxValidateTimeoutMs}).",
            DefaultValueFactory = _ => ProtocolLimits.DefaultValidateTimeoutMs,
        };
        var max = new Option<int>("--max")
        {
            Description = $"Matches to list (1–{ProtocolLimits.MaxValidateMaxResults}); the count is always complete.",
            DefaultValueFactory = _ => ProtocolLimits.DefaultValidateMaxResults,
        };
        var highlight = new Option<bool>("--highlight") { Description = "Also highlight the first 50 matches on screen (3 s)." };
        var json = CliOutput.JsonOption();

        var command = new Command("validate", "Evaluate a selector: number of matches, candidates per segment, the matches (selector.validate). Exit 2 = no match.");
        command.Arguments.Add(selector);
        command.Options.Add(timeout);
        command.Options.Add(max);
        command.Options.Add(highlight);
        command.Options.Add(json);
        var pipe = CliOutput.PipeOption(); // S29b: also against a private daemon, like snapshot and the actions
        command.Options.Add(pipe);
        command.SetAction((parse, ct) => CliOutput.RunAsync("validate", async (client, token) =>
        {
            var text = parse.GetValue(selector)!;
            var asJson = parse.GetValue(json);
            if (!await CheckAsync(client, text, asJson, token))
            {
                return CliOutput.ExitError;
            }

            var result = await client.SelectorValidateAsync(new SelectorValidateParams
            {
                Text = text,
                TimeoutMs = parse.GetValue(timeout),
                MaxResults = parse.GetValue(max),
                Highlight = parse.GetValue(highlight) ? true : null,
            }, token);

            if (asJson)
            {
                Console.Out.WriteLine(CliOutput.Json(result));
            }
            else
            {
                PrintDiagnostics(text, result.Diagnostics);
                Console.Out.WriteLine($"{result.Count} match{(result.Count == 1 ? "" : "es")} in {result.DurationMs} ms" +
                                      (result.HighlightId is { } id ? $" (highlighted, {id})" : ""));
                var width = result.Segments.Count == 0 ? 0 : Math.Min(70, result.Segments.Max(s => s.Text.Length));
                foreach (var segment in result.Segments)
                {
                    Console.Out.WriteLine($"  {CliOutput.Truncate(segment.Text, 70).PadRight(width)}  → {segment.Candidates}");
                    foreach (var anchor in segment.Anchors ?? [])
                    {
                        // S12a: anchors found per spatial pseudo-class (summed over the contexts).
                        Console.Out.WriteLine($"    anchor {anchor.Index + 1}: {CliOutput.Truncate(anchor.Text, 60)} → {anchor.Candidates}");
                    }
                }

                foreach (var node in result.Matches)
                {
                    Console.Out.WriteLine(CliOutput.Describe(node));
                }

                if (result.Truncated)
                {
                    Console.Out.WriteLine($"… {result.Count - result.Matches.Count} more (use --max)");
                }
            }

            return result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? CliOutput.ExitError
                : result.Count == 0 ? ExitNoMatch
                : CliOutput.ExitOk;
        }, ct, parse.GetValue(pipe)));
        return command;
    }

    public static Command Highlight()
    {
        var selector = new Argument<string?>("selector")
        {
            Description = "Highlight the matches of this selector (first 50).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var elements = new Option<string[]>("--element") { Description = "Highlight this elementId (repeatable)." };
        var rects = new Option<string[]>("--rect") { Description = "Highlight this rectangle 'x,y,width,height' in physical pixels (repeatable)." };
        var color = new Option<string?>("--color") { Description = "Colour '#RRGGBB' (default blue)." };
        var label = new Option<string?>("--label") { Description = "Label for every target (default: role · name of elements)." };
        var duration = new Option<int>("--duration")
        {
            Description = $"How long the highlight stays, in ms (1–{ProtocolLimits.MaxHighlightDurationMs}).",
            DefaultValueFactory = _ => ProtocolLimits.DefaultHighlightDurationMs,
        };
        var clear = new Option<bool>("--clear") { Description = "Remove the current highlight instead." };
        var json = CliOutput.JsonOption();

        var command = new Command("highlight", "Highlight the matches of a selector, elements or rectangles on screen (highlight.show). Exit 2 = no match.");
        command.Arguments.Add(selector);
        foreach (var option in new Option[] { elements, rects, color, label, duration, clear, json })
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, ct) => CliOutput.RunAsync("highlight", async (client, token) =>
        {
            var text = parse.GetValue(selector);
            var ids = parse.GetValue(elements) ?? [];
            var boxes = parse.GetValue(rects) ?? [];
            if (parse.GetValue(clear))
            {
                await client.HighlightClearAsync(cancellationToken: token);
                Console.Out.WriteLine(parse.GetValue(json) ? "{}" : "highlight cleared");
                return CliOutput.ExitOk;
            }

            if ((text is null) == (ids.Length == 0 && boxes.Length == 0))
            {
                Console.Error.WriteLine("uix: give either a selector or --element/--rect targets (or --clear).");
                return CliOutput.ExitError;
            }

            var targets = new List<HighlightTarget>();
            var total = 0;
            if (text is not null)
            {
                if (!await CheckAsync(client, text, parse.GetValue(json), token))
                {
                    return CliOutput.ExitError;
                }

                var result = await client.SelectorValidateAsync(
                    new SelectorValidateParams { Text = text, MaxResults = ProtocolLimits.MaxHighlightTargets }, token);
                PrintDiagnostics(text, result.Diagnostics);
                if (result.Count == 0)
                {
                    Console.Error.WriteLine("uix: the selector matches nothing");
                    return ExitNoMatch;
                }

                total = result.Count;
                targets.AddRange(result.Matches.Select(m => new HighlightTarget { ElementId = m.ElementId }));
            }
            else
            {
                targets.AddRange(ids.Select(id => new HighlightTarget { ElementId = id }));
                foreach (var box in boxes)
                {
                    if (ParseRect(box) is not { } rect)
                    {
                        Console.Error.WriteLine($"uix: --rect '{box}' is invalid; expected x,y,width,height.");
                        return CliOutput.ExitError;
                    }

                    targets.Add(new HighlightTarget { Rect = rect });
                }

                total = targets.Count;
            }

            var shown = await client.HighlightShowAsync(new HighlightShowParams
            {
                Targets = targets,
                Color = parse.GetValue(color),
                Label = parse.GetValue(label),
                DurationMs = parse.GetValue(duration),
            }, token);

            if (parse.GetValue(json))
            {
                Console.Out.WriteLine(CliOutput.Json(shown));
            }
            else
            {
                var more = total > targets.Count ? $" (first {targets.Count} of {total} matches)" : "";
                Console.Out.WriteLine($"highlighted {targets.Count} target(s){more} for {parse.GetValue(duration)} ms ({shown.HighlightId})");
            }

            return CliOutput.ExitOk;
        }, ct));
        return command;
    }

    public static Command Generate()
    {
        var id = new Argument<string>("elementId") { Description = "Element id from pick/tree/validate output, e.g. e:42." };
        var model = new Option<bool>("--model") { Description = "Also print the model: every ancestor segment and attribute, [x] = used." };
        var json = CliOutput.JsonOption();
        var command = new Command("generate", "Generate a robust selector for an element (selector.generate). Exit 2 = not unique.");
        command.Arguments.Add(id);
        command.Options.Add(model);
        command.Options.Add(json);
        var pipe = CliOutput.PipeOption(); // S29b
        command.Options.Add(pipe);
        command.SetAction((parse, ct) => CliOutput.RunAsync("generate", async (client, token) =>
        {
            var result = await client.SelectorGenerateAsync(parse.GetValue(id)!, token);
            if (parse.GetValue(json))
            {
                Console.Out.WriteLine(CliOutput.Json(result));
                return result.Unique ? CliOutput.ExitOk : ExitNoMatch;
            }

            Console.Out.WriteLine(result.Text);
            if (!result.Unique)
            {
                Console.Error.WriteLine("uix: warning: the selector is not unique (it matches more than this element)");
            }

            foreach (var alternative in result.Alternatives)
            {
                Console.Out.WriteLine($"  alternative: {alternative}");
            }

            if (parse.GetValue(model))
            {
                foreach (var segment in result.Model.Segments)
                {
                    var attributes = string.Join("  ", segment.Attributes.Select(a =>
                        $"{(a.Included ? "[x]" : "[ ]")} {a.Key}={CliOutput.Truncate(a.Value, 40)}{(a.Volatile == true ? " (volatile)" : "")}"));
                    var nth = segment.Nth is { } n ? $" :nth({n})" : "";
                    Console.Out.WriteLine($"  {(segment.Included ? "[x]" : "[ ]")} {segment.Role}{nth}  {segment.ElementId}  {attributes}");
                }
            }

            return result.Unique ? CliOutput.ExitOk : ExitNoMatch;
        }, ct, parse.GetValue(pipe)));
        return command;
    }

    /// <summary><c>selector.parse</c> first: errors are printed with their position (exit 1), warnings come with the result.</summary>
    internal static async Task<bool> CheckAsync(UixClient client, string text, bool json, CancellationToken token)
    {
        var parsed = await client.SelectorParseAsync(text, token);
        if (parsed.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error))
        {
            return true;
        }

        if (json)
        {
            Console.Out.WriteLine(CliOutput.Json(parsed));
        }

        PrintDiagnostics(text, parsed.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray());
        return false;
    }

    /// <summary>Prints each diagnostic with a caret line under the selector (stderr).</summary>
    internal static void PrintDiagnostics(string text, IReadOnlyList<Diagnostic> diagnostics)
    {
        // Same length as the text, so the caret positions stay right.
        var shown = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

        foreach (var d in diagnostics)
        {
            var severity = d.Severity == DiagnosticSeverity.Error ? "error" : "warning";
            Console.Error.WriteLine($"uix: {severity} {d.Code} at {d.Start}: {d.Message}");
            Console.Error.WriteLine($"  {shown}");
            Console.Error.WriteLine($"  {new string(' ', Math.Clamp(d.Start, 0, shown.Length))}{new string('^', Math.Max(1, d.End - d.Start))}");
        }
    }

    internal static Rect? ParseRect(string value)
    {
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4)
        {
            return null;
        }

        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Rect(numbers[0], numbers[1], numbers[2], numbers[3]);
    }
}
