using Uix.Core.Actions;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp.Actions;

/// <summary>
/// The CDP side of the action pipeline (SPEC-PHASE4 §4.2, §5.8, §6.2): reads the target state for the waiter and for <c>dryRun</c>
/// – read tier only (a fresh page snapshot, the node's accessibility states, <c>DOM.getNodeForLocation</c>) – and chooses the
/// semantic method. CDP paths never block on a modal dialog and need neither the OS mouse nor the foreground: <c>auto</c> always
/// takes them; hardware input (<c>SendInput</c> at the physical place) only with an explicit <c>mode: hardware</c>.
/// </summary>
public sealed class CdpActionableDriver(CdpDriver driver) : IActionableDriver
{
    public const string InputMethod = "cdp.input";
    public const string InsertTextMethod = "cdp.insertText";
    public const string SelectOptionMethod = "cdp.selectOption";
    public const string FocusMethod = "cdp.focus";

    /// <summary><c>input</c> types that take text (anything else – checkbox, range, file, … – is not editable).</summary>
    private static readonly HashSet<string> s_textTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "text", "search", "email", "url", "tel", "password", "number",
    };

    /// <summary>Elements a <c>disabled</c> attribute disables (HTML form controls).</summary>
    private static readonly HashSet<string> s_disableable = new(StringComparer.Ordinal)
    {
        "button", "input", "select", "textarea", "option", "optgroup", "fieldset",
    };

    public string Tech => CdpDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var handle = Handle(node);
        if (handle.IsDriverRoot)
        {
            return new ActionTargetState { IsEnabled = true, IsOffscreen = true, UnsupportedDetail = "(the cdp driver root is no element)" };
        }

        var (browser, snapshot, dom) = await driver.ResolveAsync(handle, CdpBrowser.FreshLifetime, cancellationToken).ConfigureAwait(false);
        AxStates ax;
        try
        {
            ax = handle.IsEntryRoot ? AxStates.None : await browser.ReadAxStatesAsync(dom, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (CdpDriver.IsBrowserFailure(ex))
        {
            throw new ElementStaleException($"The browser or page of this element is gone ({ex.Message}).", ex);
        }

        return StateFor(snapshot, dom, ax, request, handle.IsEntryRoot, driver.Host);
    }

    /// <summary>
    /// The value of a form field from a fresh snapshot for the recorder; secret fields (<c>type=password</c>, <c>autocomplete</c>
    /// <c>*-password</c>/<c>one-time-code</c>) are never read (CLAUDE.md invariant 19). <c>contenteditable</c> has no value.
    /// </summary>
    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        var handle = Handle(node);
        if (handle.IsDriverRoot || handle.IsEntryRoot)
        {
            return FieldValue.Unsupported;
        }

        var (_, _, dom) = await driver.ResolveAsync(handle, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        if (dom.IsSecretField)
        {
            return FieldValue.Secret;
        }

        return dom.Role is "input" or "textarea" ? FieldValue.Of(dom.InputValue) : FieldValue.Unsupported;
    }

    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var handle = Handle(node);
        if (handle.IsDriverRoot || handle.IsEntryRoot)
        {
            return false;
        }

        // Hardware input goes through the OS windows: the top-level window under the point must be the browser's (CDP events do not).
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
                var (browser, snapshot, dom) = await driver.ResolveAsync(handle, attempt == 0 ? CdpBrowser.FreshLifetime : TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                if (await browser.HitTestAsync(snapshot, point.X, point.Y, cancellationToken, respectPointerEvents: true).ConfigureAwait(false) is { } hit)
                {
                    return IsSelfOrDescendant(hit, dom);
                }
            }
        }
        catch (Exception ex) when (CdpDriver.IsBrowserFailure(ex))
        {
            throw new ElementStaleException($"The browser or page of this element is gone ({ex.Message}).", ex);
        }

        return false; // nothing of this page at the point (or a node the snapshot does not know yet)
    }

    /// <summary>The state of a DOM node for a request (pure; unit-tested). Never reads or reports the value of a secret field.</summary>
    internal static ActionTargetState StateFor(PageSnapshot snapshot, DomNode dom, AxStates ax, ActionRequest request, bool entryRoot, ICdpHost host)
    {
        var page = snapshot.Page;
        var pageVisible = snapshot.Metrics is { Visible: true } && page.Widget is not null;
        var enabled = !entryRoot && !(ax.Flag("disabled") == true || IsDisabledByAttribute(dom));
        var editable = !entryRoot && IsEditable(dom, ax);
        var focusable = !entryRoot && (ax.Flag("focusable") ?? IsNaturallyFocusable(dom));
        var (method, unsupported) = entryRoot
            ? (null, "(the page itself; target an element of the page)")
            : SemanticFor(dom, request, focusable);
        return new ActionTargetState
        {
            IsEnabled = enabled,
            IsOffscreen = dom.IsOffscreen || !pageVisible,
            Bounds = pageVisible ? dom.Bounds : null,
            IsEditable = editable,
            IsSensitive = dom.IsSecretField,
            IsFocusable = focusable,
            HasFocus = ax.Ignored ? null : ax.Flag("focused") ?? false,
            ProcessId = page.ProcessId,
            TopLevelWindow = page.AttachWindow != 0 ? host.RootWindow(page.AttachWindow) : 0,
            SemanticMethod = method,
            SemanticMayBlock = false,
            SemanticTargetsPoint = request.Kind is ActionKind.Click or ActionKind.Invoke,
            HardwarePossible = !entryRoot && request.Kind is ActionKind.Click or ActionKind.Type or ActionKind.SendKeys,
            CanScrollIntoView = pageVisible && dom.Bounds is { IsEmpty: false } && !entryRoot,
            UnsupportedDetail = unsupported,
            DocumentUrl = dom.FrameUrl,
            PageUrl = snapshot.Document.FrameUrl is { Length: > 0 } url ? url : page.Url,
        };
    }

    private static (string? Method, string? Unsupported) SemanticFor(DomNode dom, ActionRequest request, bool focusable)
    {
        switch (request.Kind)
        {
            case ActionKind.Click or ActionKind.Invoke or ActionKind.SendKeys:
                return (InputMethod, null);

            case ActionKind.Type:
                // Whether the element takes text is the "editable" check (notEditable), as for hardware typing.
                return (InsertTextMethod, null);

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

    /// <summary>The value an editable element shows: the field value (never for secrets), or the text of a contenteditable element.</summary>
    internal static string? CurrentValue(DomNode dom)
    {
        if (dom.IsSecretField)
        {
            return null;
        }

        if (dom.Role is "input" or "textarea")
        {
            return dom.InputValue;
        }

        return IsContentEditable(dom) ? TextContent(dom) : null;
    }

    internal static bool IsTextField(DomNode dom) =>
        dom.Role == "textarea" || (dom.Role == "input" && s_textTypes.Contains(dom.GetAttribute("type")?.Trim() ?? ""));

    private static bool IsEditable(DomNode dom, AxStates ax)
    {
        if (ax.Flag("readonly") == true || (dom.GetAttribute("readonly") is not null && IsTextField(dom)))
        {
            return false;
        }

        return IsTextField(dom) || IsContentEditable(dom) || ax.Value("editable") is "plaintext" or "richtext";
    }

    private static bool IsContentEditable(DomNode dom)
    {
        for (var node = dom; node is not null && node.Kind == DomKind.Element; node = node.Parent)
        {
            if (node.GetAttribute("contenteditable") is { } value)
            {
                return value.Trim().ToLowerInvariant() is "" or "true" or "plaintext-only";
            }
        }

        return false;
    }

    private static bool IsDisabledByAttribute(DomNode dom)
    {
        if (s_disableable.Contains(dom.Role) && dom.GetAttribute("disabled") is not null)
        {
            return true;
        }

        // An option of a disabled optgroup, or a control inside a disabled fieldset (not in its first legend: rare, ignored).
        for (var parent = dom.Parent; parent is not null && parent.Kind == DomKind.Element; parent = parent.Parent)
        {
            if ((parent.Role == "fieldset" && s_disableable.Contains(dom.Role)) || (parent.Role == "optgroup" && dom.Role == "option"))
            {
                if (parent.GetAttribute("disabled") is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNaturallyFocusable(DomNode dom) =>
        dom.Role is "button" or "input" or "select" or "textarea" or "iframe" ||
        (dom.Role == "a" && dom.GetAttribute("href") is not null) ||
        dom.GetAttribute("tabindex") is not null || IsContentEditable(dom);

    private static string TextContent(DomNode dom)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var node in dom.Descendants())
        {
            if (node.Kind == DomKind.Text && node.NodeValue is { } text)
            {
                builder.Append(text);
            }
        }

        return builder.ToString();
    }

    private static bool IsSelfOrDescendant(DomNode node, DomNode ancestor)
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

    internal static CdpHandle Handle(INode node) => node is CdpNode cdp
        ? cdp.Handle
        : throw new ArgumentException($"Not a cdp element: {node?.Tech ?? "null"}.", nameof(node));
}
