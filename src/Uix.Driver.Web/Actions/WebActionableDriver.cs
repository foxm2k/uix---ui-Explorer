using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Actions;

/// <summary>
/// The web side of the action pipeline (SPEC-PHASE6 §8.3, §9): reads the target state for the waiter and for <c>dryRun</c> – read
/// commands only (a fresh snapshot, <c>dom.state</c> in the element's frame, <c>dom.hitTest</c>) – and chooses the semantic method.
/// Semantic web actions run in the content script and need neither the OS mouse nor the foreground; their events are synthetic
/// (warning <c>SyntheticEvents</c>). <c>sendKeys</c> has no semantic path: synthetic keys neither type nor trigger default actions.
/// URLs for <c>allowedOrigins</c> are the browser's (<c>webNavigation</c>), never the page's own <c>location</c>.
/// </summary>
public sealed class WebActionableDriver(WebDriver driver) : IActionableDriver
{
    public const string ClickMethod = "web.click";
    public const string InsertTextMethod = "web.insertText";
    public const string SelectOptionMethod = "web.selectOption";
    public const string FocusMethod = "web.focus";

    public string Tech => WebDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var handle = Handle(node);
        if (handle.IsDriverRoot)
        {
            return new ActionTargetState { IsEnabled = true, IsOffscreen = true, UnsupportedDetail = "(the web driver root is no element)" };
        }

        var (session, snapshot, dom) = await driver.ResolveWithSessionAsync(handle, driver.Options.FreshLifetime, cancellationToken).ConfigureAwait(false);
        if (handle.IsEntryRoot || dom is null)
        {
            return new ActionTargetState
            {
                IsEnabled = true,
                IsOffscreen = true,
                ProcessId = snapshot.Page.ProcessId,
                UnsupportedDetail = "(the page itself; target an element of the page)",
                PageUrl = PageUrl(snapshot),
                DocumentUrl = PageUrl(snapshot),
            };
        }

        var state = await ReadDomStateAsync(session, Target(snapshot, dom), cancellationToken).ConfigureAwait(false);
        return StateFor(snapshot, dom, state, request, driver.Host);
    }

    /// <summary>
    /// The recorder's field value (S29b): web values never leave the page – a sensitive field is <see cref="FieldValue.Secret"/>,
    /// everything else not readable yet.
    /// </summary>
    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        var handle = Handle(node);
        if (handle.IsDriverRoot || handle.IsEntryRoot)
        {
            return FieldValue.Unsupported;
        }

        var (_, dom) = await driver.ResolveAsync(handle, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        return dom is { IsSensitive: true } ? FieldValue.Secret : FieldValue.Unsupported;
    }

    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var handle = Handle(node);
        if (handle.IsDriverRoot || handle.IsEntryRoot)
        {
            return false;
        }

        // Hardware input goes through the OS windows: the top-level window under the point must be the browser's.
        if (mode == ActionMode.Hardware)
        {
            var expected = state.TopLevelWindow != 0 ? driver.Host.ProcessOfWindow(state.TopLevelWindow) : state.ProcessId;
            var root = driver.Host.RootProcessAt(point.X, point.Y);
            if (root == 0 || root != expected)
            {
                return false;
            }
        }

        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var (session, snapshot, dom) = await driver.ResolveWithSessionAsync(handle, attempt == 0 ? driver.Options.FreshLifetime : TimeSpan.Zero, cancellationToken)
                    .ConfigureAwait(false);
                if (dom is null || snapshot.Metrics is not { } metrics || snapshot.Page.Widget is not { } widget)
                {
                    return false;
                }

                var (x, y) = CdpGeometry.ToCss(point.X, point.Y, metrics, widget.Viewport.X, widget.Viewport.Y);
                var hit = await session.HitTestAsync(snapshot.Page.TabId, x, y, cancellationToken).ConfigureAwait(false);
                if (hit.FrameId < 0)
                {
                    return false;
                }

                if (snapshot.Find(hit.FrameId, hit.Index) is { } found && (hit.DocumentId is null || found.DocumentId == hit.DocumentId))
                {
                    return IsSelfOrDescendant(found, dom);
                }
            }
        }
        catch (BridgeClosedException ex)
        {
            throw new ElementStaleException("The browser of this element disconnected.", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.Timeout)
        {
            throw new TimeoutException($"The tab of this element did not answer in time ({ex.Message}).", ex);
        }

        return false; // a node the snapshot does not know yet (the page changed): not reachable now
    }

    /// <summary>The state of a page element for a request (pure; unit-tested). Never reads or reports a value.</summary>
    internal static ActionTargetState StateFor(WebPageSnapshot snapshot, WebElement dom, DomStateResult state, ActionRequest request, ICdpHost host)
    {
        var page = snapshot.Page;
        var pageVisible = snapshot.Metrics is { Visible: true } && page.Widget is not null;
        var (method, unsupported) = SemanticFor(dom, request, state.Focusable);
        return new ActionTargetState
        {
            IsEnabled = state.Enabled,
            IsOffscreen = dom.IsOffscreen || !pageVisible,
            Bounds = pageVisible ? dom.Bounds : null,
            IsEditable = state.Editable,
            IsSensitive = dom.IsSensitive || state.Sensitive,
            IsFocusable = state.Focusable,
            HasFocus = state.Focused,
            ProcessId = page.ProcessId,
            TopLevelWindow = page.AttachWindow != 0 ? host.RootWindow(page.AttachWindow) : 0,
            SemanticMethod = method,
            SemanticMayBlock = false,
            SemanticTargetsPoint = request.Kind is ActionKind.Click or ActionKind.Invoke,
            HardwarePossible = request.Kind is ActionKind.Click or ActionKind.Type or ActionKind.SendKeys,
            CanScrollIntoView = pageVisible && dom.Bounds is { IsEmpty: false },
            UnsupportedDetail = unsupported,
            DocumentUrl = dom.FrameUrl,
            PageUrl = PageUrl(snapshot),
        };
    }

    /// <summary>The tab's URL from the browser's view: the main frame's <c>webNavigation</c> URL, else the tab's.</summary>
    internal static string PageUrl(WebPageSnapshot snapshot) => snapshot.Document?.FrameUrl is { Length: > 0 } url ? url : snapshot.Page.Url;

    /// <summary>The bridge address of an element (without the approved URLs; <see cref="WebActionExecutor"/> adds them).</summary>
    internal static BridgeTarget Target(WebPageSnapshot snapshot, WebElement dom) =>
        new() { TabId = snapshot.Page.TabId, FrameId = dom.FrameId, DocumentId = dom.DocumentId, Index = dom.Index };

    internal static async Task<DomStateResult> ReadDomStateAsync(WebSession session, BridgeTarget target, CancellationToken cancellationToken)
    {
        DomStateResult state;
        try
        {
            state = await session.StateAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (BridgeClosedException ex)
        {
            throw new ElementStaleException("The browser of this element disconnected.", ex);
        }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCodes.Timeout)
        {
            throw new TimeoutException($"The tab of this element did not answer in time ({ex.Message}).", ex);
        }
        catch (BridgeException ex) when (ex.Code is BridgeErrorCodes.TabGone or BridgeErrorCodes.DocumentChanged)
        {
            throw new ElementStaleException($"The element is no longer in the page ({ex.Message}). Query the tree again.", ex);
        }
        catch (BridgeException ex)
        {
            throw new ElementAccessDeniedException($"The tab is not readable through the Uix extension: {ex.Message}", ex);
        }

        return state.Found ? state : throw new ElementStaleException("The element is no longer in the page (removed, or the page navigated). Query the tree again.");
    }

    private static (string? Method, string? Unsupported) SemanticFor(WebElement dom, ActionRequest request, bool focusable)
    {
        switch (request.Kind)
        {
            case ActionKind.Click or ActionKind.Invoke:
                return (ClickMethod, null);

            case ActionKind.Type:
                // Whether the element takes text is the "editable" check (notEditable), as for hardware typing.
                return (InsertTextMethod, null);

            case ActionKind.SendKeys:
                return (null, "(synthetic key events in a page neither type nor trigger default actions; sendKeys needs hardware input)");

            case ActionKind.Select:
                if (dom.Role == "select")
                {
                    return request.SelectsItemOfContainer
                        ? (SelectOptionMethod, null)
                        : (null, "(name the option with itemText/itemNth, or target the option itself)");
                }

                if (dom.Role == "option")
                {
                    return request.SelectsItemOfContainer
                        ? (null, "(the target is an option; itemText/itemNth name options of a select)")
                        : (SelectOptionMethod, null);
                }

                return (null, "(only <select> and <option> can be selected; click other list items)");

            case ActionKind.Focus:
                return focusable ? (FocusMethod, null) : (null, "(the element is not focusable)");

            default:
                return (null, null);
        }
    }

    internal static bool IsSelfOrDescendant(WebElement node, WebElement ancestor)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    internal static WebHandle Handle(INode node) => node is WebNode web
        ? web.Handle
        : throw new ArgumentException($"Not a web element: {node?.Tech ?? "null"}.", nameof(node));
}
