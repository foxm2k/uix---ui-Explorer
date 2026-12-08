using System.Text;
using Uix.Core.Snapshots;

namespace Uix.Driver.Cdp;

/// <summary>Snapshot of a subtree for <c>page.snapshot</c> (S26, SPEC-PHASE5 §5).</summary>
public sealed partial class CdpDriver
{
    /// <summary>Upper bound of DOM nodes per snapshot (the result is then marked incomplete).</summary>
    public const int MaxSnapshotElements = 20000;

    /// <summary>Longest name collected from descendant text.</summary>
    private const int MaxCollectedName = 120;

    /// <summary>
    /// The element's control-view subtree from the page's DOM snapshot (no accessibility calls, no extra round trip when the snapshot is
    /// fresh). Names: <c>aria-label</c>, own text, <c>title</c>, <c>alt</c>, <c>placeholder</c>, for interactive elements without
    /// one the text of their descendants; labels from <c>label[for]</c> and enclosing <c>label</c>s. Values only for editable, enabled
    /// form fields that are no secret fields (<see cref="DomNode.IsSecretField"/>, invariant 19). Tags are <see cref="CdpNode"/>s.
    /// </summary>
    /// <param name="includeOffscreen">Otherwise offscreen elements are skipped with their subtree (like the compaction does).</param>
    public async Task<SnapshotSubtree> GetSnapshotAsync(CdpHandle handle, bool includeOffscreen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            throw new ArgumentException("The CDP driver root has no snapshot; use a page or an element.", nameof(handle));
        }

        return await GuardAsync(async () =>
        {
            var (_, snapshot, dom) = await ResolveAsync(handle, fresh: false, cancellationToken).ConfigureAwait(false);
            var labels = LabelsFor(snapshot.Document);
            var count = 1;
            var incomplete = false;
            var root = ToSnapshotElement(snapshot, dom, labels);
            var stack = new Stack<(DomNode Dom, SnapshotElement Element)>();
            stack.Push((dom, root));
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (node, element) = stack.Pop();
                var children = new List<(DomNode, SnapshotElement)>();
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
                    var converted = ToSnapshotElement(snapshot, child, labels);
                    element.Children.Add(converted);
                    children.Add((child, converted));
                }

                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push(children[i]);
                }
            }

            return new SnapshotSubtree(root, incomplete);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Offscreen for the snapshot: a shadow root has no layout box (<c>DOMSnapshot</c> has no node for it), its content is laid out in
    /// its host's, so it takes the host's state – otherwise the walk and the compaction dropped all shadow content (S29b).
    /// </summary>
    internal static bool IsOffscreen(DomNode dom) =>
        dom is { Kind: DomKind.ShadowRoot, Bounds: null } ? dom.Parent?.IsOffscreen ?? true : dom.IsOffscreen;

    /// <summary>Interactive in the snapshot (<see cref="CdpVocabulary.IsInteractiveElement"/>, shared with <c>web</c>).</summary>
    internal static bool IsInteractive(DomNode dom) => CdpVocabulary.IsInteractiveElement(dom.Role, dom.GetAttribute);

    private static SnapshotElement ToSnapshotElement(PageSnapshot snapshot, DomNode dom, IReadOnlyDictionary<string, string> labels)
    {
        var node = CdpNode.Of(snapshot, dom);
        var interactive = node.IsEntryRoot || IsInteractive(dom);
        // A textarea's text content is its (default) value, not its name: it never names the element, so a secret or read-only
        // textarea cannot leak through the name what the value rules keep out (invariant 19).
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
        var secret = dom.IsSecretField;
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

        if (secret)
        {
            states |= SnapshotStates.Password;
        }

        // Values: only editable, enabled, non-secret fields; never checkboxes/radios/buttons (their state says it all).
        string? value = null;
        if (field && !secret && !disabled && !readOnly && !IsButtonLike(dom) && dom.InputValue is { Length: > 0 } input)
        {
            value = input;
        }

        string? label = null;
        if (field && dom.GetAttribute("id") is { Length: > 0 } id && labels.TryGetValue(id, out var forLabel))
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
            Value = value,
            LabeledBy = label,
            Bounds = node.Bounds,
            States = states,
            IsInteractive = interactive,
            Tag = node,
        };
    }

    private static bool IsButtonLike(DomNode dom) =>
        dom.Role == "input" && dom.GetAttribute("type")?.Trim().ToLowerInvariant() is "checkbox" or "radio" or "button" or "submit" or "reset" or "image" or "file" or "hidden" or "color" or "range";

    /// <summary><c>label[for]</c> texts of a document by target id (first wins), collected once per snapshot.</summary>
    private static Dictionary<string, string> LabelsFor(DomNode document)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in document.Descendants())
        {
            if (node.Role == "label" && node.GetAttribute("for") is { Length: > 0 } target && CollectText(node) is { } text)
            {
                labels.TryAdd(target, text);
            }
        }

        return labels;
    }

    private static string? EnclosingLabel(DomNode dom)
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

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>A textarea's text is its (default) value: it never becomes a name or label (invariant 19, e.g. a one-time code).</summary>
    private static bool IsTextArea(DomNode dom) => string.Equals(dom.Role, "textarea", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Own and descendant text in document order, whitespace-normalised, at most <see cref="MaxCollectedName"/> characters; the content
    /// of textareas is left out (<see cref="IsTextArea"/>).
    /// </summary>
    private static string? CollectText(DomNode dom)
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

            if (node.IsControl && !IsTextArea(node) && !InTextArea(node, dom))
            {
                Append(node.Text);
            }
        }

        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text.Length > MaxCollectedName ? text[..MaxCollectedName] : text;

        static bool InTextArea(DomNode node, DomNode stop)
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
