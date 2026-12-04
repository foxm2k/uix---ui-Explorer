using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamJsonRpc;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Cli.Commands;

/// <summary>
/// <c>uix click/type/send-keys/invoke/select/focus</c> (SPEC-PHASE4 §8): one <c>action.*</c> call against a running daemon.
/// <list type="bullet">
/// <item>Never starts a daemon (also not for <c>--dry-run</c>): actions need one that the user started with
/// <c>--allow-actions</c>; a missing daemon is an error with the start command.</item>
/// <item>Exit codes: 0 executed (or a dry run without policy violation), 1 error, 2 <c>NotActionable</c>, 4 <c>ActionsDisabled</c>/
/// <c>ActionDenied</c>/<c>AccessDenied</c> or a dry run with a policy violation.</item>
/// <item>The typed text never appears in any output (invariant 19): only its length. <c>--text-stdin</c> keeps it out of
/// command lines and the shell history.</item>
/// </list>
/// </summary>
internal static partial class ActionCommands
{
    public const int ExitNotActionable = 2;
    public const int ExitDenied = 4;

    /// <summary>The start command named whenever actions are not possible.</summary>
    public const string StartCommand = "uix daemon --allow-actions --allow-process <app.exe> [--replace]";

    public static IEnumerable<Command> All() => [Click(), TypeText(), SendKeys(), Invoke(), Select(), Focus()];

    public static Command Click()
    {
        var common = new CommonOptions();
        var button = new Option<string>("--button") { Description = "Mouse button: left (default), right or middle (not left: hardware or CDP input)." };
        button.AcceptOnlyFromAmong("left", "right", "middle");
        var dbl = new Option<bool>("--double") { Description = "Double click (hardware or CDP input)." };
        var modifiers = new Option<string[]>("--modifiers")
        {
            Description = "Keys held during the click, comma-separated or repeated: ctrl, shift, alt (hardware or CDP input).",
        };
        var offset = new Option<string>("--offset") { Description = "Click point 'x,y' in physical pixels from the element's top-left corner (default: centre)." };
        var command = common.Create("click", "Click an element (action.click): semantic where possible, else hardware input.", button, dbl, modifiers, offset);
        command.SetAction((parse, ct) => common.RunAsync(parse, "click", "clicked", ct, (client, target, shared, token) =>
        {
            var p = new ClickParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
                Button = parse.GetValue(button) is { } b ? Enum.Parse<MouseButton>(b, ignoreCase: true) : null,
                ClickCount = parse.GetValue(dbl) ? 2 : null,
                Modifiers = SplitList(parse.GetValue(modifiers)),
                Offset = parse.GetValue(offset) is { } o ? ParsePoint(o) : null,
            };
            return client.ActionClickAsync(p, token);
        }));
        return command;
    }

    public static Command TypeText()
    {
        var common = new CommonOptions();
        var text = new Argument<string?>("text")
        {
            Description = "Text to type (1–65536 UTF-16 units; put '--' before text that starts with '-'). Prefer --text-stdin for anything secret: arguments end up in the process list and shell history.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var fromStdin = new Option<bool>("--text-stdin") { Description = "Read the text from stdin (UTF-8; one trailing line break is removed)." };
        var append = new Option<bool>("--append") { Description = "Append to the current content instead of replacing it." };
        var replace = new Option<bool>("--replace") { Description = "Replace the current content (the default)." };
        var secret = new Option<bool>("--secret", "--sensitive") { Description = "Treat the target as sensitive (like a password field): needs a daemon with --allow-sensitive-input." };
        var command = common.Create("type", "Type text into an element (action.type). The text is never printed or logged.", fromStdin, append, replace, secret);
        command.Arguments.Add(text);
        command.SetAction((parse, ct) => common.RunAsync(parse, "type", "typed", ct, async (client, target, shared, token) =>
        {
            if (parse.GetValue(append) && parse.GetValue(replace))
            {
                throw new CliInputException("give either --append or --replace, not both.");
            }

            var value = await ReadTextAsync(parse.GetValue(text), parse.GetValue(fromStdin), token).ConfigureAwait(false);
            shared.TextLength = value.Length;
            var p = new TypeParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
                Text = value,
                Replace = parse.GetValue(append) ? false : null,
                Sensitive = parse.GetValue(secret) ? true : null,
            };
            return await client.ActionTypeAsync(p, token).ConfigureAwait(false);
        }));
        return command;
    }

    public static Command SendKeys()
    {
        var common = new CommonOptions();
        var keys = new Argument<string>("keys") { Description = "Chords separated by spaces, e.g. \"Ctrl+A Delete Tab*2\" (named keys, letters and digits; no Win key)." };
        var command = common.Create("send-keys", "Send key chords to an element (action.sendKeys); hardware input except for CDP pages.");
        command.Arguments.Add(keys);
        command.SetAction((parse, ct) => common.RunAsync(parse, "send-keys", "sent keys to", ct, (client, target, shared, token) =>
            client.ActionSendKeysAsync(new SendKeysParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
                Keys = parse.GetValue(keys)!,
            }, token)));
        return command;
    }

    public static Command Invoke()
    {
        var common = new CommonOptions();
        var command = common.Create("invoke", "Invoke an element's default action (action.invoke); always semantic.");
        command.SetAction((parse, ct) => common.RunAsync(parse, "invoke", "invoked", ct, (client, target, shared, token) =>
            client.ActionInvokeAsync(new InvokeParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
            }, token)));
        return command;
    }

    public static Command Select()
    {
        var common = new CommonOptions();
        var item = new Option<string>("--item", "--item-text") { Description = "Container target: the item with exactly this name (case-sensitive)." };
        var nth = new Option<int?>("--nth", "--item-nth") { Description = "Container target: the n-th selectable item (1-based)." };
        var add = new Option<bool>("--add", "--additive") { Description = "Add to the selection instead of replacing it." };
        var command = common.Create("select", "Select an item (action.select): the target is the item itself, or a container with --item or --nth.", item, nth, add);
        command.SetAction((parse, ct) => common.RunAsync(parse, "select", "selected", ct, (client, target, shared, token) =>
        {
            if (parse.GetValue(item) is not null && parse.GetValue(nth) is not null)
            {
                throw new CliInputException("give either --item or --nth, not both.");
            }

            return client.ActionSelectAsync(new SelectParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
                ItemText = parse.GetValue(item),
                ItemNth = parse.GetValue(nth),
                Additive = parse.GetValue(add) ? true : null,
            }, token);
        }));
        return command;
    }

    public static Command Focus()
    {
        var common = new CommonOptions();
        var command = common.Create("focus", "Give an element the keyboard focus (action.focus); always semantic.");
        command.SetAction((parse, ct) => common.RunAsync(parse, "focus", "focused", ct, (client, target, shared, token) =>
            client.ActionFocusAsync(new FocusParams
            {
                ElementId = target.ElementId, Selector = target.Selector, TimeoutMs = shared.TimeoutMs, Mode = shared.Mode, DryRun = shared.DryRun,
            }, token)));
        return command;
    }

    // ----- shared ----------------------------------------------------------------------------------------------------

    /// <summary><c>type</c> and <c>send-keys</c>: parse errors are printed without the tokens (they may be parts of the text).</summary>
    internal static bool HidesParseErrors(Command command) => command.Name is "type" or "send-keys";

    internal static string RedactedParseError(Command command) =>
        $"uix {command.Name}: invalid arguments (not shown: they may contain the text). Quote the {(command.Name == "type" ? "text" : "keys")} " +
        "as one argument, put '--' before it if it starts with '-'" + (command.Name == "type" ? ", or use --text-stdin." : ".");

    /// <summary><c>e:N</c> is an elementId, anything else a selector (SPEC-PHASE4 §10).</summary>
    internal static (string? ElementId, string? Selector) ParseTarget(string target) =>
        ElementIdPattern().IsMatch(target) ? (target, null) : (null, target);

    [GeneratedRegex(@"^e:[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ElementIdPattern();

    private static IReadOnlyList<string>? SplitList(string[]? values)
    {
        var items = (values ?? []).SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(v => v.ToLowerInvariant()).ToArray();
        return items.Length == 0 ? null : items;
    }

    private static Point ParsePoint(string value)
    {
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                                 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            ? new Point(x, y)
            : throw new CliInputException("--offset must be 'x,y' (physical pixels).");
    }

    /// <summary>The text from the argument or stdin; error messages never contain it.</summary>
    private static async Task<string> ReadTextAsync(string? argument, bool fromStdin, CancellationToken cancellationToken)
    {
        if (argument is not null == fromStdin)
        {
            throw new CliInputException("give the text either as an argument or with --text-stdin (exactly one).");
        }

        var text = argument;
        if (fromStdin)
        {
            if (!Console.IsInputRedirected)
            {
                await Console.Error.WriteLineAsync("uix: reading the text from stdin (end with Ctrl+Z and Enter)").ConfigureAwait(false);
            }

            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            text = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
        }

        return string.IsNullOrEmpty(text) ? throw new CliInputException("the text is empty.") : text;
    }

    /// <summary>Per-call values shared by every action command (filled from the common options).</summary>
    private sealed class Shared
    {
        public int? TimeoutMs { get; init; }

        public ActionMode? Mode { get; init; }

        public bool? DryRun { get; init; }

        /// <summary><c>type</c>: length of the text for the output line (never the text).</summary>
        public int? TextLength { get; set; }
    }

    private sealed class CommonOptions
    {
        private readonly Argument<string> _target = new("target")
        {
            Description = "The element: an elementId (e:42) or a selector that matches exactly one element (waited for).",
        };

        private readonly Option<int?> _timeout = new("--timeout")
        {
            Description = $"How long to wait for an actionable target, in ms (0 = check once, at most {ProtocolLimits.MaxActionTimeoutMs}; default from the daemon's policy, else {ProtocolLimits.DefaultActionTimeoutMs}).",
        };

        private readonly Option<string> _mode = new Option<string>("--mode")
        {
            Description = "auto (default: semantic where possible), semantic (no mouse/keyboard input) or hardware (real input).",
        }.AcceptOnlyFromAmong("auto", "semantic", "hardware");

        private readonly Option<bool> _dryRun = new("--dry-run")
        {
            Description = "Resolve, wait and check everything, but do nothing (also against a read-only daemon); shows the plan and the policy.",
        };

        private readonly Option<bool> _json = CliOutput.JsonOption();

        private readonly Option<string> _pipe = new("--pipe") { Description = "Private pipe of a daemon started with 'uix daemon --pipe NAME'." };

        public Command Create(string name, string description, params Option[] options)
        {
            var command = new Command(name, description + " Never starts a daemon: it needs one started with --allow-actions (exit 0 done, 1 error, 2 not actionable, 4 denied).");
            command.Arguments.Add(_target);
            foreach (var option in options.Concat([_timeout, _mode, _dryRun, _json, _pipe]))
            {
                command.Options.Add(option);
            }

            return command;
        }

        public async Task<int> RunAsync(
            ParseResult parse,
            string name,
            string done,
            CancellationToken cancellationToken,
            Func<UixClient, (string? ElementId, string? Selector), Shared, CancellationToken, Task<ActionResult>> call)
        {
            var asJson = parse.GetValue(_json);
            var pipe = parse.GetValue(_pipe);
            var shared = new Shared
            {
                TimeoutMs = parse.GetValue(_timeout),
                Mode = parse.GetValue(_mode) is { } mode ? Enum.Parse<ActionMode>(mode, ignoreCase: true) : null,
                DryRun = parse.GetValue(_dryRun) ? true : null,
            };
            try
            {
                await using var client = await ClientFactory.ConnectAsync(name, autoStart: false, cancellationToken, pipe).ConfigureAwait(false);
                var result = await call(client, ParseTarget(parse.GetValue(_target)!), shared, cancellationToken).ConfigureAwait(false);
                if (asJson)
                {
                    Console.Out.WriteLine(CliOutput.Json(result));
                }
                else
                {
                    Console.Out.WriteLine(Describe(result, name, done, shared.TextLength));
                }

                return result.DryRun && result.Policy is not null ? ExitDenied : CliOutput.ExitOk;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Console.Error.WriteLine("uix: interrupted");
                return CliOutput.ExitInterrupted;
            }
            catch (CliInputException ex)
            {
                return Fail(asJson, CliOutput.ExitError, "InvalidArguments", null, ex.Message, null);
            }
            catch (DaemonNotRunningException)
            {
                var where = pipe is null ? "in this session" : $"on pipe '{pipe}'";
                return Fail(asJson, CliOutput.ExitError, "DaemonNotRunning", null,
                    $"no Uix daemon is running {where}. Action commands never start one (an auto-started daemon is read-only): " +
                    $"start it yourself with '{StartCommand}{(pipe is null ? "" : " --pipe " + pipe)}'.", null);
            }
            catch (UixRpcException ex)
            {
                return Fail(asJson, ExitFor(ex.Code), CliOutput.ErrorName(ex.Code), ex.Code, Message(ex), ex);
            }
            catch (Exception ex) when (ex is IOException or ConnectionLostException or UnauthorizedAccessException or TimeoutException)
            {
                return Fail(asJson, CliOutput.ExitError, "ConnectionFailed", null, ex.Message, null);
            }
        }

        private static int ExitFor(int code) => code switch
        {
            UixErrorCodes.NotActionable => ExitNotActionable,
            UixErrorCodes.ActionsDisabled or UixErrorCodes.ActionDenied or UixErrorCodes.AccessDenied => ExitDenied,
            _ => CliOutput.ExitError,
        };

        private static string Message(UixRpcException ex)
        {
            var details = new List<string>();
            if (ex.ActionError is { } data)
            {
                details.Add(data.Reason);
                if (data.Count is { } count && data.Reason is "ambiguous" or "notFound")
                {
                    details.Add(count == 1 ? "1 match" : $"{count} matches");
                }

                if (data.Process is { } process)
                {
                    details.Add(process);
                }

                if (data.Unmet is { Count: > 0 } unmet)
                {
                    details.Add("unmet: " + string.Join(", ", unmet));
                }

                if (data.Partial == true)
                {
                    details.Add("partly done");
                }
            }

            var text = details.Count == 0 ? ex.Message : $"({string.Join("; ", details)}) {ex.Message}";
            if (ex.Code == UixErrorCodes.ActionsDisabled && !ex.Message.Contains("--allow-actions", StringComparison.Ordinal))
            {
                text += $" Start the daemon with '{StartCommand}'.";
            }

            foreach (var match in ex.ActionError?.Matches ?? [])
            {
                text += Environment.NewLine + "  " + CliOutput.Describe(match);
            }

            return text;
        }

        private static int Fail(bool asJson, int exit, string name, int? code, string message, UixRpcException? ex)
        {
            if (asJson)
            {
                var error = new JsonObject { ["name"] = name, ["message"] = ex?.Message ?? message };
                if (code is { } c)
                {
                    error["code"] = c;
                }

                if (ex?.ErrorData is { } data)
                {
                    error["data"] = JsonNode.Parse(data.GetRawText());
                }

                Console.Out.WriteLine(new JsonObject { ["error"] = error }.ToJsonString(UixJson.Options));
            }
            else
            {
                Console.Error.WriteLine(message.StartsWith('(') ? $"uix: {name} {message}" : $"uix: {name}: {message}");
            }

            return exit;
        }
    }

    /// <summary>
    /// <c>clicked e:42 button "OK" (uia.invoke, waited 120 ms)</c>; dry run: <c>dry run: click e:42 button "OK" would use semantic
    /// (uia.invoke), waited 0 ms; checks: unique ok, …; policy ok</c>. Never the typed text.
    /// </summary>
    private static string Describe(ActionResult result, string name, string done, int? textLength)
    {
        var target = Target(result.Target);
        var text = new StringBuilder();
        if (result.DryRun)
        {
            text.Append("dry run: ").Append(name).Append(' ').Append(target)
                .Append(CultureInfo.InvariantCulture, $" would use {Lower(result.Mode)} ({result.Method}), waited {result.WaitedMs} ms");
            if (result.Checks.Count > 0)
            {
                text.Append("; checks: ").Append(string.Join(", ", result.Checks.Select(c =>
                    $"{c.Name} {(c.Passed ? "ok" : "FAILED")}{(c.Detail is { } d && !c.Passed ? $" ({d})" : "")}")));
            }

            text.Append(result.Policy is { } policy ? $"; policy: {policy} (the real action would be refused)" : "; policy ok");
        }
        else
        {
            text.Append(done).Append(' ');
            if (textLength is { } length)
            {
                text.Append(length == 1 ? "1 char into " : string.Create(CultureInfo.InvariantCulture, $"{length} chars into "));
            }

            text.Append(target).Append(CultureInfo.InvariantCulture, $" ({result.Method}, waited {result.WaitedMs} ms");
            if (result.Dispatched == true)
            {
                text.Append(", dispatched");
            }

            if (result.Verified is { } verified)
            {
                text.Append(verified ? ", verified" : ", not verified");
            }

            text.Append(')');
        }

        if (result.Warnings.Count > 0)
        {
            text.Append("; warnings: ").Append(string.Join(", ", result.Warnings));
        }

        return text.ToString();
    }

    private static string Target(NodeSummary n)
    {
        var role = string.Equals(n.Tech, "uia", StringComparison.OrdinalIgnoreCase) ? n.Role : $"{n.Tech}:{n.Role}";
        return string.IsNullOrEmpty(n.Name) ? $"{n.ElementId} {role}" : $"{n.ElementId} {role} \"{CliOutput.Truncate(n.Name, 50)}\"";
    }

    private static string Lower(ActionMode mode) => mode.ToString().ToLowerInvariant();

    private sealed class CliInputException(string message) : Exception(message);
}
