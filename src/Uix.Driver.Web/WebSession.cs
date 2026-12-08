using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>
/// One connected browser profile (SPEC-PHASE6 §5.3): key <c>browserPid-profileId</c>, the tab list (cached, invalidated by
/// <c>tabs.changed</c>) and DOM snapshots per tab (shared captures with a maximum age, refresh-ahead for hit tests as CDP). Requests
/// to one tab never wait for another: the bridge answers concurrently, every request has its own deadline. A tab whose request timed
/// out counts as hung (SPEC-PHASE6 §6.3): further requests to it fail at once with <see cref="WebPageHungException"/> while a probe
/// (a hit test every <see cref="HungProbeInterval"/>) waits for it to answer again; a navigation of the tab ends the state as well.
/// </summary>
public sealed class WebSession : IAsyncDisposable
{
    private readonly IBridgeChannel _channel;
    private readonly WebOptions _options;
    private readonly Func<WebSession, TabsListResult, IReadOnlyList<WebPage>> _place;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, (DateTimeOffset At, WebPage Page, Task<WebPageSnapshot> Task)> _snapshots = [];
    private readonly Dictionary<int, TimeSpan> _captureCosts = [];
    private readonly Dictionary<int, CancellationTokenSource> _hung = [];
    private (DateTimeOffset At, Task<IReadOnlyList<WebPage>> Task)? _pages;
    private int _closed;

    /// <summary>How often a hung tab is probed.</summary>
    public static TimeSpan HungProbeInterval { get; } = TimeSpan.FromMilliseconds(500);

    public WebSession(HostHello host, ExtHello extension, IBridgeChannel channel, WebOptions options, Func<WebSession, TabsListResult, IReadOnlyList<WebPage>> place, TimeProvider? time = null)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        Extension = extension ?? throw new ArgumentNullException(nameof(extension));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _place = place ?? throw new ArgumentNullException(nameof(place));
        _time = time ?? TimeProvider.System;
        Key = $"{host.BrowserPid}-{extension.ProfileId}";
        _channel.TabsChanged += OnTabsChanged;
        // The host ended the connection: the session goes stale and the pipe is closed (no handle stays behind).
        _ = _channel.Completion.ContinueWith(_ => DisposeAsync().AsTask(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    public HostHello Host { get; }

    public ExtHello Extension { get; }

    public string Key { get; }

    public int BrowserPid => Host.BrowserPid;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Raised once when the connection ends; elements of the session go stale.</summary>
    public event Action<WebSession>? Closed;

    /// <summary>Sends <c>daemon.hello</c> (the extension shows the connection; <c>actions</c> stays <c>false</c> on read-only daemons).</summary>
    public Task SayHelloAsync() =>
        _channel.NotifyAsync(BridgeMethods.DaemonHello, new DaemonHello { BridgeVersion = BridgeInfo.Version, Actions = _options.ActionsEnabled });

    /// <summary>The tabs with their placement, at most <see cref="WebOptions.TabsLifetime"/> old.</summary>
    public Task<IReadOnlyList<WebPage>> PagesAsync(CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_pages is { } cached && !cached.Task.IsFaulted && !cached.Task.IsCanceled && now - cached.At <= _options.TabsLifetime)
            {
                return cached.Task.WaitAsync(cancellationToken);
            }

            var task = LoadPagesAsync();
            _pages = (now, task);
            return task.WaitAsync(cancellationToken);
        }
    }

    private async Task<IReadOnlyList<WebPage>> LoadPagesAsync()
    {
        var tabs = await _channel.RequestAsync<TabsListResult>(BridgeMethods.TabsList, new TabsListParams(), _options.CommandTimeout, CancellationToken.None).ConfigureAwait(false);
        return _place(this, tabs);
    }

    /// <summary>
    /// A snapshot of a tab at most <paramref name="maxAge"/> old (<see cref="TimeSpan.Zero"/> forces a capture); concurrent callers
    /// share one capture. With <paramref name="refreshAhead"/> (hit tests) a snapshot past half its age starts the next capture.
    /// </summary>
    public Task<WebPageSnapshot> SnapshotAsync(WebPage page, TimeSpan maxAge, CancellationToken cancellationToken, bool refreshAhead = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        ThrowIfClosed();
        ThrowIfHung(page.TabId);
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (maxAge > TimeSpan.Zero && _snapshots.TryGetValue(page.TabId, out var cached) && !cached.Task.IsFaulted && !cached.Task.IsCanceled &&
                now - cached.At <= maxAge && cached.Page == page)
            {
                if (refreshAhead && cached.Task.IsCompletedSuccessfully && now - cached.At > maxAge / 2 &&
                    (!_captureCosts.TryGetValue(page.TabId, out var cost) || cost < maxAge / 2))
                {
                    _snapshots[page.TabId] = (now, page, CaptureAsync(page));
                }

                return cached.Task.WaitAsync(cancellationToken);
            }

            var task = CaptureAsync(page);
            _snapshots[page.TabId] = (now, page, task);
            return task.WaitAsync(cancellationToken);
        }
    }

    private async Task<WebPageSnapshot> CaptureAsync(WebPage page)
    {
        var started = _time.GetTimestamp();
        var result = await WatchAsync(page.TabId, _channel.RequestAsync<DomSnapshotResult>(BridgeMethods.DomSnapshot,
            new DomSnapshotParams { TabId = page.TabId, MaxNodes = _options.MaxNodes }, _options.CommandTimeout, CancellationToken.None)).ConfigureAwait(false);
        lock (_lock)
        {
            _captureCosts[page.TabId] = _time.GetElapsedTime(started);
        }

        return WebSnapshotBuilder.Build(page, result);
    }

    /// <summary>The element at a CSS point of the tab's main viewport (frame −1 = nothing there).</summary>
    public Task<DomHitTestResult> HitTestAsync(int tabId, double x, double y, CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        ThrowIfHung(tabId);
        return WatchAsync(tabId, _channel.RequestAsync<DomHitTestResult>(BridgeMethods.DomHitTest, new DomHitTestParams { TabId = tabId, X = x, Y = y }, _options.HitTestTimeout, cancellationToken));
    }

    /// <summary><c>dom.state</c>: the state of one element, read fresh in its frame (a pure read; also for read-only daemons and dry runs).</summary>
    public Task<DomStateResult> StateAsync(BridgeTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfClosed();
        ThrowIfHung(target.TabId);
        return WatchAsync(target.TabId, _channel.RequestAsync<DomStateResult>(BridgeMethods.DomState, new DomStateParams { Target = target }, _options.CommandTimeout, cancellationToken));
    }

    /// <summary>
    /// <c>act.*</c> (S29a): sent only by a daemon with actions for <c>web</c> (<see cref="WebOptions.ActionsEnabled"/>, invariant 24) and
    /// only by the web action executor after the guard. <see cref="WebPageHungException"/> and <see cref="BridgeClosedException"/> from
    /// here mean "not sent"; a <see cref="TimeoutException"/> after <paramref name="timeout"/> means "sent, not confirmed".
    /// </summary>
    public Task<ActResult> ActAsync(string method, object parameters, int tabId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!_options.ActionsEnabled)
        {
            throw new InvalidOperationException("This daemon is read-only for web pages; it never sends act.* (invariant 24).");
        }

        if (!BridgeMethods.ActionRequests.Contains(method))
        {
            throw new ArgumentException($"Not a bridge action: {method}.", nameof(method));
        }

        ThrowIfClosed();
        ThrowIfHung(tabId);
        return WatchAsync(tabId, _channel.RequestAsync<ActResult>(method, parameters, timeout, cancellationToken));
    }

    /// <summary>Whether requests to the tab currently fail at once (tests, diagnostics).</summary>
    public bool IsHung(int tabId)
    {
        lock (_lock)
        {
            return _hung.ContainsKey(tabId);
        }
    }

    private async Task<T> WatchAsync<T>(int tabId, Task<T> request)
    {
        try
        {
            return await request.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or BridgeException { Code: BridgeErrorCodes.Timeout })
        {
            MarkHung(tabId);
            throw;
        }
    }

    private void ThrowIfHung(int tabId)
    {
        if (IsHung(tabId))
        {
            throw new WebPageHungException($"Tab {tabId} is not responding (an earlier request timed out).");
        }
    }

    private void MarkHung(int tabId)
    {
        CancellationTokenSource stop;
        lock (_lock)
        {
            if (IsClosed || _hung.ContainsKey(tabId))
            {
                return;
            }

            stop = new CancellationTokenSource();
            _hung[tabId] = stop;
            _snapshots.Remove(tabId);
        }

        _ = ProbeAsync(tabId, stop);
    }

    /// <summary>Probes a hung tab until it answers (any answer but a timeout), the tab navigates or the session ends.</summary>
    private async Task ProbeAsync(int tabId, CancellationTokenSource stop)
    {
        try
        {
            while (!stop.IsCancellationRequested && !IsClosed)
            {
                await Task.Delay(HungProbeInterval, _time, stop.Token).ConfigureAwait(false);
                try
                {
                    await _channel.RequestAsync<DomHitTestResult>(BridgeMethods.DomHitTest, new DomHitTestParams { TabId = tabId, X = 0, Y = 0 },
                        _options.HitTestTimeout, stop.Token).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is TimeoutException or BridgeException { Code: BridgeErrorCodes.Timeout })
                {
                    // still hung
                }
                catch (BridgeException)
                {
                    break; // it answered (e.g. the tab is gone): requests decide themselves
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or BridgeClosedException)
        {
            // navigation or session end
        }
        finally
        {
            ClearHung(tabId, stop);
        }
    }

    private void ClearHung(int tabId, CancellationTokenSource? only = null)
    {
        CancellationTokenSource? stop;
        lock (_lock)
        {
            if (!_hung.TryGetValue(tabId, out stop) || (only is not null && stop != only))
            {
                return;
            }

            _hung.Remove(tabId);
        }

        stop.Cancel(); // not disposed: the probe may still read its token (no timer behind it)
    }

    private void OnTabsChanged(int? tabId)
    {
        lock (_lock)
        {
            _pages = null;
            if (tabId is { } id)
            {
                _snapshots.Remove(id);
            }
            else
            {
                _snapshots.Clear();
            }
        }

        if (tabId is { } changed)
        {
            ClearHung(changed); // a navigation brings a new document (or a new renderer)
        }
    }

    private void ThrowIfClosed()
    {
        if (IsClosed)
        {
            throw new BridgeClosedException("The browser extension of this session disconnected.");
        }
    }

    private void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            Closed?.Invoke(this);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.TabsChanged -= OnTabsChanged;
        int[] hung;
        lock (_lock)
        {
            hung = [.. _hung.Keys];
        }

        foreach (var tabId in hung)
        {
            ClearHung(tabId);
        }

        await _channel.DisposeAsync().ConfigureAwait(false);
        Close();
    }

    public override string ToString() => $"{Extension.BrowserName} {Extension.BrowserVersion} (pid {BrowserPid})";
}

/// <summary>A request to a tab that counts as hung (an earlier request timed out); it was not sent.</summary>
public sealed class WebPageHungException(string message) : TimeoutException(message);
