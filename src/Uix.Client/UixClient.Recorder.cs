using System.Text.RegularExpressions;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Client;

/// <summary>Settings shared by the ergonomic action methods (<see cref="UixClient.ClickAsync"/> …), as in the Python client.</summary>
public sealed record ActionOptions
{
    /// <summary>Auto-wait timeout (0–60000 ms); <c>null</c> = the daemon's default.</summary>
    public int? TimeoutMs { get; init; }

    public ActionMode? Mode { get; init; }

    public bool DryRun { get; init; }

    /// <summary>Narrows the daemon's process allowlist for this call.</summary>
    public IReadOnlyList<string>? ProcessScope { get; init; }
}

public sealed partial class UixClient
{
    /// <summary>Starts a recording for this connection (capability <c>recorder</c>); steps arrive as <see cref="RecorderStep"/>.</summary>
    public Task<RecorderStartResult> RecorderStartAsync(string? preferTech = null, CancellationToken cancellationToken = default) =>
        InvokeAsync<RecorderStartResult>(UixMethods.RecorderStart, new RecorderStartParams { PreferTech = preferTech }, cancellationToken);

    public Task RecorderPauseAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.RecorderPause, new RecorderPauseParams(), cancellationToken);

    public Task RecorderResumeAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.RecorderResume, new RecorderResumeParams(), cancellationToken);

    public Task<RecorderStopResult> RecorderStopAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<RecorderStopResult>(UixMethods.RecorderStop, new RecorderStopParams(), cancellationToken);

    /// <summary><c>code.export</c>: stateless; turns (edited) steps into Python, C# or PowerShell code.</summary>
    public Task<CodeExportResult> CodeExportAsync(CodeExportParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<CodeExportResult>(UixMethods.CodeExport, request, cancellationToken);

    // ---- ergonomic action methods (D16): the names of the Python client; target = "e:N" or a selector ----

    public Task<ActionResult> ClickAsync(
        string target, MouseButton? button = null, bool doubleClick = false, IReadOnlyList<string>? modifiers = null, Point? offset = null,
        ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionClickAsync(new ClickParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope, Button = button, ClickCount = doubleClick ? 2 : null, Modifiers = modifiers, Offset = offset,
        }, cancellationToken);
    }

    /// <param name="replace"><c>false</c> appends to the current content.</param>
    /// <param name="sensitive">Treat the target as a sensitive field (needs a daemon with <c>--allow-sensitive-input</c>).</param>
    public Task<ActionResult> TypeTextAsync(
        string target, string text, bool replace = true, bool sensitive = false, ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionTypeAsync(new TypeParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope, Text = text, Replace = replace ? null : false, Sensitive = sensitive ? true : null,
        }, cancellationToken);
    }

    public Task<ActionResult> SendKeysAsync(string target, string keys, ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionSendKeysAsync(new SendKeysParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope, Keys = keys,
        }, cancellationToken);
    }

    /// <summary>The element's default action (<c>action.invoke</c>).</summary>
    public Task<ActionResult> InvokeAsync(string target, ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionInvokeAsync(new InvokeParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope,
        }, cancellationToken);
    }

    public Task<ActionResult> SelectAsync(
        string target, string? itemText = null, int? itemNth = null, bool additive = false, ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionSelectAsync(new SelectParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope, ItemText = itemText, ItemNth = itemNth, Additive = additive ? true : null,
        }, cancellationToken);
    }

    public Task<ActionResult> FocusAsync(string target, ActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (elementId, selector) = Target(target);
        return ActionFocusAsync(new FocusParams
        {
            ElementId = elementId, Selector = selector, TimeoutMs = options?.TimeoutMs, Mode = options?.Mode, DryRun = DryRun(options),
            ProcessScope = options?.ProcessScope,
        }, cancellationToken);
    }

    private static bool? DryRun(ActionOptions? options) => options?.DryRun == true ? true : null;

    /// <summary>An element id (<c>e:N</c>) or a selector, as in the CLI and the Python client.</summary>
    private static (string? ElementId, string? Selector) Target(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        return ElementIdPattern().IsMatch(target) ? (target, null) : (null, target);
    }

    [GeneratedRegex(@"^e:\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex ElementIdPattern();
}
