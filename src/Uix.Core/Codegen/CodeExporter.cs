using System.Globalization;
using System.Text;

namespace Uix.Core.Codegen;

/// <summary>
/// Turns recorded steps into code (SPEC-PHASE5 §6.6): Python with <c>uix-client</c>, C# with <c>Uix.Client</c>, or a PowerShell
/// script with <c>uix.exe</c>. Stateless and platform-neutral. Redacted text becomes code that reads <c>UIX_SECRET_n</c> from the
/// environment; a step without a selector becomes a comment and a warning. The code starts with a comment naming the daemon it needs.
/// </summary>
public static class CodeExporter
{
    /// <summary>Environment variable of the n-th redacted text (1-based, in step order).</summary>
    public static string SecretVariable(int index) => $"UIX_SECRET_{index.ToString(CultureInfo.InvariantCulture)}";

    /// <param name="timeoutMs">Timeout of every action; <c>null</c> = the daemon's default.</param>
    public static ExportedCode Export(IReadOnlyList<CodeStep> steps, CodeLanguage language, int? timeoutMs = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var plan = Plan.Of(steps, timeoutMs);
        var emitter = language switch
        {
            CodeLanguage.Python => (Emitter)new PythonEmitter(),
            CodeLanguage.CSharp => new CSharpEmitter(),
            CodeLanguage.PowerShell => new PowerShellEmitter(),
            _ => throw new ArgumentOutOfRangeException(nameof(language), language, null),
        };
        var code = new StringBuilder();
        emitter.Header(code, plan);
        foreach (var step in plan.Steps)
        {
            if (step.Skip is { } reason)
            {
                emitter.Comment(code, $"step {Num(step.Step.Id)} skipped: {reason}");
                continue;
            }

            foreach (var note in step.Notes)
            {
                emitter.Comment(code, $"step {Num(step.Step.Id)}: {note}");
            }

            emitter.Step(code, step, plan);
        }

        emitter.Footer(code, plan);
        return new ExportedCode(code.ToString(), plan.Warnings);
    }

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>What the emitters need: steps with their secret, notes and skip reasons, the processes and the timeout.</summary>
    private sealed class Plan
    {
        public required IReadOnlyList<PlannedStep> Steps { get; init; }

        public required IReadOnlyList<string> Processes { get; init; }

        public required IReadOnlyList<(int Step, string Variable)> Secrets { get; init; }

        public required List<string> Warnings { get; init; }

        public int? TimeoutMs { get; init; }

        public bool Exported => Steps.Any(s => s.Skip is null);

        public static Plan Of(IReadOnlyList<CodeStep> steps, int? timeoutMs)
        {
            var warnings = new List<string>();
            var planned = new List<PlannedStep>(steps.Count);
            var secrets = new List<(int, string)>();
            foreach (var step in steps)
            {
                ArgumentNullException.ThrowIfNull(step, nameof(steps));
                var notes = new List<string>();
                string? skip = null;
                string? secret = null;
                if (string.IsNullOrWhiteSpace(step.Selector))
                {
                    skip = "no selector";
                }
                else if (step.Kind == CodeStepKind.Type && !step.Redacted && string.IsNullOrEmpty(step.Text))
                {
                    skip = step.Incomplete ? "the text could not be recorded" : "no text";
                }
                else if (step.Kind == CodeStepKind.SendKeys && string.IsNullOrWhiteSpace(step.Keys))
                {
                    skip = "no keys";
                }
                else
                {
                    if (step.NotUnique)
                    {
                        notes.Add("the selector was not unique when it was recorded");
                    }

                    if (step.Unverified)
                    {
                        notes.Add("the selector was built after the element vanished and was not checked");
                    }

                    if (step.Kind == CodeStepKind.Type && step.Redacted)
                    {
                        secret = SecretVariable(secrets.Count + 1);
                        secrets.Add((step.Id, secret));
                        notes.Add($"the text was not recorded; it is read from {secret}");
                    }
                    else if (step.Kind == CodeStepKind.Type && step.Incomplete)
                    {
                        notes.Add("part of the input was not recorded; check the text");
                    }
                }

                if (skip is not null)
                {
                    warnings.Add($"step {Num(step.Id)}: {skip}; not exported");
                }
                else
                {
                    warnings.AddRange(notes.Select(n => $"step {Num(step.Id)}: {n}"));
                }

                planned.Add(new PlannedStep(step, skip, secret, notes));
            }

            // Only processes of exported steps; guarded ones with "!" (else the daemon refuses them), names with spaces quoted.
            var processes = planned
                .Where(p => p.Skip is null && p.Step.Process is { Length: > 0 })
                .Select(p => AllowArgument(p.Step))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new Plan { Steps = planned, Processes = processes, Secrets = secrets, Warnings = warnings, TimeoutMs = timeoutMs };
        }

        /// <summary>The comment lines every export starts with.</summary>
        public IEnumerable<string> HeaderLines()
        {
            var exported = Steps.Count(s => s.Skip is null);
            yield return $"Recorded with Uix ({Num(exported)} step{(exported == 1 ? "" : "s")}). Replays against a daemon with actions:";
            var allow = Processes.Count == 0 ? "<app.exe>" : string.Join(' ', Processes);
            yield return $"  uix daemon --allow-actions --allow-process {allow}{(Secrets.Count > 0 ? " --allow-sensitive-input" : "")}";
            if (Secrets.Count > 0)
            {
                yield return "Texts that were not recorded come from environment variables: " +
                             string.Join(", ", Secrets.Select(s => $"{s.Variable} (step {Num(s.Step)})")) + ".";
            }
        }
    }

    private sealed record PlannedStep(CodeStep Step, string? Skip, string? Secret, IReadOnlyList<string> Notes);

    /// <summary>One <c>--allow-process</c> value for the header comment (made safe for a comment line).</summary>
    private static string AllowArgument(CodeStep step)
    {
        var name = CodeLiterals.Comment((step.GuardedProcess ? "!" : "") + step.Process!.Replace("\"", "", StringComparison.Ordinal), 64);
        return name.Any(char.IsWhiteSpace) ? $"\"{name}\"" : name;
    }

    private abstract class Emitter
    {
        public abstract void Header(StringBuilder code, Plan plan);

        public abstract void Step(StringBuilder code, PlannedStep step, Plan plan);

        public abstract void Comment(StringBuilder code, string text);

        public virtual void Footer(StringBuilder code, Plan plan)
        {
        }
    }

    private sealed class PythonEmitter : Emitter
    {
        private const string Indent = "    ";

        public override void Header(StringBuilder code, Plan plan)
        {
            foreach (var line in plan.HeaderLines())
            {
                code.Append("# ").Append(line).Append('\n');
            }

            code.Append("# UIX_PIPE selects the daemon's pipe.\n");
            if (plan.Secrets.Count > 0)
            {
                code.Append("import os\n");
            }

            code.Append("\nimport uix\n\n");
            code.Append("with uix.connect(autostart=False) as client:\n");
            if (!plan.Exported)
            {
                code.Append(Indent).Append("pass\n");
            }
        }

        public override void Comment(StringBuilder code, string text) =>
            code.Append(Indent).Append("# ").Append(CodeLiterals.Comment(text, 160)).Append('\n');

        public override void Step(StringBuilder code, PlannedStep planned, Plan plan)
        {
            var step = planned.Step;
            var target = CodeLiterals.Python(step.Selector!);
            var args = new List<string> { target };
            string method;
            switch (step.Kind)
            {
                case CodeStepKind.Type:
                    method = "type_text";
                    args.Add(planned.Secret is { } secret ? $"os.environ[{CodeLiterals.Python(secret)}]" : CodeLiterals.Python(step.Text!));
                    if (!step.Replace)
                    {
                        args.Add("replace=False");
                    }

                    if (planned.Secret is not null)
                    {
                        args.Add("sensitive=True");
                    }

                    break;
                case CodeStepKind.SendKeys:
                    method = "send_keys";
                    args.Add(CodeLiterals.Python(step.Keys!));
                    break;
                default:
                    method = "click";
                    AddClickArgs(args, step);
                    break;
            }

            if (plan.TimeoutMs is { } ms)
            {
                args.Add($"timeout={(ms / 1000.0).ToString("0.0##", CultureInfo.InvariantCulture)}");
            }

            code.Append(Indent).Append("client.").Append(method).Append('(').Append(string.Join(", ", args)).Append(")\n");
        }

        private static void AddClickArgs(List<string> args, CodeStep step)
        {
            if (step.Kind == CodeStepKind.RightClick)
            {
                args.Add("button=\"right\"");
            }
            else if (step.MiddleButton)
            {
                args.Add("button=\"middle\"");
            }

            if (step.Kind == CodeStepKind.DoubleClick)
            {
                args.Add("double=True");
            }

            if (step.Modifiers.Count > 0)
            {
                args.Add($"modifiers=[{string.Join(", ", step.Modifiers.Select(CodeLiterals.Python))}]");
            }

            if (step.Offset is { } o)
            {
                args.Add($"offset=({Num(o.X)}, {Num(o.Y)})");
            }
        }
    }

    private sealed class CSharpEmitter : Emitter
    {
        public override void Header(StringBuilder code, Plan plan)
        {
            foreach (var line in plan.HeaderLines())
            {
                code.Append("// ").Append(line).Append('\n');
            }

            code.Append("// Needs a reference to Uix.Client; UIX_PIPE selects the daemon's pipe.\n");
            code.Append("using Uix.Client;\n");
            if (plan.Steps.Any(s => s.Skip is null && (s.Step.Kind == CodeStepKind.RightClick || s.Step.MiddleButton || s.Step.Offset is not null)))
            {
                code.Append("using Uix.Protocol.Dtos;\n");
            }

            code.Append('\n');
            code.Append("await using var client = await UixClient.ConnectAsync(UixClientOptions.FromEnvironment() with { AutoStart = false });\n");
            if (plan.TimeoutMs is { } ms)
            {
                code.Append($"var options = new ActionOptions {{ TimeoutMs = {Num(ms)} }};\n");
            }
        }

        public override void Comment(StringBuilder code, string text) => code.Append("// ").Append(CodeLiterals.Comment(text, 160)).Append('\n');

        public override void Step(StringBuilder code, PlannedStep planned, Plan plan)
        {
            var step = planned.Step;
            var args = new List<string> { CodeLiterals.CSharpRaw(step.Selector!) };
            string method;
            switch (step.Kind)
            {
                case CodeStepKind.Type:
                    method = "TypeTextAsync";
                    args.Add(planned.Secret is { } secret ? $"Secret({CodeLiterals.CSharp(secret)})" : Text(step.Text!));
                    if (!step.Replace)
                    {
                        args.Add("replace: false");
                    }

                    if (planned.Secret is not null)
                    {
                        args.Add("sensitive: true");
                    }

                    break;
                case CodeStepKind.SendKeys:
                    method = "SendKeysAsync";
                    args.Add(CodeLiterals.CSharpRaw(step.Keys!));
                    break;
                default:
                    method = "ClickAsync";
                    if (step.Kind == CodeStepKind.RightClick)
                    {
                        args.Add("button: MouseButton.Right");
                    }
                    else if (step.MiddleButton)
                    {
                        args.Add("button: MouseButton.Middle");
                    }

                    if (step.Kind == CodeStepKind.DoubleClick)
                    {
                        args.Add("doubleClick: true");
                    }

                    if (step.Modifiers.Count > 0)
                    {
                        args.Add($"modifiers: [{string.Join(", ", step.Modifiers.Select(CodeLiterals.CSharp))}]");
                    }

                    if (step.Offset is { } o)
                    {
                        args.Add($"offset: new Point({Num(o.X)}, {Num(o.Y)})");
                    }

                    break;
            }

            if (plan.TimeoutMs is not null)
            {
                args.Add("options: options");
            }

            code.Append("await client.").Append(method).Append('(').Append(string.Join(", ", args)).Append(");\n");
        }

        public override void Footer(StringBuilder code, Plan plan)
        {
            if (plan.Secrets.Count > 0)
            {
                code.Append('\n');
                code.Append("static string Secret(string name) =>\n");
                code.Append("    Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($\"Set the environment variable {name}.\");\n");
            }
        }

        /// <summary>Typed text: a raw literal where possible (readable), else a regular one.</summary>
        private static string Text(string text) => CodeLiterals.CSharpRaw(text);
    }

    private sealed class PowerShellEmitter : Emitter
    {
        public override void Header(StringBuilder code, Plan plan)
        {
            code.Append("#Requires -Version 7.3\n");
            foreach (var line in plan.HeaderLines())
            {
                code.Append("# ").Append(line).Append('\n');
            }

            code.Append("# UIX_EXE selects uix.exe (default: uix on PATH), UIX_PIPE the daemon's pipe. Texts go through stdin (--text-stdin).\n");
            code.Append("$ErrorActionPreference = 'Stop'\n");
            code.Append("$PSNativeCommandArgumentPassing = 'Standard'\n");
            code.Append("$OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n");
            code.Append("$UixExe = if ($env:UIX_EXE) { $env:UIX_EXE } else { 'uix' }\n");
            code.Append("$UixPipe = if ($env:UIX_PIPE) { @('--pipe', $env:UIX_PIPE) } else { @() }\n");
            code.Append("function Invoke-Uix {\n");
            code.Append("    $input | & $UixExe @args @UixPipe\n");
            code.Append("    if ($LASTEXITCODE -ne 0) { throw \"uix $($args[0]) failed (exit code $LASTEXITCODE).\" }\n");
            code.Append("}\n");
            if (plan.Secrets.Count > 0)
            {
                code.Append("function Get-UixSecret([string] $Name) {\n");
                code.Append("    $value = [Environment]::GetEnvironmentVariable($Name)\n");
                code.Append("    if (-not $value) { throw \"Set the environment variable $Name.\" }\n");
                code.Append("    $value\n");
                code.Append("}\n");
            }

            code.Append('\n');
        }

        public override void Comment(StringBuilder code, string text) => code.Append("# ").Append(CodeLiterals.Comment(text, 160)).Append('\n');

        public override void Step(StringBuilder code, PlannedStep planned, Plan plan)
        {
            var step = planned.Step;
            var target = CodeLiterals.PowerShell(step.Selector!);
            var timeout = plan.TimeoutMs is { } ms ? $" --timeout {Num(ms)}" : "";
            switch (step.Kind)
            {
                case CodeStepKind.Type:
                    var source = planned.Secret is { } secret ? $"Get-UixSecret {CodeLiterals.PowerShell(secret)}" : CodeLiterals.PowerShell(step.Text!);
                    code.Append(source).Append(" | Invoke-Uix type ").Append(target).Append(" --text-stdin");
                    if (!step.Replace)
                    {
                        code.Append(" --append");
                    }

                    if (planned.Secret is not null)
                    {
                        code.Append(" --secret");
                    }

                    break;
                case CodeStepKind.SendKeys:
                    code.Append("Invoke-Uix send-keys ").Append(target).Append(' ').Append(CodeLiterals.PowerShell(step.Keys!));
                    break;
                default:
                    code.Append("Invoke-Uix click ").Append(target);
                    if (step.Kind == CodeStepKind.RightClick)
                    {
                        code.Append(" --button right");
                    }
                    else if (step.MiddleButton)
                    {
                        code.Append(" --button middle");
                    }

                    if (step.Kind == CodeStepKind.DoubleClick)
                    {
                        code.Append(" --double");
                    }

                    if (step.Modifiers.Count > 0)
                    {
                        code.Append(" --modifiers ").Append(CodeLiterals.PowerShell(string.Join(',', step.Modifiers)));
                    }

                    if (step.Offset is { } o)
                    {
                        // Quoted: an unquoted 5,3 is an array expression in PowerShell.
                        code.Append(" --offset '").Append(Num(o.X)).Append(',').Append(Num(o.Y)).Append('\'');
                    }

                    break;
            }

            code.Append(timeout).Append('\n');
        }
    }
}
