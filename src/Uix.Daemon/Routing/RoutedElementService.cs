using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Routing;

/// <summary>The registry entry of an element: its driver, native handle and own window (ARCHITECTURE §6.3).</summary>
/// <remarks>Value equality on purpose: re-registering the same handle is no replacement, so nothing is released.</remarks>
internal sealed record RegisteredElement(string Tech, object Handle, long NativeWindow) : IReleasableHandle
{
    public void Release() => (Handle as IReleasableHandle)?.Release();

    public void Retain() => (Handle as IReleasableHandle)?.Retain();
}

/// <summary>
/// The element service over all drivers (SPEC-PHASE3 §3, ARCHITECTURE §6.3). Platform-neutral: the host driver (UIA), the
/// foreign drivers and the window facts come in as interfaces, tests use fakes.
/// <list type="bullet">
/// <item><b>Registry:</b> one <c>elementId</c> per <c>(tech, identity)</c>; the entry remembers driver, handle and window.</item>
/// <item><b>Claims:</b> per window, cached while the window lives (negative answers for <see cref="NegativeClaimLifetime"/>).</item>
/// <item><b>Stitching:</b> children of a host element with its own window get the entry roots of every claiming driver that
/// stitches (after the host's own children); paths of foreign elements start with the host path to their attach point.</item>
/// <item><b>Hit test:</b> without a tech a <c>primary</c> claim of the window under the point (or an ancestor window) wins,
/// otherwise the host; a failing foreign driver costs only that lookup (host result, logged once per window).</item>
/// </list>
/// </summary>
public partial class RoutedElementService : IElementService
{
    /// <summary>Separates tech and identity in registry keys.</summary>
    public const char KeySeparator = '\u001f';

    /// <summary>
    /// Order of stitched entry roots below one attach point (SPEC-PHASE3 §3.4, SPEC-PHASE6 §6.2); unknown techs follow alphabetically.
    /// </summary>
    private static readonly string[] s_stitchOrder = ["java", "cdp", "web"];

    /// <summary>
    /// Techs that show the same content as an earlier one and are only stitched where it stitched nothing (a browser with a DevTools
    /// endpoint and the extension: <c>cdp</c> wins, <c>web</c> stays reachable through <c>alternateTechs</c> and <c>web::</c>).
    /// </summary>
    private static readonly Dictionary<string, string> s_stitchedUnless = new(StringComparer.OrdinalIgnoreCase) { ["web"] = "cdp" };

    /// <summary>How long a "no claim" answer is trusted (endpoints and JVMs may appear later, SPEC-PHASE3 §3.2).</summary>
    public static readonly TimeSpan NegativeClaimLifetime = TimeSpan.FromSeconds(5);

    /// <summary>The claim cache is cleared when it grows beyond this (windows come and go).</summary>
    private const int MaxCachedWindows = 2048;

    private readonly IInspectionDriver _host;
    private readonly IReadOnlyList<IInspectionDriver> _foreign;
    private readonly Dictionary<string, IInspectionDriver> _byTech = new(StringComparer.OrdinalIgnoreCase);
    private readonly ElementRegistry _registry;
    private readonly IWindowProbe _probe;
    private readonly IDaemonLog? _log;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<long, ClaimEntry> _claims = new();
    private readonly ConcurrentDictionary<(string Tech, long Window), byte> _reported = new();

    /// <summary>Some foreign driver can claim <c>primary</c>; otherwise hit tests without a tech skip the claims entirely.</summary>
    private readonly bool _primaryCapable;

    public RoutedElementService(
        IInspectionDriver host, IEnumerable<IInspectionDriver> foreign, ElementRegistry registry, IWindowProbe probe, IDaemonLog? log = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(foreign);
        _host = host;
        _foreign = foreign.ToArray();
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _log = log;
        _time = time ?? TimeProvider.System;
        foreach (var driver in _foreign.Prepend(host))
        {
            _byTech.Add(driver.Tech, driver);
        }

        Drivers = new DriverRegistry(_foreign.Prepend(host).Select(d => d.SelectorDriver), host.Tech);
        _primaryCapable = _foreign.Any(d => d.CanClaimPrimary);
    }

    public DriverRegistry Drivers { get; }

    public IReadOnlyList<DriverStatus> DriverStatuses => _foreign.Prepend(_host).Select(d => d.Status).ToArray();

    public NodeSummary Register(INode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var driver = DriverFor(node.Tech) ?? throw new ArgumentException($"No driver for tech '{node.Tech}'.", nameof(node));
        return Register(driver, driver.FromSelectorNode(node), null);
    }

    public async Task<INode> ResolveNodeAsync(string elementId, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        return await ForgetIfStale(elementId, () => driver.ToSelectorNodeAsync(element.Handle, cancellationToken)).ConfigureAwait(false);
    }

    public async Task<NodeSummary> DescribeAsync(string elementId, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        var node = await ForgetIfStale(elementId, () => driver.DescribeAsync(element.Handle, cancellationToken)).ConfigureAwait(false);
        return await RegisterAsync(driver, node, cancellationToken).ConfigureAwait(false);
    }

    public Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken) => FromPointAsync(x, y, null, false, cancellationToken);

    /// <summary>The focus as the host driver (UIA) sees it; foreign content is reached through clicks (recorder, S27).</summary>
    public async Task<LocatedNode?> FocusedAsync(CancellationToken cancellationToken) =>
        await LocateAsync(_host, await _host.FocusedAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    public async Task<LocatedNode?> FromPointAsync(int x, int y, string? tech, bool strict, CancellationToken cancellationToken)
    {
        if (tech is not null)
        {
            var driver = DriverFor(tech) ?? throw new UnsupportedTechException(
                $"No driver for tech '{tech}'. Available: {string.Join(", ", _foreign.Prepend(_host).Select(d => d.Tech))}.");
            if (driver.Status is { State: not DriverState.Ready } status)
            {
                throw new UnsupportedTechException($"The '{driver.Tech}' driver is not available: {status.Detail ?? status.State.ToString()}");
            }

            if (ReferenceEquals(driver, _host))
            {
                return await LocateAsync(_host, await _host.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }

            InspectedNode? hit;
            try
            {
                hit = await driver.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!strict && !cancellationToken.IsCancellationRequested)
            {
                ReportOnce(driver, _probe.WindowAt(x, y), ex);
                hit = null;
            }

            if (hit is not null || strict)
            {
                return await LocateAsync(driver, hit, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (_primaryCapable && await PrimaryAtAsync(x, y, cancellationToken).ConfigureAwait(false) is { } primary)
        {
            try
            {
                if (await primary.Driver.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false) is { } hit)
                {
                    return await LocateAsync(primary.Driver, hit, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                ReportOnce(primary.Driver, primary.Window, ex);
            }
        }

        return await LocateAsync(_host, await _host.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<NodeSummary>> GetRootsAsync(TreeView view, CancellationToken cancellationToken)
    {
        var root = await _host.GetRootAsync(view, cancellationToken).ConfigureAwait(false);
        return [Register(_host, root, null)];
    }

    public async Task<ChildrenPage> GetChildrenAsync(string elementId, TreeView view, int offset, int limit, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        var children = await ForgetIfStale(elementId, () => driver.GetChildrenAsync(element.Handle, view, cancellationToken)).ConfigureAwait(false);
        var all = children.Select(c => (Driver: driver, Node: c)).ToList();
        if (ReferenceEquals(driver, _host) && element.NativeWindow != 0)
        {
            all.AddRange(await StitchedRootsAsync(element.NativeWindow, view, cancellationToken).ConfigureAwait(false));
        }

        // All children come from one call per driver; only the requested page gets ids.
        var page = new List<NodeSummary>(Math.Max(0, Math.Min(limit, all.Count - offset)));
        for (var i = offset; i < all.Count && page.Count < limit; i++)
        {
            page.Add(await RegisterAsync(all[i].Driver, all[i].Node, cancellationToken).ConfigureAwait(false));
        }

        return new ChildrenPage(page, all.Count);
    }

    public async Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        var path = await ForgetIfStale(elementId, () => driver.GetPathAsync(element.Handle, view, cancellationToken)).ConfigureAwait(false);
        var result = new List<NodeSummary>(path.Count + 8);
        if (ReferenceEquals(driver, _host))
        {
            foreach (var node in path)
            {
                result.Add(await RegisterAsync(_host, node, cancellationToken).ConfigureAwait(false));
            }

            return result;
        }

        // Foreign: the host path to the attach point of the entry root (path[1]: its host element, else the host element of its
        // window), then the foreign path from the entry root (the foreign driver's own root is never shown). Without an attach point
        // (window gone) only the foreign part remains.
        var attach = path.Count < 2 ? null
            : path[1].AttachHost is { } attachHost ? _host.FromSelectorNode(attachHost)
            : path[1].NativeWindow != 0 ? await _host.FromNativeWindowAsync(path[1].NativeWindow, cancellationToken).ConfigureAwait(false)
            : null;
        if (attach is not null)
        {
            foreach (var node in await _host.GetPathAsync(attach.Handle, view, cancellationToken).ConfigureAwait(false))
            {
                result.Add(await RegisterAsync(_host, node, cancellationToken).ConfigureAwait(false));
            }
        }

        foreach (var node in path.Skip(1))
        {
            result.Add(Register(driver, node, null));
        }

        return result;
    }

    public async Task<ElementPropertiesResult> GetPropertiesAsync(string elementId, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        return await ForgetIfStale(elementId, () => driver.GetPropertiesAsync(element.Handle, cancellationToken)).ConfigureAwait(false);
    }

    public async Task<WatchTarget> PrepareWatchAsync(string elementId, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        return await ForgetIfStale(elementId, () => driver.WatchAsync(element.Handle, onEvent, events, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Summary (registered) and children fingerprints without registering the children (SPEC-PHASE5 §3.3).</summary>
    public async Task<WatchState> CaptureWatchStateAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        var node = await ForgetIfStale(elementId, () => driver.DescribeAsync(element.Handle, cancellationToken)).ConfigureAwait(false);
        var summary = await RegisterAsync(driver, node, cancellationToken).ConfigureAwait(false);
        var children = await ForgetIfStale(elementId, () => driver.GetChildrenAsync(element.Handle, view, cancellationToken)).ConfigureAwait(false);
        var fingerprints = children.Select(c => WatchFingerprint.Of(driver.Tech + KeySeparator + c.Identity, c.Summary)).ToList();
        if (ReferenceEquals(driver, _host) && element.NativeWindow != 0)
        {
            fingerprints.AddRange((await StitchedRootsAsync(element.NativeWindow, view, cancellationToken).ConfigureAwait(false))
                .Select(c => WatchFingerprint.Of(c.Driver.Tech + KeySeparator + c.Node.Identity, c.Node.Summary)));
        }

        return new WatchState(summary, fingerprints);
    }

    public bool Pin(string elementId) => _registry.Pin(elementId);

    public void Unpin(string elementId) => _registry.Unpin(elementId);

    /// <summary>
    /// Claims of every foreign driver for a window (cached, ARCHITECTURE §6.3). With <paramref name="primaryOnly"/> only drivers that can
    /// claim <c>primary</c> are asked (hit tests without a tech, the picker's hot path); the others are reported as <c>none</c> and
    /// asked when a full answer is needed.
    /// </summary>
    internal async Task<IReadOnlyList<(IInspectionDriver Driver, WindowClaim Claim)>> ClaimsAsync(
        long window, CancellationToken cancellationToken, bool primaryOnly = false)
    {
        if (_foreign.Count == 0 || window == 0)
        {
            return [];
        }

        if (_probe.Describe(window) is not { } info)
        {
            _claims.TryRemove(window, out _);
            return [];
        }

        // Per driver: a claim stays valid while the window lives (same process and class), "no claim" for NegativeClaimLifetime;
        // a driver skipped by a primary-only request is stored as already expired (asked on the next full request).
        var now = _time.GetUtcNow();
        var cached = _claims.TryGetValue(window, out var entry) && entry.Info == info ? entry : null;
        bool Relevant(int i) => !primaryOnly || _foreign[i].CanClaimPrimary;
        bool Valid(int i) => cached!.Expires[i] is not { } expiry || now < expiry;
        if (cached is not null && Enumerable.Range(0, _foreign.Count).All(i => !Relevant(i) || Valid(i)))
        {
            return cached.Claims;
        }

        var claims = new List<(IInspectionDriver, WindowClaim)>(_foreign.Count);
        var expires = new DateTimeOffset?[_foreign.Count];
        for (var i = 0; i < _foreign.Count; i++)
        {
            var driver = _foreign[i];
            if (cached is not null && Valid(i))
            {
                claims.Add(cached.Claims[i]);
                expires[i] = cached.Expires[i];
                continue;
            }

            if (!Relevant(i))
            {
                claims.Add((driver, WindowClaim.None));
                expires[i] = DateTimeOffset.MinValue;
                continue;
            }

            WindowClaim claim;
            try
            {
                // An unavailable driver may still claim (e.g. Java window without bridge → a diagnosis on hover); disabled never.
                claim = driver.Status.State == DriverState.Disabled
                    ? WindowClaim.None
                    : await driver.ClaimAsync(info, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                ReportOnce(driver, window, ex);
                claim = WindowClaim.None;
            }

            claims.Add((driver, claim));
            expires[i] = claim.Level == ClaimLevel.None ? now + NegativeClaimLifetime : null;
        }

        if (_claims.Count >= MaxCachedWindows)
        {
            _claims.Clear();
        }

        _claims[window] = new ClaimEntry(info, claims, expires);
        return claims;
    }

    private async Task<(IInspectionDriver Driver, long Window)?> PrimaryAtAsync(int x, int y, CancellationToken cancellationToken)
    {
        var hit = _probe.WindowAt(x, y);
        if (hit == 0)
        {
            return null;
        }

        foreach (var window in _probe.WindowAndAncestors(hit))
        {
            foreach (var (driver, claim) in await ClaimsAsync(window, cancellationToken, primaryOnly: true).ConfigureAwait(false))
            {
                if (claim.Level == ClaimLevel.Primary)
                {
                    return (driver, window);
                }
            }
        }

        return null;
    }

    private async Task<List<(IInspectionDriver Driver, InspectedNode Node)>> StitchedRootsAsync(long window, TreeView view, CancellationToken cancellationToken)
    {
        var result = new List<(IInspectionDriver, InspectedNode)>();
        var stitching = (await ClaimsAsync(window, cancellationToken).ConfigureAwait(false))
            .Where(c => c.Claim is { Stitch: true, Level: not ClaimLevel.None })
            .Select(c => c.Driver)
            .OrderBy(d => Array.IndexOf(s_stitchOrder, d.Tech) is var i and >= 0 ? i : s_stitchOrder.Length)
            .ThenBy(d => d.Tech, StringComparer.Ordinal);
        foreach (var driver in stitching)
        {
            if (s_stitchedUnless.TryGetValue(driver.Tech, out var preferred) &&
                result.Any(r => string.Equals(r.Item1.Tech, preferred, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                result.AddRange((await driver.GetEntryRootsAsync(window, view, cancellationToken).ConfigureAwait(false)).Select(r => (driver, r)));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                ReportOnce(driver, window, ex); // the host's children stay usable
            }
        }

        return result;
    }

    private async Task<LocatedNode?> LocateAsync(IInspectionDriver driver, InspectedNode? node, CancellationToken cancellationToken) =>
        node is null ? null : new LocatedNode(await RegisterAsync(driver, node, cancellationToken).ConfigureAwait(false), driver.Tech + KeySeparator + node.Identity);

    /// <summary>Registers and, for host elements with an own window, names the drivers that claim it (<c>alternateTechs</c>).</summary>
    private async Task<NodeSummary> RegisterAsync(IInspectionDriver driver, InspectedNode node, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? alternates = null;
        if (ReferenceEquals(driver, _host) && node.NativeWindow != 0 && _foreign.Count > 0)
        {
            var techs = (await ClaimsAsync(node.NativeWindow, cancellationToken).ConfigureAwait(false))
                .Where(c => c.Claim.Level != ClaimLevel.None && c.Driver.Status.State == DriverState.Ready)
                .Select(c => c.Driver.Tech)
                .ToArray();
            alternates = techs.Length > 0 ? techs : null;
        }

        return Register(driver, node, alternates);
    }

    private NodeSummary Register(IInspectionDriver driver, InspectedNode node, IReadOnlyList<string>? alternates)
    {
        var id = _registry.Register(driver.Tech + KeySeparator + node.Identity, new RegisteredElement(driver.Tech, node.Handle, node.NativeWindow));
        return node.Summary with { ElementId = id, Tech = driver.Tech, AlternateTechs = alternates };
    }

    private IInspectionDriver? DriverFor(string tech) => _byTech.GetValueOrDefault(tech);

    private (IInspectionDriver Driver, RegisteredElement Element) Resolve(string elementId)
    {
        if (_registry.TryGet(elementId, out var entry) && entry is RegisteredElement element && DriverFor(element.Tech) is { } driver)
        {
            return (driver, element);
        }

        throw new ElementStaleException(
            $"Unknown or expired elementId '{elementId}'. Ids are valid only while the element exists and the daemon runs; query the tree again.");
    }

    /// <summary>
    /// A vanished element is removed from the registry right away, so later calls fail fast. The call is a delegate so that a
    /// driver that throws synchronously (instead of returning a faulted task) is covered too.
    /// </summary>
    private async Task<T> ForgetIfStale<T>(string elementId, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            _registry.Remove(elementId);
            throw;
        }
    }

    private void ReportOnce(IInspectionDriver driver, long window, Exception ex)
    {
        if (_reported.TryAdd((driver.Tech, window), 0))
        {
            _log?.Warn($"{driver.Tech} driver failed for window 0x{window:X}: {ex.GetType().Name}: {ex.Message} (falling back to {_host.Tech})");
        }
    }

    /// <param name="Expires">Per foreign driver: <c>null</c> = a claim (valid while the window lives), else when "no claim" expires.</param>
    private sealed record ClaimEntry(WindowInfo Info, IReadOnlyList<(IInspectionDriver Driver, WindowClaim Claim)> Claims, DateTimeOffset?[] Expires);
}
