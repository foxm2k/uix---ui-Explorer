using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Driver.Ocr;

/// <summary>
/// OCR vocabulary (SPEC-PHASE5 §4.3): roles <c>region</c> (entry root, no name), <c>line</c> and <c>word</c>; keys <c>name</c>
/// (the recognised text) and <c>fw</c> (always <c>ocr</c>). No <c>aid</c>, no <c>class</c>.
/// </summary>
public static class OcrVocabulary
{
    public const string Region = "region";
    public const string Line = "line";
    public const string Word = "word";
    public const string Name = "name";
    public const string FrameworkId = "fw";

    /// <summary>The <c>fw</c> value of every OCR node.</summary>
    public const string Framework = "ocr";

    /// <summary>Lines and words can be clicked (by hardware, SPEC-PHASE5 §4.6), so snapshots give them an <c>elementId</c>.</summary>
    public static DriverVocabulary Vocabulary { get; } = new([Region, Line, Word], [Name, FrameworkId], caseInsensitive: true, interactiveRoles: [Line, Word]);

    /// <summary>
    /// SPEC-PHASE5 §4.5: target <c>word</c>/<c>line</c> by <c>name~="…"</c> (default threshold 0.8); when ambiguous, first a spatial
    /// anchor on a unique neighbouring word, then <c>:nth</c>. The host part (anchor window) comes from the UIA profile.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = [Name],
        AnchorBaseKeys = [],
        AnchorKeys = [Name],
        LabelRoles = [Word],
        LabelKeys = [Name],
        FuzzyKeys = [Name],
        SpatialBeforeIntermediate = true,
    };

    public static IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, OcrDriver.TechName);
}
