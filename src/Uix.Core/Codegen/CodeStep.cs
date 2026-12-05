namespace Uix.Core.Codegen;

/// <summary>The kinds of recorded steps (SPEC-PHASE5 §6.2).</summary>
public enum CodeStepKind
{
    Click,
    DoubleClick,
    RightClick,
    Type,
    SendKeys,
}

/// <summary>The languages of <c>code.export</c> (SPEC-PHASE5 §6.6).</summary>
public enum CodeLanguage
{
    /// <summary>Python with <c>uix-client</c>.</summary>
    Python,

    /// <summary>C# with <c>Uix.Client</c>.</summary>
    CSharp,

    /// <summary>A PowerShell (7.3+) script that calls <c>uix.exe</c>.</summary>
    PowerShell,
}

/// <summary>
/// One step to turn into code: a protocol-neutral copy of a recorded (and possibly edited) step. Its text is a secret like every
/// typed text: <see cref="ToString"/> never prints it (CLAUDE.md invariant 19).
/// </summary>
public sealed record CodeStep
{
    /// <summary>The step's number (for warnings and secret names).</summary>
    public required int Id { get; init; }

    public required CodeStepKind Kind { get; init; }

    /// <summary>The target's selector; a step without one cannot be exported (warning).</summary>
    public string? Selector { get; init; }

    /// <summary>The selector was not unique when it was generated (warning in the code).</summary>
    public bool NotUnique { get; init; }

    /// <summary>The selector was built from saved ancestors and never checked (warning in the code).</summary>
    public bool Unverified { get; init; }

    /// <summary><c>type</c>: the text (absent for redacted steps).</summary>
    public string? Text { get; init; }

    /// <summary><c>type</c>: the text was not recorded; the code reads it from an environment variable (<c>UIX_SECRET_n</c>).</summary>
    public bool Redacted { get; init; }

    /// <summary><c>type</c>: part of the input was not recorded.</summary>
    public bool Incomplete { get; init; }

    /// <summary><c>type</c>: replace the content (default) or append.</summary>
    public bool Replace { get; init; } = true;

    /// <summary><c>sendKeys</c>: chords in the grammar of <c>action.sendKeys</c>.</summary>
    public string? Keys { get; init; }

    /// <summary>Clicks: held modifiers (<c>ctrl</c>, <c>shift</c>, <c>alt</c>).</summary>
    public IReadOnlyList<string> Modifiers { get; init; } = [];

    /// <summary>Clicks: <c>middle</c> for a middle click (right clicks are <see cref="CodeStepKind.RightClick"/>).</summary>
    public bool MiddleButton { get; init; }

    /// <summary>Clicks: point relative to the target's top-left corner; <c>null</c> = the centre.</summary>
    public (int X, int Y)? Offset { get; init; }

    /// <summary>Image name of the target's process (for the <c>--allow-process</c> hint in the header).</summary>
    public string? Process { get; init; }

    /// <summary>The process is guarded (terminal, shell, Explorer, …): the allowlist needs it with a leading <c>!</c> (SPEC-PHASE4 §3.5).</summary>
    public bool GuardedProcess { get; init; }

    /// <summary>Without the text (invariant 19).</summary>
    public override string ToString() =>
        $"step {Id} {Kind} selector={(Selector is null ? "-" : "set")}{(Text is null ? "" : $" text=<redacted {Text.Length} chars>")}{(Redacted ? " redacted" : "")}";
}

/// <summary>Generated code and the steps that could not be exported as they are.</summary>
public sealed record ExportedCode(string Code, IReadOnlyList<string> Warnings);
