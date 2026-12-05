using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using StreamJsonRpc;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Protocol.Schema;

namespace Uix.Mcp;

/// <summary>Arguments of <c>uix_pick</c> (MCP only: <c>picker.start</c> itself takes none).</summary>
public sealed record PickToolParams
{
    /// <summary>How long to wait for the user's click (default 60 s).</summary>
    public int? TimeoutMs { get; init; }

    /// <summary>Preferred driver while hovering (<c>picker.start { tech }</c>, SPEC-PHASE3 §3.5).</summary>
    public string? Tech { get; init; }
}

/// <summary>Defaults and limits of the MCP tools – deliberately smaller than the protocol's, to spare the agent's context.</summary>
public static class McpLimits
{
    public const int DefaultChildren = 50;
    public const int MaxChildren = 500;
    public const int DefaultMatches = 20;
    public const int MaxMatches = 200;
    public const int DefaultPickTimeoutMs = 60_000;
    public const int MinPickTimeoutMs = 1_000;
    public const int MaxPickTimeoutMs = 300_000;

    /// <summary>
    /// <c>uix_element_screenshot</c> <c>maxDimension</c>: the Claude API scales larger images down anyway (long edge ~1568 px),
    /// bigger ones only cost context.
    /// </summary>
    public const int DefaultScreenshotDimension = 1568;
    public const int MaxScreenshotDimension = 4096;

    /// <summary><c>uix_page_snapshot</c> (SPEC-PHASE5 §5.6): half the protocol's default nodes, two thirds of its characters.</summary>
    public const int DefaultSnapshotNodes = 150;
    public const int MaxSnapshotNodes = 500;
    public const int DefaultSnapshotChars = 8000;

    /// <summary><c>uix_annotated_screenshot</c>: fewer marks than the protocol allows keep the image readable for the model.</summary>
    public const int DefaultScreenshotMarks = 40;
    public const int MaxScreenshotMarks = 100;

    /// <summary>
    /// Client-side bound of one tool call, connect (and daemon auto-start, up to 15 s) included, on top of the daemon's own
    /// timeouts: a daemon that never answers must not hang the agent.
    /// </summary>
    public static readonly TimeSpan CallBudget = TimeSpan.FromSeconds(30);

    /// <summary>Added to the time a call may legitimately take (validate <c>timeoutMs</c>, pick <c>timeoutMs</c>).</summary>
    public static readonly TimeSpan CallMargin = TimeSpan.FromSeconds(20);

    public static TimeSpan BudgetFor(int expectedMs) =>
        TimeSpan.FromMilliseconds(expectedMs) + CallMargin > CallBudget ? TimeSpan.FromMilliseconds(expectedMs) + CallMargin : CallBudget;
}

/// <summary>A tool argument's MCP documentation, laid over the exported protocol schema (the shape itself is not changed).</summary>
internal sealed record ToolArgument(string Name, string Description, int? Default = null, int? Minimum = null, int? Maximum = null);

/// <summary>Text for the model plus the protocol result as structured content (and, for screenshots, the image).</summary>
internal sealed record ToolResult(string Text, object? Structured, bool IsError = false)
{
    /// <summary>Base64 PNG sent as an MCP <c>ImageContent</c> after the text.</summary>
    public string? ImagePngBase64 { get; init; }

    public static ToolResult Error(string text) => new(text, null, IsError: true);
}

internal sealed class ToolInputException(string message) : Exception(message);

/// <summary>
/// The MCP tools of SPEC §7.2. Each is a thin proxy for one protocol method (<c>uix_pick</c>: <c>picker.start</c> plus the
/// wait for <c>picked</c>/<c>cancelled</c>). <c>inputSchema</c> = <see cref="ProtocolSchema.BuildInputSchema"/> of the
/// method's params DTO (same exporter as <c>protocol/schema</c>), plus <c>additionalProperties: false</c> and descriptions,
/// defaults and ranges of the MCP layer. Arguments are deserialized into that DTO with <see cref="UixJson"/> rules
/// (unknown arguments rejected) and sent to the daemon unchanged, apart from the smaller MCP defaults.
/// </summary>
internal sealed partial class UixToolset
{
    private static readonly JsonSerializerOptions StrictJson = CreateStrictJson();

    private readonly DaemonGateway _gateway;
    private readonly McpLog _log;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _pickGate = new(1, 1);
    private readonly TimeSpan? _budgetOverride;
    private readonly IReadOnlyList<string>? _actionProcesses;

    /// <param name="budgetOverride">Tests: one fixed client-side budget for every call instead of <see cref="McpLimits"/>.</param>
    /// <param name="actionProcesses">
    /// <c>uix mcp --allow-actions --allow-process …</c>: the six action tools act only within this list (sent as <c>processScope</c>
    /// with every call, SPEC-PHASE4 §9, invariant 21). <c>null</c> = read-only: the Phase 3 tools plus the two page tools of S26.
    /// </param>
    public UixToolset(DaemonGateway gateway, McpLog log, TimeSpan? budgetOverride = null, IReadOnlyList<string>? actionProcesses = null)
    {
        _gateway = gateway;
        _budgetOverride = budgetOverride;
        _log = log;
        _actionProcesses = actionProcesses is { Count: > 0 } ? [.. actionProcesses] : null;
        DefineTools();
        DefinePageTools();
        if (_actionProcesses is not null)
        {
            DefineActionTools(_actionProcesses);
        }

        Tools = _entries.Values.Select(e => e.Tool).ToArray();
    }

    public IReadOnlyList<Tool> Tools { get; }

    /// <summary>Params DTO behind each tool (for contract tests).</summary>
    public IReadOnlyDictionary<string, Type> ParamsTypes => _entries.ToDictionary(e => e.Key, e => e.Value.ParamsType);

    public Task<CallToolResult> CallAsync(CallToolRequestParams request, CancellationToken cancellationToken)
    {
        if (!_entries.TryGetValue(request.Name, out var entry))
        {
            throw new McpProtocolException($"Unknown tool '{request.Name}'.", McpErrorCode.InvalidParams);
        }

        return entry.Invoke(request.Arguments, cancellationToken);
    }

    private void DefineTools()
    {
        var elementId = new ToolArgument("elementId", "Opaque element handle (\"e:N\") from another uix tool; valid while the daemon runs and the element exists.");
        var view = new ToolArgument("view", "Tree view: control (default, like the picker and selectors), raw (every element) or content.");

        Define<TreeRootsParams>(
            "uix_tree_roots", "Tree roots",
            "Root of the UI tree: the Windows desktop. Its children (uix_tree_children) are the top-level windows. Also lists " +
            "the drivers (uia, cdp, msaa, java) and whether each is ready, with the reason if not.",
            [view], ReadOnly("Tree roots"), _ => McpLimits.CallBudget, TreeRootsAsync);

        Define<TreeChildrenParams>(
            "uix_tree_children", "Tree children",
            $"Direct children of an element, paged (default {McpLimits.DefaultChildren}, at most {McpLimits.MaxChildren} per call). " +
            "The text tells how many there are and the offset of the next page. Under a window that the Java or CDP driver reads, " +
            "its entry points (java root, cdp #document per page) follow the UIA children. To find specific elements, prefer uix_selector_validate.",
            [elementId, view,
             new ToolArgument("offset", "Index of the first child to return.", Default: 0, Minimum: 0),
             new ToolArgument("limit", "Children per page.", McpLimits.DefaultChildren, 1, McpLimits.MaxChildren)],
            ReadOnly("Tree children"), _ => McpLimits.CallBudget, TreeChildrenAsync,
            p =>
            {
                CheckRange("limit", p.Limit, 1, McpLimits.MaxChildren);
                CheckRange("offset", p.Offset, 0, int.MaxValue);
                return p with { Limit = p.Limit ?? McpLimits.DefaultChildren };
            });

        Define<TreeAncestorsParams>(
            "uix_tree_ancestors", "Element path",
            "Path from the desktop down to and including the element (one line per level); for an element of another driver the " +
            "UIA path to its window, then that driver's path.",
            [elementId, view], ReadOnly("Element path"), _ => McpLimits.CallBudget, TreeAncestorsAsync);

        Define<ElementPropertiesParams>(
            "uix_element_properties", "Element properties",
            "All properties of an element: UI Automation properties (pattern properties prefixed, e.g. Toggle.ToggleState) and " +
            "supported patterns, or for an element of another driver that driver's properties (e.g. attr.* HTML attributes for cdp).",
            [elementId], ReadOnly("Element properties"), _ => McpLimits.CallBudget, ElementPropertiesAsync);

        Define<ElementFromPointParams>(
            "uix_element_from_point", "Element at point",
            "The element at a screen point (physical pixels), normalized like the picker (control view; text inside a button gives the button).",
            [new ToolArgument("x", "Screen x in physical pixels."), new ToolArgument("y", "Screen y in physical pixels."),
             new ToolArgument("tech", "Only an element of this driver (e.g. \"cdp\", \"msaa\", \"java\"); absent = the default choice (UIA, or the driver that owns the window).")],
            ReadOnly("Element at point"), _ => McpLimits.CallBudget, ElementFromPointAsync);

        Define<ElementScreenshotParams>(
            "uix_element_screenshot", "Element screenshot",
            "Captures an element (or a screen rectangle) as a PNG image, as the user sees it: a window covering the element " +
            "is in the image (the text then says 'occluded'); Uix highlights are never in it. The image is sent to the model, " +
            "so it may show whatever is on screen. Minimized, offscreen or scrolled-out elements give NotCapturable. " +
            $"Give exactly one of elementId or rect. The image is scaled down to maxDimension (default {McpLimits.DefaultScreenshotDimension}); " +
            "larger values cost context and busy images may exceed the model's per-image size limit.",
            [elementId,
             new ToolArgument("rect", "Screen rectangle { x, y, width, height } in physical pixels instead of an element."),
             new ToolArgument("padding", "Pixels added on every side (context around the element).", 0, 0, ProtocolLimits.MaxScreenshotPadding),
             new ToolArgument("maxDimension", "Longest edge of the image in pixels; larger captures are scaled down.",
                McpLimits.DefaultScreenshotDimension, ProtocolLimits.MinScreenshotDimension, McpLimits.MaxScreenshotDimension)],
            ReadOnly("Element screenshot"), _ => McpLimits.CallBudget, ElementScreenshotAsync,
            p =>
            {
                CheckRange("padding", p.Padding, 0, ProtocolLimits.MaxScreenshotPadding);
                CheckRange("maxDimension", p.MaxDimension, ProtocolLimits.MinScreenshotDimension, McpLimits.MaxScreenshotDimension);
                if ((p.ElementId is null) == (p.Rect is null))
                {
                    throw new ToolInputException("give exactly one of elementId or rect.");
                }

                return p with { MaxDimension = p.MaxDimension ?? McpLimits.DefaultScreenshotDimension };
            });

        Define<SelectorValidateParams>(
            "uix_selector_validate", "Find elements by selector",
            "Evaluates a selector on the live desktop: number of matches, candidates after each segment and the first matches " +
            $"(default {McpLimits.DefaultMatches}, at most {McpLimits.MaxMatches}). " + SelectorSyntax,
            [new ToolArgument("text", "The selector."),
             new ToolArgument("timeoutMs", "Budget of the evaluation in ms.", ProtocolLimits.DefaultValidateTimeoutMs, 1, ProtocolLimits.MaxValidateTimeoutMs),
             new ToolArgument("maxResults", "Matches to return (count is always the full number).", McpLimits.DefaultMatches, 1, McpLimits.MaxMatches),
             new ToolArgument("highlight", "Also highlight the first 50 matches on screen for 3 s.")],
            ReadOnly("Find elements by selector"),
            p => McpLimits.BudgetFor(p.TimeoutMs ?? ProtocolLimits.DefaultValidateTimeoutMs),
            SelectorValidateAsync,
            p =>
            {
                CheckRange("maxResults", p.MaxResults, 1, McpLimits.MaxMatches);
                CheckRange("timeoutMs", p.TimeoutMs, 1, ProtocolLimits.MaxValidateTimeoutMs);
                return p with { MaxResults = p.MaxResults ?? McpLimits.DefaultMatches };
            });

        Define<SelectorGenerateParams>(
            "uix_selector_generate", "Generate selector",
            "Generates a robust selector for an element (anchored at its top-level window, stable attributes only) and validates " +
            "that it matches exactly this element. Elements of other drivers get a selector that switches tech at their window " +
            "(window[…] >> cdp::button[attr.data-testid=\"save\"]); for a UIA element in browser content with a ready cdp driver the " +
            "CDP selector is the first alternative. Returns up to three alternatives and the SelectorModel (structured content).",
            [elementId], ReadOnly("Generate selector"),
            _ => McpLimits.BudgetFor(ProtocolLimits.GenerateTimeoutMs), SelectorGenerateAsync);

        Define<SelectorBuildParams>(
            "uix_selector_build", "Build selector from model",
            "Builds the canonical selector text from a SelectorModel (as returned by uix_selector_generate, with segments or " +
            "attributes switched via 'included', operators or values changed). Writing selector text directly and checking it " +
            "with uix_selector_validate works as well.",
            [new ToolArgument("model", "SelectorModel: segments from the top-level window to the target.")],
            ReadOnly("Build selector from model"), _ => McpLimits.CallBudget, SelectorBuildAsync);

        Define<HighlightShowParams>(
            "uix_highlight", "Highlight on screen",
            "Shows a coloured frame with label around elements or rectangles for the user to see (replaces the previous " +
            "highlight). Each target sets exactly one of elementId or rect. Read-only: the application is not touched.",
            [new ToolArgument("targets", "1-50 targets, each { elementId } or { rect: { x, y, width, height } } in physical pixels."),
             new ToolArgument("color", "Frame colour #RRGGBB (default #0091FF)."),
             new ToolArgument("label", "Label for every target (default for elements: role · name)."),
             new ToolArgument("durationMs", "How long the highlight stays.", ProtocolLimits.DefaultHighlightDurationMs, 1, ProtocolLimits.MaxHighlightDurationMs)],
            Annotate("Highlight on screen", readOnly: true), _ => McpLimits.CallBudget, HighlightAsync,
            p =>
            {
                CheckRange("durationMs", p.DurationMs, 1, ProtocolLimits.MaxHighlightDurationMs);
                return p;
            });

        Define<HighlightClearParams>(
            "uix_highlight_clear", "Clear highlight",
            "Removes the highlight (only the given one if highlightId is set).",
            [new ToolArgument("highlightId", "Highlight to remove (\"h:N\"); absent = whatever is shown.")],
            Annotate("Clear highlight", readOnly: true), _ => McpLimits.CallBudget, HighlightClearAsync);

        Define<PickToolParams>(
            "uix_pick", "Let the user pick an element",
            "Starts the interactive picker and waits until the user clicks an element (the click is swallowed; Esc cancels, " +
            "F2 pauses 3 s so menus can be opened). Tell the user what to click before calling. Returns the element, its path " +
            "and a generated selector.",
            [new ToolArgument("timeoutMs", "How long to wait for the click; the picker is cancelled afterwards.",
                McpLimits.DefaultPickTimeoutMs, McpLimits.MinPickTimeoutMs, McpLimits.MaxPickTimeoutMs),
             new ToolArgument("tech", "Preferred driver while hovering (e.g. \"cdp\" for web content, \"msaa\" for MSAA/IAccessible2; Java windows show Java elements anyway); where it has nothing, the UIA element is used.")],
            Annotate("Let the user pick an element", readOnly: false, idempotent: false),
            p => McpLimits.BudgetFor(p.TimeoutMs ?? McpLimits.DefaultPickTimeoutMs),
            PickAsync,
            p =>
            {
                CheckRange("timeoutMs", p.TimeoutMs, McpLimits.MinPickTimeoutMs, McpLimits.MaxPickTimeoutMs);
                return p with { TimeoutMs = p.TimeoutMs ?? McpLimits.DefaultPickTimeoutMs };
            });
    }

    internal const string SelectorSyntax =
        "Selector syntax (CSS-like): segments joined by '>' (direct child) or '>>' (any descendant), evaluated from the " +
        "desktop; without a leading '>>' the first segment matches top-level windows. A segment is a role or '*', optional " +
        "filters [key op \"value\", …] and an optional :nth(n) (1-based, per context). Roles are lower-case UI Automation " +
        "control types (window, pane, button, edit, document, text, list, listitem, tree, treeitem, menu, menuitem, tab, " +
        "tabitem, checkbox, radiobutton, combobox, …). Keys: aid (AutomationId), name, labeledby (name of the element's UIA " +
        "label), class, fw (framework id), process (image name). Spatial anchors before :nth find unnamed fields by a " +
        "label next to them: :right-of(anchor), :left-of(…), :above(…), :below(…), :near(anchor[, maxPx]) (near: default " +
        "100 px); the anchor is a selector relative to the segment's context ('>' prefix = direct child), matches are " +
        "ordered nearest first, e.g. window[aid=\"Login\"] >> edit:right-of(text[name=\"User:\"]) or " +
        "edit:below(text[name=\"Comment\"]):nth(1). Operators: = != =~ (.NET regex) *= (contains) ^= (prefix) $= (suffix) ~= (fuzzy: similar text, " +
        "tolerates typos and umlaut variants; not the same as =~). After a ~= string an optional threshold 0-1 (default " +
        "0.8, at most 3 decimals) sets how similar the value must be: [name~=\"Speichern\" 0.7]. A trailing ' i' makes the " +
        "comparison case-insensitive (after the threshold: [name~=\"rechnung\" 0.7 i]). Strings escape only \\\" and \\\\. " +
        "A filter without operator, [key], only requires the attribute to exist (also empty, e.g. [attr.disabled]). " +
        "Other technologies: a 'tech::' prefix switches the driver for that segment and the following ones, e.g. " +
        "window[process=\"msedge.exe\"] >> cdp::button[attr.data-testid=\"save\"]; foreign drivers have free attributes " +
        "under attr.* (HTML attributes for cdp, IAccessible2 object attributes for msaa). msaa:: reads MSAA/IAccessible2 objects of " +
        "any window (roles like push-button, list-item; simple elements have [childid=\"N\"]). java:: reads Swing/AWT windows through the " +
        "Java Access Bridge (roles like push-button, text, page-tab; keys name, description, vname = name computed from a label; no attr.*), " +
        "e.g. window[class=\"SunAwtFrame\"] >> java::push-button[name=\"OK\"]; Java windows answer hit tests and picks with Java " +
        "elements even without a tech. Without a prefix everything is UIA. " +
        "Example: window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"SaveButton\"]";

    // ----- handlers -------------------------------------------------------------------------------------------------

    private static async Task<ToolResult> TreeRootsAsync(UixClient client, TreeRootsParams p, CancellationToken ct)
    {
        var result = await client.TreeRootsAsync(p.View, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{ToolText.Plural(result.Nodes.Count, "root")}:");
        foreach (var node in result.Nodes)
        {
            text.AppendLine(ToolText.Node(node));
        }

        // Driver status as of the connection's system.hello (SPEC-PHASE3 §9): which tech:: prefixes work here.
        text.AppendLine(ToolText.Drivers(client.Server));

        if (result.Nodes.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"Top-level windows: uix_tree_children with elementId={result.Nodes[0].ElementId}.");
        }

        return new ToolResult(text.ToString().TrimEnd(), result);
    }

    private static async Task<ToolResult> TreeChildrenAsync(UixClient client, TreeChildrenParams p, CancellationToken ct)
    {
        var result = await client.TreeChildrenAsync(p, ct).ConfigureAwait(false);
        var offset = p.Offset ?? 0;
        var count = result.Nodes.Count;
        var viewName = (p.View ?? TreeView.Control).ToString().ToLowerInvariant();
        var text = new StringBuilder();
        if (count == 0)
        {
            text.Append(result.Total == 0
                ? $"{p.ElementId} has no children in the {viewName} view."
                : string.Create(CultureInfo.InvariantCulture, $"No children at offset {offset}: {p.ElementId} has {result.Total}."));
            return new ToolResult(text.ToString(), result);
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"Children {offset + 1}-{offset + count} of {result.Total} of {p.ElementId} ({viewName} view):");
        foreach (var node in result.Nodes)
        {
            text.AppendLine(ToolText.Node(node));
        }

        if (offset + count < result.Total)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"{result.Total - offset - count} more: call uix_tree_children again with offset={offset + count}.");
        }

        return new ToolResult(text.ToString().TrimEnd(), result);
    }

    private static async Task<ToolResult> TreeAncestorsAsync(UixClient client, TreeAncestorsParams p, CancellationToken ct)
    {
        var result = await client.TreeAncestorsAsync(p.ElementId, p.View, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Path from the desktop to {p.ElementId} ({ToolText.Plural(result.Nodes.Count, "level")}):");
        for (var i = 0; i < result.Nodes.Count; i++)
        {
            text.Append(' ', 2 * i).AppendLine(ToolText.Node(result.Nodes[i]));
        }

        return new ToolResult(text.ToString().TrimEnd(), result);
    }

    private static async Task<ToolResult> ElementPropertiesAsync(UixClient client, ElementPropertiesParams p, CancellationToken ct)
    {
        var result = await client.ElementPropertiesAsync(p.ElementId, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{ToolText.Plural(result.Properties.Count, "property", "properties")} of {p.ElementId}:");
        foreach (var property in result.Properties)
        {
            text.Append(property.Name).Append(": ").AppendLine(property.Value is null ? "" : ToolText.Shorten(property.Value, ToolText.MaxValueLength));
        }

        text.Append("Patterns: ").Append(result.Patterns.Count == 0 ? "(none)" : string.Join(", ", result.Patterns));
        return new ToolResult(text.ToString(), result);
    }

    private static async Task<ToolResult> ElementFromPointAsync(UixClient client, ElementFromPointParams p, CancellationToken ct)
    {
        var result = await client.ElementFromPointAsync(p.X, p.Y, p.Tech, ct).ConfigureAwait(false);
        return new ToolResult(string.Create(CultureInfo.InvariantCulture, $"Element at {p.X},{p.Y}:\n{ToolText.Node(result.Node)}"), result);
    }

    private static async Task<ToolResult> ElementScreenshotAsync(UixClient client, ElementScreenshotParams p, CancellationToken ct)
    {
        var result = await client.ElementScreenshotAsync(p, ct).ConfigureAwait(false);
        var r = result.Rect;
        var text = new StringBuilder();
        text.Append(p.ElementId is { } id ? $"Screenshot of {id}" : "Screenshot of the rectangle")
            .Append(CultureInfo.InvariantCulture, $": {result.Width}x{result.Height} px PNG of the screen area {r.X},{r.Y},{r.Width},{r.Height} (physical pixels)");
        if (result.Scale < 1)
        {
            text.Append(CultureInfo.InvariantCulture, $", scaled by {result.Scale}");
        }

        text.Append('.');
        if (result.Occluded == true)
        {
            text.Append(" Occluded: another window covers part of the element; the image shows what is on top.");
        }

        // structuredContent without the image data: the image is already in the ImageContent (SPEC-PHASE2 §3.4).
        var structured = JsonSerializer.SerializeToNode(result, UixJson.Options)!.AsObject();
        structured.Remove("data");
        return new ToolResult(text.ToString(), structured) { ImagePngBase64 = result.Data };
    }

    private static async Task<ToolResult> SelectorValidateAsync(UixClient client, SelectorValidateParams p, CancellationToken ct)
    {
        SelectorValidateResult result;
        try
        {
            result = await client.SelectorValidateAsync(p, ct).ConfigureAwait(false);
        }
        catch (UixRpcException ex) when (ex.Code == UixErrorCodes.SelectorSyntax)
        {
            return await SyntaxErrorAsync(client, p.Text, ex, ct).ConfigureAwait(false);
        }

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{ToolText.Plural(result.Count, "match", "matches")} in {result.DurationMs} ms");
        text.AppendLine(result.HighlightId is { } h ? $", highlighted ({h})." : ".");
        if (result.Segments.Count > 0)
        {
            text.Append("Candidates per segment: ")
                .AppendLine(string.Join(" | ", result.Segments.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Text} -> {s.Candidates}") +
                    string.Concat((s.Anchors ?? []).Select(a => string.Create(CultureInfo.InvariantCulture, $" (anchor {a.Index + 1}: {a.Text} -> {a.Candidates})"))))));
        }

        if (result.Matches.Count > 0)
        {
            text.AppendLine(result.Truncated
                ? string.Create(CultureInfo.InvariantCulture, $"First {result.Matches.Count} of {result.Count} matches:")
                : "Matches:");
            foreach (var node in result.Matches)
            {
                text.AppendLine(ToolText.Node(node));
            }

            if (result.Truncated)
            {
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"{result.Count - result.Matches.Count} more not shown: make the selector more specific or raise maxResults (at most {McpLimits.MaxMatches}).");
            }
        }

        var errors = result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        if (result.Count == 0 && !errors)
        {
            text.AppendLine("No match: the first segment with 0 candidates is where the selector stops matching.");
        }

        ToolText.Diagnostics(text, result.Diagnostics);
        return new ToolResult(text.ToString().TrimEnd(), result, IsError: errors);
    }

    private static async Task<ToolResult> SyntaxErrorAsync(UixClient client, string selector, UixRpcException ex, CancellationToken ct)
    {
        var text = new StringBuilder();
        try
        {
            var parsed = await client.SelectorParseAsync(selector, ct).ConfigureAwait(false);
            text.AppendLine("SelectorSyntax: the selector does not parse.");
            ToolText.Diagnostics(text, parsed.Diagnostics);
            if (parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } first)
            {
                ToolText.Caret(text, selector, first);
            }
        }
        catch (UixRpcException)
        {
            text.Append("SelectorSyntax: ").AppendLine(ex.Message);
        }

        text.Append(SelectorSyntax);
        return ToolResult.Error(text.ToString());
    }

    private static async Task<ToolResult> SelectorGenerateAsync(UixClient client, SelectorGenerateParams p, CancellationToken ct)
    {
        var result = await client.SelectorGenerateAsync(p.ElementId, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        text.AppendLine(result.Unique
            ? $"Selector for {p.ElementId} (unique, validated):"
            : $"Selector for {p.ElementId} (NOT unique: no stable attributes single it out):");
        text.Append("  ").AppendLine(result.Text);
        if (result.Alternatives.Count > 0)
        {
            text.AppendLine("Alternatives:");
            foreach (var alternative in result.Alternatives)
            {
                text.Append("  ").AppendLine(alternative);
            }
        }

        text.Append(CultureInfo.InvariantCulture,
            $"The SelectorModel ({ToolText.Plural(result.Model.Segments.Count, "segment")}, structured content) can be edited and passed to uix_selector_build.");
        return new ToolResult(text.ToString(), result);
    }

    private static async Task<ToolResult> SelectorBuildAsync(UixClient client, SelectorBuildParams p, CancellationToken ct)
    {
        var result = await client.SelectorBuildAsync(p.Model, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        text.Append("Selector: ").AppendLine(result.Text.Length == 0 ? "(empty)" : result.Text);
        ToolText.Diagnostics(text, result.Diagnostics);
        return new ToolResult(text.ToString().TrimEnd(), result, IsError: result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error));
    }

    private static async Task<ToolResult> HighlightAsync(UixClient client, HighlightShowParams p, CancellationToken ct)
    {
        var result = await client.HighlightShowAsync(p, ct).ConfigureAwait(false);
        var duration = p.DurationMs ?? ProtocolLimits.DefaultHighlightDurationMs;
        return new ToolResult(
            string.Create(CultureInfo.InvariantCulture,
                $"Highlight {result.HighlightId} shows {ToolText.Plural(p.Targets.Count, "target")} for {duration} ms (offscreen elements are skipped). uix_highlight_clear removes it earlier."),
            result);
    }

    private static async Task<ToolResult> HighlightClearAsync(UixClient client, HighlightClearParams p, CancellationToken ct)
    {
        await client.HighlightClearAsync(p.HighlightId, ct).ConfigureAwait(false);
        return new ToolResult(p.HighlightId is null ? "Highlight cleared." : $"Highlight {p.HighlightId} cleared (if it was still shown).", Uix.Protocol.Dtos.EmptyResult.Instance);
    }

    private async Task<ToolResult> PickAsync(UixClient client, PickToolParams p, CancellationToken ct)
    {
        if (!await _pickGate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
        {
            return ToolResult.Error("A pick is already running; uix_pick handles one pick at a time.");
        }

        var outcome = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPicked(PickerPickedNotification n) => outcome.TrySetResult(n);
        void OnCancelled(PickerCancelledNotification n) => outcome.TrySetResult(n);
        client.PickerPicked += OnPicked;
        client.PickerCancelled += OnCancelled;
        var cancelSent = false;
        try
        {
            await client.PickerStartAsync(p.Tech, ct).ConfigureAwait(false);
            _log.Info("picker started, waiting for the user's click");
            var timeout = TimeSpan.FromMilliseconds(p.TimeoutMs ?? McpLimits.DefaultPickTimeoutMs);
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var first = await Task.WhenAny(outcome.Task, client.Completion, Task.Delay(timeout, wait.Token)).ConfigureAwait(false);
                await wait.CancelAsync().ConfigureAwait(false);
                if (first == client.Completion && !outcome.Task.IsCompleted)
                {
                    throw new ConnectionLostException();
                }
            }

            if (!outcome.Task.IsCompleted)
            {
                cancelSent = true;
                await CancelPickerAsync(client).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                // Timeout: the daemon answers our cancel with picked (the click came just before, path and selector take up
                // to 3 s) or with cancelled (request). A pick that raced the timeout is not lost.
                await Task.WhenAny(outcome.Task, client.Completion, Task.Delay(PickSettleTime, ct)).ConfigureAwait(false);
                if (outcome.Task is not { IsCompletedSuccessfully: true, Result: PickerPickedNotification })
                {
                    return ToolResult.Error(string.Create(CultureInfo.InvariantCulture,
                        $"Nothing was picked within {timeout.TotalSeconds:0} s, so the picker was cancelled. Ask the user to hover the element and click it, then call uix_pick again."));
                }
            }

            return outcome.Task.Result switch
            {
                PickerPickedNotification picked => Picked(picked),
                PickerCancelledNotification cancelled => ToolResult.Error(cancelled.Reason switch
                {
                    PickerCancelReason.User => "The user cancelled the pick (Esc). Nothing was picked.",
                    PickerCancelReason.Shutdown => "The pick ended because the Uix daemon is shutting down.",
                    _ => "The pick was cancelled by another client (picker.cancel).",
                }),
                _ => throw new InvalidOperationException("unexpected pick outcome"),
            };
        }
        catch (OperationCanceledException) when (!cancelSent)
        {
            await CancelPickerAsync(client).ConfigureAwait(false);
            throw;
        }
        finally
        {
            client.PickerPicked -= OnPicked;
            client.PickerCancelled -= OnCancelled;
            _pickGate.Release();
        }
    }

    /// <summary>How long a timed-out pick waits for the daemon's final notification after <c>picker.cancel</c>.</summary>
    private static readonly TimeSpan PickSettleTime = TimeSpan.FromMilliseconds(ProtocolLimits.PickerGenerateTimeoutMs + 1000);

    private static ToolResult Picked(PickerPickedNotification picked)
    {
        var text = new StringBuilder();
        text.Append("Picked: ").AppendLine(ToolText.Node(picked.Node));
        text.Append("Path: ").AppendLine(ToolText.Path(picked.Ancestors));
        if (picked.Selector is { } selector)
        {
            text.Append(picked.Unique == true ? "Selector (unique, validated): " : "Selector (NOT unique): ").Append(selector);
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Selector: not generated within the pick budget; call uix_selector_generate with elementId={picked.Node.ElementId}.");
        }

        return new ToolResult(text.ToString(), picked);
    }

    private async Task CancelPickerAsync(UixClient client)
    {
        if (client.Completion.IsCompleted)
        {
            return;
        }

        try
        {
            // WaitAsync: StreamJsonRpc keeps waiting for a response after a cancellation, the token alone bounds nothing.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await client.PickerCancelAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UixRpcException or OperationCanceledException or ConnectionLostException or ObjectDisposedException or IOException)
        {
            // Best effort: closing the connection also ends the picker (invariant 4a).
            _log.Debug($"picker.cancel failed: {ex.Message}");
        }
    }

    // ----- plumbing -------------------------------------------------------------------------------------------------

    private void Define<TParams>(
        string name,
        string title,
        string description,
        IReadOnlyList<ToolArgument> arguments,
        ToolAnnotations annotations,
        Func<TParams, TimeSpan> budget,
        Func<UixClient, TParams, CancellationToken, Task<ToolResult>> handler,
        Func<TParams, TParams>? prepare = null,
        IReadOnlyList<string>? excluded = null)
        where TParams : class
    {
        var tool = new Tool
        {
            Name = name,
            Title = title,
            Description = description,
            InputSchema = BuildInputSchema(typeof(TParams), arguments, excluded),
            Annotations = annotations,
        };
        _entries.Add(name, new Entry(tool, typeof(TParams), (args, ct) => ExecuteAsync(name, args, budget, handler, prepare, ct)));
    }

    /// <summary>
    /// The exported protocol schema of <paramref name="parameterType"/> with the MCP documentation laid over it, without the
    /// <paramref name="excluded"/> properties (set by <c>uix mcp</c> itself, e.g. <c>processScope</c> of the action tools).
    /// </summary>
    internal static JsonElement BuildInputSchema(Type parameterType, IReadOnlyList<ToolArgument> arguments, IReadOnlyList<string>? excluded = null)
    {
        var schema = ProtocolSchema.BuildInputSchema(parameterType);
        schema["additionalProperties"] = false;
        var properties = schema["properties"] as JsonObject ?? [];
        schema["properties"] = properties;
        foreach (var name in excluded ?? [])
        {
            if (!properties.Remove(name))
            {
                throw new InvalidOperationException($"{parameterType.Name} has no property '{name}' to exclude.");
            }

            if (schema["required"] is JsonArray required && required.FirstOrDefault(r => r?.GetValue<string>() == name) is { } entry)
            {
                required.Remove(entry);
            }
        }
        foreach (var argument in arguments)
        {
            if (properties[argument.Name] is not JsonObject property)
            {
                throw new InvalidOperationException($"{parameterType.Name} has no property '{argument.Name}'.");
            }

            property["description"] = argument.Description;
            if (argument.Default is { } value)
            {
                property["default"] = value;
            }

            if (argument.Minimum is { } minimum)
            {
                property["minimum"] = minimum;
            }

            if (argument.Maximum is { } maximum)
            {
                property["maximum"] = maximum;
            }
        }

        var undocumented = properties.Select(p => p.Key).Except(arguments.Select(a => a.Name)).ToArray();
        if (undocumented.Length > 0)
        {
            throw new InvalidOperationException($"{parameterType.Name}: undocumented tool arguments {string.Join(", ", undocumented)}.");
        }

        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private async Task<CallToolResult> ExecuteAsync<TParams>(
        string name,
        IDictionary<string, JsonElement>? arguments,
        Func<TParams, TimeSpan> budget,
        Func<UixClient, TParams, CancellationToken, Task<ToolResult>> handler,
        Func<TParams, TParams>? prepare,
        CancellationToken cancellationToken)
        where TParams : class
    {
        TParams parameters;
        try
        {
            parameters = Parse<TParams>(arguments);
            parameters = prepare?.Invoke(parameters) ?? parameters;
        }
        catch (Exception ex) when (ex is JsonException or ToolInputException)
        {
            return ToCallResult(ToolResult.Error($"Invalid arguments for {name}: {ex.Message}"));
        }

        var limit = _budgetOverride ?? budget(parameters);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(limit);
        DaemonSession? session = null;
        try
        {
            session = await _gateway.AcquireAsync(bounded.Token).ConfigureAwait(false);

            // WaitAsync: after a cancellation StreamJsonRpc sends $/cancelRequest but keeps waiting for the response, so the
            // token alone would not bound a daemon that never answers (nor end a call at stdin EOF).
            var result = await handler(session.Client, parameters, bounded.Token).WaitAsync(bounded.Token).ConfigureAwait(false);
            _log.Debug($"{name}: {(result.IsError ? "error" : "ok")}");
            return ToCallResult(result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && bounded.IsCancellationRequested)
        {
            _log.Warn($"{name}: no answer within {limit.TotalSeconds:0.#} s");
            return ToCallResult(ToolResult.Error(string.Create(CultureInfo.InvariantCulture,
                $"The Uix daemon did not answer within {limit.TotalSeconds:0.#} s; the request was cancelled. Retry, or check the daemon with 'uix status'.")));
        }
        catch (UixRpcException ex)
        {
            return ToCallResult(ToolResult.Error(Describe(ex)));
        }
        catch (DaemonLostException ex)
        {
            return ToCallResult(ToolResult.Error(ex.Message));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && session is not null &&
                                   ex is ConnectionLostException or IOException or ObjectDisposedException)
        {
            session.TryReportLoss();
            _log.Warn($"{name}: connection to the daemon lost ({ex.GetType().Name})");
            return ToCallResult(ToolResult.Error(new DaemonLostException().Message));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && session is null &&
                                   ex is DaemonNotRunningException or IOException or TimeoutException or ConnectionLostException or UnauthorizedAccessException)
        {
            _log.Error($"{name}: daemon not reachable: {ex.Message}");
            var hint = ex is UnauthorizedAccessException
                ? " The daemon may run as another user or elevated (\"as administrator\"); stop it and let uix mcp start its own."
                : "";
            return ToCallResult(ToolResult.Error($"The Uix daemon is not reachable: {ex.Message}{hint}"));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not OperationCanceledException)
        {
            _log.Error($"{name}: unexpected {ex}");
            return ToCallResult(ToolResult.Error($"Internal error in uix mcp ({ex.GetType().Name}): {ex.Message}"));
        }
    }

    private static TParams Parse<TParams>(IDictionary<string, JsonElement>? arguments)
        where TParams : class
    {
        var json = new JsonObject();
        foreach (var (key, value) in arguments ?? new Dictionary<string, JsonElement>())
        {
            json[key] = JsonNode.Parse(value.GetRawText());
        }

        return json.Deserialize<TParams>(StrictJson) ?? throw new ToolInputException("arguments must be an object");
    }

    private string Describe(UixRpcException ex)
    {
        if (ex.Code is UixErrorCodes.ActionsDisabled or UixErrorCodes.ActionDenied or UixErrorCodes.NotActionable or UixErrorCodes.ActionFailed
            || ex.ActionError is not null)
        {
            return ActionText.Error(ex, _actionProcesses ?? []);
        }

        var hint = ex.Code switch
        {
            UixErrorCodes.ElementStale => " The element no longer exists or its id expired: look it up again (uix_selector_validate, uix_tree_children).",
            UixErrorCodes.Timeout => " The target application did not respond in time (busy or hung). Other applications are not affected; retry later.",
            UixErrorCodes.PickerBusy => " Another client (e.g. the Uix Inspector) is picking right now.",
            UixErrorCodes.NotFound => " There is no element at this point.",
            UixErrorCodes.UnsupportedTech => " That driver is unknown or not ready here; omit 'tech' to use the default driver (UIA).",
            UixErrorCodes.NotCapturable => " Nothing visible to capture: scroll the element into view or bring its window to the front (minimized windows cannot be captured).",
            _ => "",
        };
        return $"{ToolText.ErrorName(ex.Code)}: {ex.Message}{hint}";
    }

    private static CallToolResult ToCallResult(ToolResult result) => new()
    {
        Content = result.ImagePngBase64 is { } png
            ? [new TextContentBlock { Text = result.Text }, new ImageContentBlock { Data = Encoding.ASCII.GetBytes(png), MimeType = "image/png" }]
            : [new TextContentBlock { Text = result.Text }],
        StructuredContent = result.Structured is null
            ? null
            : JsonSerializer.SerializeToElement(result.Structured, result.Structured.GetType(), UixJson.Options),
        IsError = result.IsError ? true : null,
    };

    private static void CheckRange(string name, int? value, int minimum, int maximum)
    {
        if (value is { } v && (v < minimum || v > maximum))
        {
            throw new ToolInputException(string.Create(CultureInfo.InvariantCulture, $"{name} must be between {minimum} and {maximum} (got {v})."));
        }
    }

    private static ToolAnnotations ReadOnly(string title) => Annotate(title, readOnly: true);

    private static ToolAnnotations Annotate(string title, bool readOnly, bool idempotent = true) => new()
    {
        Title = title,
        ReadOnlyHint = readOnly,
        DestructiveHint = false,
        IdempotentHint = idempotent,
        OpenWorldHint = false,
    };

    private static JsonSerializerOptions CreateStrictJson()
    {
        var options = UixJson.CreateOptions();
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.MakeReadOnly();
        return options;
    }

    private sealed record Entry(Tool Tool, Type ParamsType, Func<IDictionary<string, JsonElement>?, CancellationToken, Task<CallToolResult>> Invoke);
}
