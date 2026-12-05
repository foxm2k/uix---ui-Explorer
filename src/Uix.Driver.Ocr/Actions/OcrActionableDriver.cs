using Uix.Core.Actions;
using Uix.Core.Drivers;

namespace Uix.Driver.Ocr.Actions;

/// <summary>
/// The OCR side of the action pipeline (S25, SPEC-PHASE5 §4.6). OCR text has no semantic path at all: <c>click</c> and <c>focus</c> run
/// as a hardware click (centre or <c>offset</c>), <c>auto</c> plans hardware; <c>type</c>, <c>select</c>, <c>invoke</c> and
/// <c>sendKeys</c> fail with <c>noSemanticEquivalent</c> resp. <c>notEditable</c> – OCR can never know whether a field is sensitive, so
/// it never types. Every read is a fresh recognition in the host (word still there, at the same place ± 3 px); the guard's target
/// process is the one of the host's top-level window.
/// </summary>
public sealed class OcrActionableDriver(OcrDriver driver) : IActionableDriver
{
    public string Tech => OcrDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fresh = await driver.ResolveAsync(Handle(node), cancellationToken).ConfigureAwait(false);
        return StateFor(fresh, request);
    }

    /// <summary>
    /// The window under the point must be the host's top-level window (occlusion) and the point must still lie on the element in a
    /// fresh recognition (no other text moved there).
    /// </summary>
    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var handle = Handle(node);
        if (handle.Host is not { } host || driver.TopLevelWindowAt(point.X, point.Y) != host.TopLevelWindow)
        {
            return false;
        }

        var fresh = await driver.ResolveAsync(handle, cancellationToken).ConfigureAwait(false);
        return fresh.Bounds is { } b && point.X >= b.Left && point.Y >= b.Top && point.X < b.Right && point.Y < b.Bottom;
    }

    /// <summary>The driver-neutral state of an OCR element (pure, unit-tested).</summary>
    public static ActionTargetState StateFor(OcrHandle handle, ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);
        var clickable = request.Kind is ActionKind.Click or ActionKind.Focus;
        return new ActionTargetState
        {
            IsEnabled = true,
            IsOffscreen = false,
            Bounds = handle.Bounds,
            IsEditable = false,
            IsSensitive = false,
            IsFocusable = true,
            HasFocus = null,
            ProcessId = handle.Host?.ProcessId ?? 0,
            TopLevelWindow = handle.Host?.TopLevelWindow ?? 0,
            SemanticMethod = null,
            HardwarePossible = clickable && !handle.IsDriverRoot,
            FocusByClick = true,
            NoSemanticActions = true,
            CanScrollIntoView = false,
            UnsupportedDetail = clickable
                ? null
                : $"OCR text has no semantic {request.Kind.ToString().ToLowerInvariant()}: Uix cannot tell what the text belongs to or whether a field is sensitive. Address the control through UIA, CDP, MSAA or Java instead.",
        };
    }

    private static OcrHandle Handle(INode node) =>
        node is OcrNode ocr ? ocr.Handle : throw new ArgumentException($"Not an ocr node: {node?.GetType().Name ?? "null"}.", nameof(node));
}

/// <summary>
/// Hardware support for OCR targets (only in a daemon with actions): nothing to scroll, focus is the click itself, no readable value;
/// dead title-bar points come from the host driver.
/// </summary>
public sealed class OcrActionTargetControl(Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>> deadCaptionPoints) : IActionTargetControl
{
    public ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    /// <summary>The click into the text is the focus; nothing can be verified.</summary>
    public ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(true);

    public ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        deadCaptionPoints(topLevelWindow, cancellationToken);
}
