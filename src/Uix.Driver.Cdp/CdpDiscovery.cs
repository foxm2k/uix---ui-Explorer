using System.Collections.Concurrent;
using System.Text.Json;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp;

/// <summary>A verified DevTools endpoint of a browser process.</summary>
/// <param name="WebSocketUrl">The browser-level <c>ws://…/devtools/browser/…</c> URL (loopback).</param>
/// <param name="ProcessId">The process that listens on the port (the browser process), 0 if unknown.</param>
/// <param name="Browser">Product string from <c>/json/version</c> (e.g. <c>Edg/139.0…</c>).</param>
public sealed record DiscoveredEndpoint(CdpEndpoint Endpoint, Uri WebSocketUrl, int ProcessId, string Browser);

/// <summary>
/// Finds DevTools endpoints (SPEC-PHASE3 §6): (1) configured ones (<see cref="CdpOptions.Endpoints"/>), (2) automatically the
/// listening loopback ports of processes that own Chromium render widgets, each checked with <c>GET /json/version</c> (300 ms),
/// (3) <c>DevToolsActivePort</c> of configured profile folders. Loopback only; Uix never starts or configures a browser.
/// Probe results are cached per port and process (positive while the port is listening, negative for <see cref="NegativeLifetime"/>).
/// </summary>
public sealed class CdpDiscovery
{
    /// <summary>A port that did not answer like a DevTools endpoint is not asked again for this long.</summary>
    public static readonly TimeSpan NegativeLifetime = TimeSpan.FromSeconds(5);

    /// <summary>How long a desktop scan (for <see cref="Availability"/>) is reused.</summary>
    public static readonly TimeSpan ScanLifetime = TimeSpan.FromSeconds(2);

    public const string MissingEndpointHint =
        "No Chromium DevTools endpoint found. Start Edge/Chrome with --remote-debugging-port=0 --user-data-dir=<own folder> " +
        "(Chrome/Edge 136+ ignore the port with the default profile), WebView2 apps with " +
        "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=0, or name a loopback endpoint in drivers.cdp.endpoints " +
        "(%LOCALAPPDATA%\\Uix\\config.json) or UIX_CDP_ENDPOINTS.";

    private readonly CdpOptions _options;
    private readonly ICdpHost _host;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(int Port, int Pid), ProbeEntry> _probes = new();
    private readonly Lock _scanLock = new();
    private Task<IReadOnlyList<DiscoveredEndpoint>>? _scan;
    private DateTimeOffset _scanStarted;
    private IReadOnlyList<DiscoveredEndpoint>? _lastScan;
    private IReadOnlyList<CdpEndpoint> _unreachable = [];
    private ListenerSnapshot? _listeners;

    public CdpDiscovery(CdpOptions options, ICdpHost host, TimeProvider? time = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Ready if a desktop scan found at least one endpoint (configured, discovered or from a profile folder); otherwise the
    /// hint how to start a browser with a debugging port. The first call waits for the first scan (bounded); later calls use
    /// the last result and refresh it in the background.
    /// </summary>
    public DriverAvailability Availability
    {
        get
        {
            var scan = Scan();
            var last = Volatile.Read(ref _lastScan);
            if (last is null)
            {
                try
                {
                    scan.Wait(TimeSpan.FromSeconds(1.5));
                }
                catch (AggregateException)
                {
                    // reported as unavailable below
                }

                last = scan.IsCompletedSuccessfully ? scan.Result : [];
            }

            if (last.Count > 0)
            {
                return DriverAvailability.Ready;
            }

            var unreachable = Volatile.Read(ref _unreachable);
            return DriverAvailability.Unavailable(unreachable.Count > 0
                ? $"Configured DevTools endpoint {string.Join(", ", unreachable)} not reachable (browser not running?). {MissingEndpointHint}"
                : MissingEndpointHint);
        }
    }

    /// <summary>Explicitly configured endpoints (config, environment, profile folders) that did not answer in the last scan.</summary>
    public IReadOnlyList<CdpEndpoint> Unreachable => Volatile.Read(ref _unreachable);

    /// <summary>Endpoints of the last scan (for the status detail), without waiting.</summary>
    public IReadOnlyList<DiscoveredEndpoint> Known => Volatile.Read(ref _lastScan) ?? [];

    /// <summary>All endpoints: configured, from profile folders and (with auto discovery) of every render widget process.</summary>
    public async Task<IReadOnlyList<DiscoveredEndpoint>> AllAsync(CancellationToken cancellationToken)
    {
        var listeners = Listeners();
        var explicitEndpoints = ExplicitEndpoints().ToArray();
        var tasks = new List<Task<DiscoveredEndpoint?>>();
        foreach (var endpoint in explicitEndpoints)
        {
            var pid = listeners.FirstOrDefault(l => l.Port == endpoint.Port)?.ProcessId ?? 0;
            tasks.Add(ProbeAsync(endpoint, pid, cancellationToken));
        }

        if (_options.AutoDiscover)
        {
            foreach (var pid in _host.RenderWidgets().Select(w => w.ProcessId).Distinct())
            {
                tasks.AddRange(listeners.Where(l => l.ProcessId == pid).Select(l => ProbeAsync(CdpEndpoint.Loopback(l.Port), pid, cancellationToken)));
            }
        }

        var found = await Task.WhenAll(tasks).ConfigureAwait(false);
        var result = found.OfType<DiscoveredEndpoint>().DistinctBy(e => e.Endpoint.Key).ToArray();

        // The explicit endpoints come first in 'found'; those that did not answer are reported (configured, so expected to work).
        var unreachable = explicitEndpoints.Where((_, i) => found[i] is null && !result.Any(r => r.Endpoint == explicitEndpoints[i])).Distinct().ToArray();
        Volatile.Write(ref _lastScan, result);
        Volatile.Write(ref _unreachable, unreachable);
        return result;
    }

    /// <summary>Endpoints served by one process (the owner of a render widget).</summary>
    public async Task<IReadOnlyList<DiscoveredEndpoint>> ForProcessAsync(int processId, CancellationToken cancellationToken)
    {
        if (processId <= 0)
        {
            return [];
        }

        var listeners = Listeners().Where(l => l.ProcessId == processId).ToArray();
        if (listeners.Length == 0)
        {
            return [];
        }

        var explicitPorts = ExplicitEndpoints().Select(e => e.Port).ToHashSet();
        var tasks = listeners
            .Where(l => _options.AutoDiscover || explicitPorts.Contains(l.Port))
            .Select(l => ProbeAsync(CdpEndpoint.Loopback(l.Port), processId, cancellationToken));
        var found = await Task.WhenAll(tasks).ConfigureAwait(false);
        return found.OfType<DiscoveredEndpoint>().ToArray();
    }

    /// <summary>Forgets a probe result (the connection to the endpoint failed).</summary>
    public void Forget(CdpEndpoint endpoint)
    {
        foreach (var key in _probes.Keys.Where(k => k.Port == endpoint.Port))
        {
            _probes.TryRemove(key, out _);
        }
    }

    private Task<IReadOnlyList<DiscoveredEndpoint>> Scan()
    {
        lock (_scanLock)
        {
            var now = _time.GetUtcNow();
            if (_scan is null || (_scan.IsCompleted && now - _scanStarted > ScanLifetime))
            {
                _scanStarted = now;
                _scan = Task.Run(() => AllAsync(CancellationToken.None));
            }

            return _scan;
        }
    }

    private IEnumerable<CdpEndpoint> ExplicitEndpoints()
    {
        foreach (var endpoint in _options.Endpoints)
        {
            yield return endpoint;
        }

        foreach (var dir in _options.UserDataDirs)
        {
            if (CdpEndpoint.FromDevToolsActivePort(_host.ReadFile(Path.Combine(dir, "DevToolsActivePort"))) is { } fromProfile)
            {
                yield return fromProfile;
            }
        }
    }

    private IReadOnlyList<LoopbackListener> Listeners()
    {
        var now = _time.GetUtcNow();
        if (Volatile.Read(ref _listeners) is { } cached && now - cached.At < TimeSpan.FromMilliseconds(250))
        {
            return cached.Listeners;
        }

        var listeners = _host.LoopbackListeners();
        Volatile.Write(ref _listeners, new ListenerSnapshot(now, listeners));
        return listeners;
    }

    private async Task<DiscoveredEndpoint?> ProbeAsync(CdpEndpoint endpoint, int processId, CancellationToken cancellationToken)
    {
        var key = (endpoint.Port, processId);
        var now = _time.GetUtcNow();
        if (_probes.TryGetValue(key, out var entry) && (entry.Endpoint is not null || now < entry.Expires))
        {
            if (entry.Endpoint is not null && processId != 0 && !Listeners().Any(l => l.Port == endpoint.Port && l.ProcessId == processId))
            {
                _probes.TryRemove(key, out _); // the browser is gone
                return null;
            }

            return entry.Endpoint;
        }

        var body = await _host.HttpGetAsync(new Uri(endpoint.HttpBase, "json/version"), _options.ProbeTimeout, cancellationToken).ConfigureAwait(false);
        var found = Parse(endpoint, processId, body);
        _probes[key] = new ProbeEntry(found, now + NegativeLifetime);
        return found;
    }

    /// <summary>Accepts only a browser endpoint (<c>/devtools/browser/…</c> on loopback, the same port).</summary>
    internal static DiscoveredEndpoint? Parse(CdpEndpoint endpoint, int processId, string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("webSocketDebuggerUrl", out var ws) || ws.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(ws.GetString(), UriKind.Absolute, out var url) ||
                url.Scheme != "ws" || !CdpEndpoint.IsLoopbackHost(url.Host) || url.Port != endpoint.Port ||
                !url.AbsolutePath.StartsWith("/devtools/browser/", StringComparison.Ordinal))
            {
                return null;
            }

            var browser = root.TryGetProperty("Browser", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
            return new DiscoveredEndpoint(endpoint, url, processId, browser);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ProbeEntry(DiscoveredEndpoint? Endpoint, DateTimeOffset Expires);

    /// <summary>A reference (not a struct) so readers on other threads never see a torn value.</summary>
    private sealed record ListenerSnapshot(DateTimeOffset At, IReadOnlyList<LoopbackListener> Listeners);
}
