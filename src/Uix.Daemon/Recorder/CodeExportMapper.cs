using Uix.Core.Codegen;
using Uix.Daemon.Actions;
using Uix.Protocol.Dtos;
using CoreLanguage = Uix.Core.Codegen.CodeLanguage;
using WireLanguage = Uix.Protocol.Dtos.CodeLanguage;

namespace Uix.Daemon.Recorder;

/// <summary><c>code.export</c> (SPEC-PHASE5 §6.6): maps the wire steps onto <see cref="CodeExporter"/>. Stateless; never logs the steps.</summary>
public static class CodeExportMapper
{
    public static CodeExportResult Export(CodeExportParams request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var steps = request.Steps.Select(ToCode).ToArray();
        var language = request.Language switch
        {
            WireLanguage.Python => CoreLanguage.Python,
            WireLanguage.Csharp => CoreLanguage.CSharp,
            WireLanguage.Cli => CoreLanguage.PowerShell,
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Language, "Unknown language."),
        };
        var exported = CodeExporter.Export(steps, language, request.TimeoutMs);
        return new CodeExportResult { Code = exported.Code, Warnings = exported.Warnings };
    }

    public static CodeStep ToCode(RecordedStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new CodeStep
        {
            Id = step.Id,
            Kind = step.Kind switch
            {
                RecordedStepKind.Click => CodeStepKind.Click,
                RecordedStepKind.DoubleClick => CodeStepKind.DoubleClick,
                RecordedStepKind.RightClick => CodeStepKind.RightClick,
                RecordedStepKind.Type => CodeStepKind.Type,
                RecordedStepKind.SendKeys => CodeStepKind.SendKeys,
                _ => throw new ArgumentOutOfRangeException(nameof(step), step.Kind, "Unknown step kind."),
            },
            Selector = step.Selector,
            NotUnique = step.Unique == false,
            Unverified = step.Unverified == true,
            Text = step.Redacted == true ? null : step.Text,
            Redacted = step.Redacted == true,
            Incomplete = step.Incomplete == true,
            Replace = step.Replace != false,
            Keys = step.Keys,
            Modifiers = step.Modifiers ?? [],
            MiddleButton = step.Button == MouseButton.Middle,
            Offset = step.Offset is { } o ? (o.X, o.Y) : null,
            Process = step.Target?.Process,
            GuardedProcess = step.Target?.Process is { } process && ProtectedProcesses.Guarded.Contains(process, StringComparer.OrdinalIgnoreCase),
        };
    }
}
