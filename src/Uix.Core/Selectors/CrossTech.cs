using Uix.Core.Drivers;
using Uix.Core.Selectors.Generation;

namespace Uix.Core.Selectors;

/// <param name="Result">Candidates of all entry roots in root order (containers shifted), skipped parts of all of them.</param>
/// <param name="Crossed">The context belonged to another tech, so the search went through entry roots.</param>
/// <param name="EntryRoots">
/// Number of entry roots the driver attached below the context, unreachable ones included (only meaningful if
/// <paramref name="Crossed"/>): content that exists but does not respond is a <c>PartialResult</c>, not "no content".
/// </param>
public sealed record CrossFindResult(FindResult Result, bool Crossed, int EntryRoots);

/// <summary>
/// Searches and element chains across technologies (SPEC-PHASE3 §4.2, §5.1). Within one tech everything goes straight to the
/// driver; across a switch the new driver first attaches below the host (<see cref="IDriver.AttachAsync"/>) and every entry
/// root is searched with the same combinator. Contexts stay the hosts, so <c>:nth</c> counts per host and spatial anchors –
/// which inherit the foreign tech – search the foreign content below the host the same way.
/// </summary>
public static class CrossTech
{
    public static bool SameTech(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Candidates of <paramref name="driver"/> for <paramref name="segment"/> below <paramref name="context"/>; through the entry
    /// roots if the context belongs to another tech. <paramref name="keys"/>: on-demand keys (see
    /// <see cref="IDriver.FindAsync(INode, Segment, Combinator, IReadOnlyCollection{string}, CancellationToken)"/>), <c>null</c> = none.
    /// </summary>
    public static async ValueTask<CrossFindResult> FindAsync(
        IDriver driver, INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string>? keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(context);
        if (SameTech(context.Tech, driver.Tech))
        {
            return new CrossFindResult(await FindOneAsync(driver, context, segment, combinator, keys, cancellationToken).ConfigureAwait(false), false, 0);
        }

        var roots = await driver.AttachAsync(context, combinator, cancellationToken).ConfigureAwait(false);
        if (roots.Candidates.Count == 0)
        {
            return new CrossFindResult(new FindResult([], roots.Skipped, []), true, roots.Skipped.Count);
        }

        var candidates = new List<INode>();
        var skipped = new List<string>(roots.Skipped);
        List<int>? containers = combinator == Combinator.Descendant ? [] : null;
        foreach (var root in roots.Candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = await FindOneAsync(driver, root, segment, combinator, keys, cancellationToken).ConfigureAwait(false);
            skipped.AddRange(found.Skipped);
            var offset = candidates.Count;
            candidates.AddRange(found.Candidates);
            if (containers is not null)
            {
                if (found.Containers is { } c && c.Count == found.Candidates.Count)
                {
                    containers.AddRange(c.Select(i => i < 0 ? -1 : i + offset));
                }
                else
                {
                    containers = null; // unknown for one root = unknown for the whole result
                }
            }
        }

        return new CrossFindResult(new FindResult(candidates, skipped, containers), true, roots.Candidates.Count + roots.Skipped.Count);
    }

    private static ValueTask<FindResult> FindOneAsync(
        IDriver driver, INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string>? keys, CancellationToken cancellationToken) =>
        keys is null
            ? driver.FindAsync(context, segment, combinator, cancellationToken)
            : driver.FindAsync(context, segment, combinator, keys, cancellationToken);

    /// <summary>
    /// The root the evaluation starts from and the element's chain below it (top-level → element, SPEC-PHASE3 §5.1). For a
    /// host element that is its driver path without the root. For a foreign element it is the host path down to the attach
    /// point (the host element of the entry root's window, or its <see cref="INode.AttachHost"/>) followed by the foreign path without
    /// driver root and entry root.
    /// </summary>
    /// <exception cref="UnaddressableElementException">The root itself, a foreign driver root or entry root, or no attach point.</exception>
    public static async Task<(INode Root, IReadOnlyList<INode> Chain)> GetChainAsync(INode node, DriverRegistry drivers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(drivers);
        if (!drivers.TryGet(node.Tech, out var driver))
        {
            throw new NotSupportedException($"No driver for tech '{node.Tech}'.");
        }

        var path = await driver.GetPathAsync(node, cancellationToken).ConfigureAwait(false);
        if (SameTech(driver.Tech, drivers.DefaultTech))
        {
            if (path.Count < 2)
            {
                throw new UnaddressableElementException("The root element itself cannot be addressed by a selector.");
            }

            return (path[0], path.Skip(1).ToArray());
        }

        if (path.Count < 3)
        {
            throw new UnaddressableElementException(path.Count < 2
                ? $"The {driver.Tech} root itself cannot be addressed by a selector."
                : $"The {driver.Tech} entry root ('{path[1].Role}') is transparent in selectors; address its host window or one of its children.");
        }

        var host = drivers.Default;
        var attach = path[1].AttachHost ?? await host.FromNativeWindowAsync(path[1].NativeWindow, cancellationToken).ConfigureAwait(false)
            ?? throw new UnaddressableElementException($"The {host.Tech} element that hosts this {driver.Tech} content was not found (window closed?).");
        var hostPath = await host.GetPathAsync(attach, cancellationToken).ConfigureAwait(false);
        if (hostPath.Count < 2)
        {
            throw new UnaddressableElementException($"The {driver.Tech} content is attached to the {host.Tech} root, which cannot be addressed.");
        }

        return (hostPath[0], hostPath.Skip(1).Concat(path.Skip(2)).ToArray());
    }
}
