using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Actions;

/// <summary>
/// Semantic web actions (SPEC-PHASE6 §9): the content script of the element's frame dispatches pointer/mouse events, inserts text,
/// selects an option or moves the focus (<c>act.*</c> over the bridge). Before every command the executor takes a fresh snapshot and
/// checks the URLs it will send against <c>allowedOrigins</c> again; the extension then checks, from the browser's view, that the tab
/// and the frame still show exactly these documents and URLs. Every result carries <c>SyntheticEvents</c>.
/// <para>
/// At most one execution (invariant 17): a command that is not confirmed within <see cref="DispatchTimeout"/> (e.g. the page blocks
/// in its handler or opens <c>alert()</c>) counts as dispatched (warning <c>TargetBusy</c>) and is never retried. Exists only in a
/// daemon with actions (invariant 8); the hardware executor uses it as <see cref="IActionTargetControl"/> for web elements.
/// </para>
/// </summary>
/// <param name="allowsOrigin">The policy's <c>allowedOrigins</c> check (the guard's, applied again to the fresh URLs).</param>
/// <param name="deadCaptionPoints">Dead title-bar points of the browser window for hardware keyboard activation (UIA, D1).</param>
public sealed class WebActionExecutor(
    WebDriver driver, Func<string?, bool> allowsOrigin, Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? deadCaptionPoints = null)
    : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";
    public const string SyntheticEvents = "SyntheticEvents";

    /// <summary>A command that takes longer counts as dispatched (SPEC-PHASE6 §9, 1 s).</summary>
    public TimeSpan DispatchTimeout { get; init; } = TimeSpan.FromSeconds(1);

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Mode != ActionMode.Semantic)
        {
            throw new ActionNotActionableException("unsupported", "The web executor carries out semantic actions only.", TimeSpan.Zero, 1);
        }

        // A capture of its own: the action must see the page as it is now (a navigation since the waiter's last look → stale).
        var target = await PrepareAsync(TargetHandle(node), TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string> { SyntheticEvents };
        var (method, parameters, timeout) = Command(target, request);
        var result = await SendAsync(target, method, parameters, timeout, cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            warnings.Add(TargetBusy);
            return new ActionExecution(Dispatched: true, Warnings: warnings);
        }

        if (result.Verified == false)
        {
            warnings.Add(VerifyMismatch);
        }

        return new ActionExecution(Verified: result.Verified, Warnings: warnings);
    }

    // ---- IActionTargetControl (hardware input on web elements) ----

    public async ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken)
    {
        var target = await PrepareAsync(TargetHandle(node), driver.Options.FreshLifetime, cancellationToken).ConfigureAwait(false);
        var result = await SendAsync(target, BridgeMethods.ActScroll, new ActScrollParams { Target = target.Bridge }, DispatchTimeout, cancellationToken).ConfigureAwait(false);
        return result?.Scrolled == true;
    }

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        var target = await PrepareAsync(TargetHandle(node), driver.Options.FreshLifetime, cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await SendAsync(target, BridgeMethods.ActFocus, new ActFocusParams { Target = target.Bridge }, DispatchTimeout, cancellationToken).ConfigureAwait(false);
            return result?.Verified == true;
        }
        catch (ActionNotActionableException)
        {
            return false; // not focusable
        }
    }

    /// <summary>Web values never leave the page (invariant 19): hardware typing into a web field is not verified.</summary>
    public ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        deadCaptionPoints?.Invoke(topLevelWindow, cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<ActionPoint>>([]);

    // ---- internals ----

    private sealed record Target(WebSession Session, WebPageSnapshot Snapshot, WebElement Dom, BridgeTarget Bridge);

    private static WebHandle TargetHandle(INode node)
    {
        var handle = WebActionableDriver.Handle(node);
        return handle.IsDriverRoot || handle.IsEntryRoot
            ? throw new ActionNotActionableException("unsupported", "Actions need an element of the page, not the page itself.", TimeSpan.Zero, 1)
            : handle;
    }

    /// <summary>
    /// Session, snapshot and node, and the bridge address with the documents and URLs to approve – checked against
    /// <c>allowedOrigins</c> here (the page may have moved since the guard looked, e.g. <c>pushState</c> or a frame navigation).
    /// </summary>
    private async Task<Target> PrepareAsync(WebHandle handle, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var (session, snapshot, dom) = await driver.ResolveWithSessionAsync(handle, maxAge, cancellationToken).ConfigureAwait(false);
        if (dom is null)
        {
            throw new ElementStaleException("The element is no longer in the page. Query the tree again.");
        }

        var topUrl = WebActionableDriver.PageUrl(snapshot);
        if (!allowsOrigin(topUrl) || !allowsOrigin(dom.FrameUrl))
        {
            throw new ElementStaleException("The page navigated outside the policy's allowedOrigins since the checks; nothing was done.");
        }

        var topDocument = snapshot.Documents.GetValueOrDefault(0)
            ?? throw new ElementStaleException("The tab's main document is not readable now; nothing was done.");
        var bridge = WebActionableDriver.Target(snapshot, dom) with { TopDocumentId = topDocument, FrameUrl = dom.FrameUrl, TopUrl = topUrl };
        return new Target(session, snapshot, dom, bridge);
    }

    private (string Method, object Parameters, TimeSpan Timeout) Command(Target target, ActionRequest request)
    {
        switch (request.Kind)
        {
            case ActionKind.Click or ActionKind.Invoke:
            {
                var click = new ActClickParams { Target = target.Bridge };
                if (request.Kind == ActionKind.Click)
                {
                    var (offsetX, offsetY) = CssOffset(target.Snapshot, request.Offset);
                    click = click with
                    {
                        Button = request.Button switch { ClickButton.Right => ActButton.Right, ClickButton.Middle => ActButton.Middle, _ => ActButton.Left },
                        ClickCount = Math.Clamp(request.ClickCount, 1, 2),
                        Ctrl = request.Modifiers.HasFlag(KeyModifiers.Ctrl),
                        Shift = request.Modifiers.HasFlag(KeyModifiers.Shift),
                        Alt = request.Modifiers.HasFlag(KeyModifiers.Alt),
                        OffsetX = offsetX,
                        OffsetY = offsetY,
                    };
                }

                return (BridgeMethods.ActClick, click, DispatchTimeout);
            }

            case ActionKind.Type:
            {
                if (target.Dom.IsSensitive && !request.Sensitive)
                {
                    // The guard saw a normal field (sensitiveInput, audit text): never type into what became a secret field since.
                    throw new ElementStaleException("The field turned into a sensitive field after the checks; nothing was typed.");
                }

                var text = request.Text ?? "";
                // Long texts take the page a while: the limit grows with the length (65536 units: ~4 s).
                var limit = DispatchTimeout + TimeSpan.FromMilliseconds(text.Length / 20.0);
                return (BridgeMethods.ActType, new ActTypeParams { Target = target.Bridge, Text = text, Replace = request.Replace, Sensitive = request.Sensitive }, limit);
            }

            case ActionKind.Select:
            {
                var option = OptionOf(target.Dom, request);
                var address = target.Bridge with { FrameId = option.FrameId, DocumentId = option.DocumentId, Index = option.Index };
                return (BridgeMethods.ActSelect, new ActSelectParams { Target = address, Additive = request.Additive }, DispatchTimeout);
            }

            case ActionKind.Focus:
                return (BridgeMethods.ActFocus, new ActFocusParams { Target = target.Bridge }, DispatchTimeout);

            default:
                throw new ActionNotActionableException("noSemanticEquivalent",
                    "Synthetic key events in a page neither type nor trigger default actions; sendKeys needs hardware input (mode auto or hardware).", TimeSpan.Zero, 1);
        }
    }

    /// <summary>A physical offset from the element's top-left corner in CSS pixels of its page.</summary>
    private static (double? X, double? Y) CssOffset(WebPageSnapshot snapshot, ActionPoint? offset)
    {
        if (offset is not { } o)
        {
            return (null, null);
        }

        var factor = snapshot.Metrics is { } m && m.DevicePixelRatio * m.Scale > 0 ? m.DevicePixelRatio * m.Scale : 1;
        return (o.X / factor, o.Y / factor);
    }

    /// <summary>
    /// Sends one command. <c>null</c> = sent but not confirmed in time (dispatched). Everything that means "nothing was done"
    /// becomes the matching error; a failure after sending becomes <see cref="ActionFailedException"/> (partial).
    /// </summary>
    private static async Task<ActResult?> SendAsync(Target target, string method, object parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var session = target.Session;
        if (session.IsClosed)
        {
            throw new ElementStaleException("The browser of this element disconnected; nothing was done.");
        }

        ActResult result;
        try
        {
            result = await session.ActAsync(method, parameters, target.Bridge.TabId, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (WebPageHungException ex)
        {
            throw new TimeoutException($"{ex.Message} Nothing was done.", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.Timeout)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (BridgeException ex) when (ex.Code is BridgeErrorCodes.DocumentChanged or BridgeErrorCodes.TabGone)
        {
            throw new ElementStaleException($"The page changed before the action ({ex.Message}); nothing was done.", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.NotDelivered)
        {
            throw new TimeoutException($"The page did not take the action ({ex.Message}).", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.NoSiteAccess)
        {
            throw new ElementAccessDeniedException($"The Uix extension has no access to this page any more ({ex.Message}); nothing was done.", ex);
        }
        catch (BridgeException ex) when (ex.Code is BridgeErrorCodes.UnknownMethod or BridgeErrorCodes.InvalidParams)
        {
            throw new ActionFailedException("driverError", $"The browser extension did not accept the action ({ex.Message}); nothing was done.", partial: false, ex);
        }
        catch (BridgeException ex)
        {
            throw new ActionFailedException("driverError", $"The page could not complete the action ({ex.Message}).", partial: true, ex);
        }
        catch (BridgeClosedException ex)
        {
            throw new ActionFailedException("driverError", "The browser extension disconnected during the action; it may have been carried out.", partial: true, ex);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new ActionFailedException("cancelled", "The action was cancelled after it was sent to the page; it may have been carried out.", partial: true, ex);
        }

        return result.Outcome switch
        {
            ActOutcome.Done => result,
            ActOutcome.Gone => throw new ElementStaleException("The element is no longer in the page; nothing was done. Query the tree again."),
            ActOutcome.Sensitive => throw new ElementStaleException("The field turned into a sensitive field after the checks; nothing was typed."),
            ActOutcome.NotVisible => throw NotActionable("notVisible", "The element is not visible in the page; nothing was done."),
            ActOutcome.Occluded => throw NotActionable("occluded", "Another element covers the click point in the page; nothing was clicked."),
            ActOutcome.NotEnabled => throw NotActionable("notEnabled", "The element is disabled; nothing was done."),
            ActOutcome.NotEditable => throw NotActionable("notEditable", "The element does not take text; nothing was typed."),
            ActOutcome.NotFound => throw NotActionable("notFound", "The option is not in the page; nothing was selected."),
            _ => throw NotActionable("unsupported", "The page element does not support this action; nothing was done."),
        };
    }

    private static ActionNotActionableException NotActionable(string reason, string message) => new(reason, message, TimeSpan.Zero, 1);

    /// <summary>The option to select: the target itself, or the item of a select named by <c>itemText</c>/<c>itemNth</c> (as CDP).</summary>
    private static WebElement OptionOf(WebElement dom, ActionRequest request)
    {
        if (dom.Role == "option")
        {
            return dom;
        }

        var options = dom.Descendants().Where(n => n.Kind == BridgeNodeKind.Element && n.Role == "option").ToArray();
        WebElement? option;
        string wanted;
        if (request.ItemText is { } itemText)
        {
            option = options.FirstOrDefault(o => string.Equals(OptionText(o), itemText, StringComparison.Ordinal));
            wanted = $"'{itemText}'";
        }
        else
        {
            var selectable = options.Where(o => o.GetAttribute("disabled") is null && o.Parent?.GetAttribute("disabled") is null).ToArray();
            var nth = request.ItemNth ?? 0;
            option = nth >= 1 && nth <= selectable.Length ? selectable[nth - 1] : null;
            wanted = $"number {nth} (of {selectable.Length} selectable)";
        }

        if (option is null)
        {
            throw NotActionable("notFound", $"The select has no option {wanted}; nothing was selected.");
        }

        if (option.GetAttribute("disabled") is not null || (option.Parent?.Role == "optgroup" && option.Parent.GetAttribute("disabled") is not null))
        {
            throw NotActionable("notEnabled", "The option is disabled; nothing was selected.");
        }

        return option;
    }

    /// <summary>The text an option shows: its <c>label</c>, else its own text.</summary>
    private static string OptionText(WebElement option) => option.GetAttribute("label") is { Length: > 0 } label ? label : option.Text;
}
