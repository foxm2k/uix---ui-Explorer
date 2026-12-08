using System.Text;
using Uix.Core.Snapshots;
using Uix.Driver.Cdp;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>Snapshot of a subtree for <c>page.snapshot</c> / <c>page.annotatedScreenshot</c> (S29b, SPEC-PHASE6 §10).</summary>
public sealed partial class WebDriver
{
    /// <summary>Upper bound of DOM nodes per snapshot (the result is then marked incomplete), as for CDP.</summary>
    public const int MaxSnapshotElements = CdpDriver.MaxSnapshotElements;

    /// <summary>Longest name collected from descendant text.</summary>
    private const int MaxCollectedName = 120;

    /// <summary>
    /// The element's control-view subtree from one tab snapshot of the extension (no extra round trip when it is fresh), with the rules
    /// of the CDP snapshot: interactivity as <see cref="CdpVocabulary.IsInteractiveElement"/>, names from the extension's accessible
    /// name approximation, own text, <c>title</c>, <c>alt</c>, <c>placeholder</c> and – for interactive elements without one – the text
    /// of their descendants; labels from <c>label[for]</c> and enclosing <c>label</c>s; states (disabled, checked, selected, expanded,
    /// read-only, <c>password</c> for secret fields). <b>Never a value</b>: the extension sends none (invariant 19), and a textarea's
    /// text (its default value) never names it. Tags are <see cref="WebNode"/>s. A tab that cannot be read (no site access, not
    /// scriptable) or with frames that could not be linked gives an incomplete result.
    /// </summary>
    /// <param name="includeOffscreen">Otherwise offscreen elements are skipped with their subtree (like the compaction does).</param>
    public async Task<SnapshotSubtree> GetSnapshotAsync(WebHandle handle, bool includeOffscreen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            throw new ArgumentException("The web driver root has no snapshot; use a tab or an element.", nameof(handle));
        }

        if (handle.IsEntryRoot && !includeOffscreen && await PageOfAsync(handle, cancellationToken).ConfigureAwait(false) is { Widget: null } hidden)
        {
            // A background tab (or a minimised window) is offscreen as a whole: no DOM snapshot for it (one bridge round trip per tab).
            return new SnapshotSubtree(EntryElement(WebNode.EntryRoot(hidden, null)));
        }

        var (snapshot, dom) = await ResolveAsync(handle, Options.SnapshotLifetime, cancellationToken).ConfigureAwait(false);
        var page = snapshot.Page;
        if (dom is null)
        {
            // The tab's entry root without content (no site access, not scriptable): the reason is in the skipped list.
            return new SnapshotSubtree(EntryElement(WebNode.EntryRoot(page, null)), Incomplete: true);
        }
        var labels = LabelsFor(snapshot.Document!);
        var count = 1;
        var incomplete = snapshot.Skipped.Count > 0;
        var root = ToSnapshotElement(snapshot, dom, labels, isRoot: true);
        var stack = new Stack<(WebElement Dom, SnapshotElement Element)>();
        stack.Push((dom, root));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, element) = stack.Pop();
            var children = new List<(WebElement, SnapshotElement)>();
            foreach (var child in node.ControlChildren)
            {
                if (!includeOffscreen && IsOffscreen(child))
                {
                    continue;
                }

                if (count >= MaxSnapshotElements)
                {
                    incomplete = true;
                    break;
                }

                count++;
                var converted = ToSnapshotElement(snapshot, child, labels, isRoot: false);
                element.Children.Add(converted);
                children.Add((child, converted));
            }

            for (var i = children.Count - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }

        return new SnapshotSubtree(root, incomplete);
    }

    /// <summary>A tab's entry root alone (no content read).</summary>
    private static SnapshotElement EntryElement(WebNode entry) => new()
    {
        Tech = TechName,
        Role = entry.Role,
        Name = entry.DisplayName,
        Process = entry.Page!.ProcessName,
        ProcessId = entry.Page.ProcessId,
        Bounds = entry.Bounds,
        States = entry.IsOffscreen ? SnapshotStates.Offscreen : SnapshotStates.None,
        IsInteractive = true,
        Tag = entry,
    };

    /// <summary>The tab of an entry root from the cached tab list (no DOM snapshot); <c>null</c> if the session or tab is gone.</summary>
    private async Task<WebPage?> PageOfAsync(WebHandle handle, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(handle.SessionKey, out var session) || session.IsClosed)
        {
            return null;
        }

        try
        {
            return (await session.PagesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.TabId == handle.TabId);
        }
        catch (Exception ex) when (ex is BridgeException or BridgeClosedException or TimeoutException)
        {
            return null; // ResolveAsync reports it properly
        }
    }

    private static SnapshotElement ToSnapshotElement(WebPageSnapshot snapshot, WebElement dom, IReadOnlyDictionary<(string, string), string> labels, bool isRoot)
    {
        var node = WebNode.Of(snapshot, dom);
        var interactive = node.IsEntryRoot || CdpVocabulary.IsInteractiveElement(dom.Role, dom.GetAttribute);
        // A textarea's text is its (default) value: it never names the element (invariant 19; the extension does not send it either).
        var isTextArea = IsTextArea(dom);
        var name = isTextArea
            ? dom.AxName ?? NonEmpty(dom.GetAttribute("aria-label")) ?? NonEmpty(dom.GetAttribute("title")) ?? NonEmpty(dom.GetAttribute("placeholder"))
            : node.DisplayName;
        if (name is null && interactive && !node.IsEntryRoot && !isTextArea)
        {
            name = CollectText(dom);
        }

        var states = IsOffscreen(dom) ? SnapshotStates.Offscreen : SnapshotStates.None;
        var disabled = dom.GetAttribute("disabled") is not null || string.Equals(dom.GetAttribute("aria-disabled"), "true", StringComparison.OrdinalIgnoreCase);
        var readOnly = dom.GetAttribute("readonly") is not null || string.Equals(dom.GetAttribute("aria-readonly"), "true", StringComparison.OrdinalIgnoreCase);
        if (disabled)
        {
            states |= SnapshotStates.Disabled;
        }

        if (dom.IsChecked || string.Equals(dom.GetAttribute("aria-checked"), "true", StringComparison.OrdinalIgnoreCase))
        {
            states |= SnapshotStates.Checked;
        }

        if (dom.IsSelected || string.Equals(dom.GetAttribute("aria-selected"), "true", StringComparison.OrdinalIgnoreCase))
        {
            states |= SnapshotStates.Selected;
        }

        if (dom.GetAttribute("aria-expanded") is { } expanded)
        {
            states |= string.Equals(expanded, "true", StringComparison.OrdinalIgnoreCase) ? SnapshotStates.Expanded : SnapshotStates.Collapsed;
        }

        var field = dom.Role is "input" or "textarea" or "select";
        if (readOnly && field)
        {
            states |= SnapshotStates.ReadOnly;
        }

        if (dom.IsSensitive)
        {
            states |= SnapshotStates.Password;
        }

        string? label = null;
        if (field && dom.GetAttribute("id") is { Length: > 0 } id && labels.TryGetValue((dom.DocumentId, id), out var forLabel))
        {
            label = forLabel;
        }
        else if (field && EnclosingLabel(dom) is { } enclosing)
        {
            label = enclosing;
        }

        return new SnapshotElement
        {
            Tech = TechName,
            Role = node.Role,
            Name = name,
            LabeledBy = label,
            // The root carries the browser process (marks check visibility against its windows); below it, it is inherited.
            Process = isRoot ? snapshot.Page.ProcessName : null,
            ProcessId = isRoot ? snapshot.Page.ProcessId : 0,
            Bounds = node.Bounds,
            States = states,
            IsInteractive = interactive,
            Tag = node,
        };
    }

    /// <summary><c>label[for]</c> texts by (document, target id), first wins, collected once per snapshot (frames have their own ids).</summary>
    private static Dictionary<(string, string), string> LabelsFor(WebElement document)
    {
        var labels = new Dictionary<(string, string), string>();
        foreach (var node in new[] { document }.Concat(document.Descendants()))
        {
            if (node.Role == "label" && node.GetAttribute("for") is { Length: > 0 } target && CollectText(node) is { } text)
            {
                labels.TryAdd((node.DocumentId, target), text);
            }
        }

        return labels;
    }

    private static string? EnclosingLabel(WebElement dom)
    {
        for (var parent = dom.Parent; parent is not null && parent.Role != "document"; parent = parent.Parent)
        {
            if (parent.Role == "label")
            {
                return CollectText(parent);
            }
        }

        return null;
    }

    /// <summary>
    /// Offscreen for the snapshot: a shadow root has no box of its own (offscreen by rectangle), its content is laid out in its host's,
    /// so it takes the host's state – otherwise the walk and the compaction would drop all shadow content.
    /// </summary>
    private static bool IsOffscreen(WebElement dom) =>
        dom is { Kind: BridgeNodeKind.ShadowRoot, Bounds: null } ? dom.Parent?.IsOffscreen ?? true : dom.IsOffscreen;

    private static bool IsTextArea(WebElement dom) => string.Equals(dom.Role, "textarea", StringComparison.OrdinalIgnoreCase);

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// Own and descendant text in document order (control view, within the same document), whitespace-normalised, at most
    /// <see cref="MaxCollectedName"/> characters; textareas contribute nothing.
    /// </summary>
    private static string? CollectText(WebElement dom)
    {
        var builder = new StringBuilder();
        if (!IsTextArea(dom))
        {
            Append(dom.Text);
        }

        foreach (var node in dom.Descendants())
        {
            if (builder.Length >= MaxCollectedName)
            {
                break;
            }

            if (node.IsControl && node.DocumentId == dom.DocumentId && !IsTextArea(node) && !InTextArea(node, dom))
            {
                Append(node.Text);
            }
        }

        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text.Length > MaxCollectedName ? text[..MaxCollectedName] : text;

        static bool InTextArea(WebElement node, WebElement stop)
        {
            for (var parent = node.Parent; parent is not null && !ReferenceEquals(parent, stop); parent = parent.Parent)
            {
                if (IsTextArea(parent))
                {
                    return true;
                }
            }

            return false;
        }

        void Append(string text)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(text);
        }
    }
}
