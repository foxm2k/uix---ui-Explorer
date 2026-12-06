using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Core.Selectors.Model;
using Uix.Protocol.Dtos;
using CoreFilterOp = Uix.Core.Selectors.FilterOp;
using CoreModel = Uix.Core.Selectors.Model.SelectorModel;
using CoreModelAttribute = Uix.Core.Selectors.Model.ModelAttribute;
using CoreModelAnchor = Uix.Core.Selectors.Model.ModelAnchor;
using CoreModelSegment = Uix.Core.Selectors.Model.ModelSegment;
using CoreSpatialRelation = Uix.Core.Selectors.SpatialRelation;
using SpatialRelation = Uix.Protocol.Dtos.SpatialRelation;
using ModelAnchor = Uix.Protocol.Dtos.ModelAnchor;
using FilterOp = Uix.Protocol.Dtos.FilterOp;
using ModelAttribute = Uix.Protocol.Dtos.ModelAttribute;
using ModelSegment = Uix.Protocol.Dtos.ModelSegment;
using Diagnostic = Uix.Protocol.Dtos.Diagnostic;
using DiagnosticSeverity = Uix.Protocol.Dtos.DiagnosticSeverity;
using SelectorModel = Uix.Protocol.Dtos.SelectorModel;

namespace Uix.Daemon.Selectors;

/// <summary>The element cannot be addressed by a selector (e.g. the desktop root) → <c>InvalidParams</c>.</summary>
public sealed class SelectorTargetException(string message) : Exception(message);

/// <summary><c>selector.generate</c>, <c>selector.model</c>, <c>selector.build</c> (SPEC §5.5/§5.6).</summary>
public sealed partial class SelectorService
{
    /// <exception cref="SelectorTargetException">The element is the root.</exception>
    /// <exception cref="SelectorTimeoutException">Generation took longer than <paramref name="timeout"/>.</exception>
    /// <param name="webAlternative">
    /// <c>selector.generate</c> (S18, SPEC-PHASE3 §5.2): for a UIA element in Chromium content with a ready <c>cdp</c> driver, add
    /// the CDP selector of the same element as the first alternative (best effort within the budget, never replacing the UIA
    /// selector). Without a ready <c>cdp</c> driver (or without a CDP answer) the <c>web</c> driver of the browser extension stands in
    /// (S28, SPEC-PHASE6 §6.2). The picker leaves it out (its notification has no alternatives).
    /// </param>
    public async Task<SelectorGenerateResult> GenerateAsync(string elementId, TimeSpan timeout, CancellationToken cancellationToken, bool webAlternative = false)
    {
        // One budget for resolving the element, reading its path and generating (the picker relies on that bound).
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        GenerationResult result;
        IReadOnlyList<string> alternatives;
        try
        {
            var node = await elements.ResolveNodeAsync(elementId, budget.Token).ConfigureAwait(false);
            result = await SelectorGenerator.GenerateAsync(node, elements.Drivers, budget.Token).ConfigureAwait(false);
            alternatives = result.Alternatives;
            if (webAlternative && await TryWebAlternativeAsync(node, budget.Token, cancellationToken).ConfigureAwait(false) is { } web)
            {
                alternatives = [web, .. alternatives.Where(a => a != web).Take(SelectorGenerator.MaxAlternatives - 1)];
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SelectorTimeoutException($"Generating a selector took longer than {timeout.TotalMilliseconds:0} ms.");
        }
        catch (UnaddressableElementException ex)
        {
            throw new SelectorTargetException(ex.Message);
        }

        return new SelectorGenerateResult
        {
            Text = result.Text,
            Unique = result.Unique,
            Alternatives = alternatives,
            Model = ToDto(result.Model, result.Chain),
        };
    }

    /// <summary>Most a CDP rectangle may differ from the UIA rectangle per edge to count as the same element (AK-C2: 2 px, plus rounding).</summary>
    internal const int WebAlternativeTolerancePx = 3;

    /// <summary>Own budget of the CDP alternative: it must never cost the UIA selector its answer.</summary>
    internal static readonly TimeSpan WebAlternativeBudget = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// The CDP selector of the DOM element at the centre of a UIA element in Chromium content (<c>fw</c> = <c>Chrome</c>), if its
    /// rectangle matches the UIA rectangle and the generated selector is unique; otherwise <c>null</c>. Uses the strict
    /// <c>fromPoint { tech: "cdp" }</c>, so the browser window must be visible at that point.
    /// </summary>
    private async Task<string?> TryWebAlternativeAsync(INode node, CancellationToken budget, CancellationToken caller)
    {
        foreach (var tech in s_webAlternativeTechs)
        {
            if (await TryWebAlternativeAsync(node, tech, budget, caller).ConfigureAwait(false) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>Drivers that may give the web alternative, in order: DevTools first, the browser extension second.</summary>
    private static readonly string[] s_webAlternativeTechs = ["cdp", "web"];

    private async Task<string?> TryWebAlternativeAsync(INode node, string tech, CancellationToken budget, CancellationToken caller)
    {
        if (!string.Equals(node.Tech, elements.Drivers.DefaultTech, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(node.GetAttribute("fw"), "Chrome", StringComparison.OrdinalIgnoreCase)
            || node is not { Bounds: { Width: > 0, Height: > 0 } bounds, IsOffscreen: false }
            || !elements.Drivers.TryGet(tech, out var driver) || !driver.Availability.IsReady)
        {
            return null;
        }

        using var own = CancellationTokenSource.CreateLinkedTokenSource(budget);
        own.CancelAfter(WebAlternativeBudget);
        try
        {
            var located = await elements.FromPointAsync(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2), tech, strict: true, own.Token)
                .ConfigureAwait(false);
            if (located?.Node.Rect is not { } rect
                || Math.Abs(rect.X - bounds.X) > WebAlternativeTolerancePx || Math.Abs(rect.Y - bounds.Y) > WebAlternativeTolerancePx
                || Math.Abs(rect.X + rect.Width - (bounds.X + bounds.Width)) > WebAlternativeTolerancePx
                || Math.Abs(rect.Y + rect.Height - (bounds.Y + bounds.Height)) > WebAlternativeTolerancePx)
            {
                return null; // nothing there, or a different (enclosing/inner) DOM element
            }

            var web = await elements.ResolveNodeAsync(located.Node.ElementId, own.Token).ConfigureAwait(false);
            var generated = await SelectorGenerator.GenerateAsync(web, elements.Drivers, own.Token).ConfigureAwait(false);
            return generated.Unique ? generated.Text : null;
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested)
        {
            return null; // its own budget or the generator's ran out: the UIA selector is ready and goes out without it
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // best effort: page gone, renderer hangs, unaddressable element, …
        }
    }

    /// <summary>Without <paramref name="text"/>: the generated selection. With it: the text mapped onto the element's chain.</summary>
    public async Task<SelectorModelResult> ModelAsync(string elementId, string? text, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (text is null)
        {
            var generated = await GenerateAsync(elementId, timeout, cancellationToken).ConfigureAwait(false);
            return new SelectorModelResult { Model = generated.Model, Diagnostics = [] };
        }

        var node = await elements.ResolveNodeAsync(elementId, cancellationToken).ConfigureAwait(false);
        if (!elements.Drivers.TryGet(node.Tech, out _))
        {
            throw new SelectorTargetException($"No driver for tech '{node.Tech}'.");
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        IReadOnlyList<INode> chain;
        try
        {
            // Across technologies: host path to the attach point, then the foreign path (SPEC-PHASE3 §5.1).
            (_, chain) = await CrossTech.GetChainAsync(node, elements.Drivers, budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SelectorTimeoutException($"Reading the element's ancestors took longer than {timeout.TotalMilliseconds:0} ms.");
        }
        catch (UnaddressableElementException ex)
        {
            throw new SelectorTargetException(ex.Message);
        }

        var empty = SelectorModelMapper.Create(chain, elements.Drivers);
        var analysis = SelectorEngine.Analyze(text, elements.Drivers);
        if (analysis.Ast is not { } ast || !analysis.Ok)
        {
            // Syntax or semantic errors (unknown key, invalid regex): report them; mapping needs an evaluable selector.
            return new SelectorModelResult { Model = ToDto(empty, chain), Diagnostics = analysis.Diagnostics.Select(ToDto).ToArray() };
        }

        var (model, findings) = SelectorModelMapper.Map(ast, chain, empty, elements.Drivers);
        return new SelectorModelResult
        {
            Model = ToDto(model, chain),
            Diagnostics = analysis.Diagnostics.Concat(findings).OrderBy(f => f.Span.Start).Select(ToDto).ToArray(),
        };
    }

    /// <summary><c>selector.anchor</c>: relation and relative anchor selector of <paramref name="anchorElementId"/> for <paramref name="elementId"/>.</summary>
    /// <exception cref="SelectorTargetException">No usable rectangles, containment, anchor outside the context.</exception>
    /// <exception cref="SelectorTimeoutException">Reading paths or searching took longer than <paramref name="timeout"/>.</exception>
    public async Task<SelectorAnchorResult> AnchorAsync(
        string elementId, string anchorElementId, string? contextElementId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        try
        {
            var target = await elements.ResolveNodeAsync(elementId, budget.Token).ConfigureAwait(false);
            var anchor = await elements.ResolveNodeAsync(anchorElementId, budget.Token).ConfigureAwait(false);
            var context = contextElementId is null ? null : await elements.ResolveNodeAsync(contextElementId, budget.Token).ConfigureAwait(false);
            var result = await SpatialAnchorGenerator.GenerateAsync(target, anchor, context, elements.Drivers, budget.Token).ConfigureAwait(false);
            return new SelectorAnchorResult
            {
                Anchor = ToDto(result.Anchor),
                Unique = result.Unique,
                Diagnostics = result.Diagnostics.Select(ToDto).ToArray(),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SelectorTimeoutException($"Determining the anchor took longer than {timeout.TotalMilliseconds:0} ms.");
        }
        catch (SpatialAnchorException ex)
        {
            throw new SelectorTargetException(ex.Message);
        }
    }

    public SelectorBuildResult Build(SelectorModel model)
    {
        var result = SelectorModelBuilder.Build(FromDto(model), elements.Drivers);
        var diagnostics = result.Diagnostics.Select(ToDto).ToList();
        if (result.Text.Length > Protocol.ProtocolLimits.MaxSelectorLength)
        {
            diagnostics.Add(new Diagnostic
            {
                Severity = DiagnosticSeverity.Error,
                Code = "SelectorTooLong",
                Message = $"The selector has {result.Text.Length} characters; selector.validate accepts at most {Protocol.ProtocolLimits.MaxSelectorLength}.",
                Start = 0,
                End = result.Text.Length,
            });
        }

        return new SelectorBuildResult { Text = result.Text, Diagnostics = diagnostics };
    }

    private SelectorModel ToDto(CoreModel model, IReadOnlyList<INode> chain) => new()
    {
        Segments = model.Segments.Select((s, i) => new ModelSegment
        {
            ElementId = elements.Register(chain[i]).ElementId,
            Included = s.Included,
            Tech = s.Tech,
            Role = s.Role,
            Nth = s.Nth,
            Attributes = s.Attributes.Select(a => new ModelAttribute
            {
                Key = a.Key,
                Op = ToDto(a.Op),
                Value = a.Value,
                Included = a.Included,
                CaseInsensitive = a.CaseInsensitive,
                Volatile = a.Volatile ? true : null,
                Threshold = a.Op == CoreFilterOp.Fuzzy ? a.Threshold : null,
            }).ToArray(),
            Anchors = s.Anchors is { Count: > 0 } anchors ? anchors.Select(ToDto).ToArray() : null,
        }).ToArray(),
    };

    internal static CoreModel FromDto(SelectorModel model) => new(model.Segments.Select(s => new CoreModelSegment(
        s.Included,
        s.Tech,
        s.Role,
        s.Nth,
        s.Attributes.Select(a => new CoreModelAttribute(a.Key, FromDto(a.Op), a.Value, a.Included, a.CaseInsensitive, a.Volatile ?? false, a.Threshold)).ToArray(),
        s.Anchors?.Select(a => new CoreModelAnchor(FromDto(a.Relation), a.Selector, a.MaxDistance, a.Included)).ToArray())).ToArray());

    /// <summary>An anchor element gets an <c>elementId</c> (registered like the segments).</summary>
    private ModelAnchor ToDto(CoreModelAnchor anchor) => new()
    {
        Relation = ToDto(anchor.Relation),
        Selector = anchor.Selector,
        MaxDistance = anchor.MaxDistance,
        Included = anchor.Included,
        ElementId = anchor.Element is { } element ? elements.Register(element).ElementId : null,
    };

    internal static SpatialRelation ToDto(CoreSpatialRelation relation) => relation switch
    {
        CoreSpatialRelation.RightOf => SpatialRelation.RightOf,
        CoreSpatialRelation.LeftOf => SpatialRelation.LeftOf,
        CoreSpatialRelation.Above => SpatialRelation.Above,
        CoreSpatialRelation.Below => SpatialRelation.Below,
        CoreSpatialRelation.Near => SpatialRelation.Near,
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, null),
    };

    internal static CoreSpatialRelation FromDto(SpatialRelation relation) => relation switch
    {
        SpatialRelation.RightOf => CoreSpatialRelation.RightOf,
        SpatialRelation.LeftOf => CoreSpatialRelation.LeftOf,
        SpatialRelation.Above => CoreSpatialRelation.Above,
        SpatialRelation.Below => CoreSpatialRelation.Below,
        SpatialRelation.Near => CoreSpatialRelation.Near,
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, null),
    };

    internal static FilterOp ToDto(CoreFilterOp op) => op switch
    {
        CoreFilterOp.Equals => FilterOp.Eq,
        CoreFilterOp.NotEquals => FilterOp.Ne,
        CoreFilterOp.Regex => FilterOp.Regex,
        CoreFilterOp.Contains => FilterOp.Contains,
        CoreFilterOp.StartsWith => FilterOp.Prefix,
        CoreFilterOp.EndsWith => FilterOp.Suffix,
        CoreFilterOp.Fuzzy => FilterOp.Fuzzy,
        CoreFilterOp.Exists => FilterOp.Exists,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };

    internal static CoreFilterOp FromDto(FilterOp op) => op switch
    {
        FilterOp.Eq => CoreFilterOp.Equals,
        FilterOp.Ne => CoreFilterOp.NotEquals,
        FilterOp.Regex => CoreFilterOp.Regex,
        FilterOp.Contains => CoreFilterOp.Contains,
        FilterOp.Prefix => CoreFilterOp.StartsWith,
        FilterOp.Suffix => CoreFilterOp.EndsWith,
        FilterOp.Fuzzy => CoreFilterOp.Fuzzy,
        FilterOp.Exists => CoreFilterOp.Exists,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };
}
