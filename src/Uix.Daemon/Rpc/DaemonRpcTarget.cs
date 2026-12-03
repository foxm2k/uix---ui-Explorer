using System.Globalization;
using StreamJsonRpc;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Selectors;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Rpc;

/// <summary>JSON-RPC methods of the daemon (SPEC §6.4). One instance per client connection.</summary>
internal sealed class DaemonRpcTarget(ClientSession session, DaemonServer server)
{
    [JsonRpcMethod(UixMethods.SystemHello, UseSingleObjectParameterDeserialization = true)]
    public HelloResult Hello(HelloParams request)
    {
        if (request.ProtocolVersion != ProtocolInfo.Version)
        {
            throw new LocalRpcException(
                $"Unsupported protocol version {request.ProtocolVersion}; this daemon speaks version {ProtocolInfo.Version}.")
            {
                ErrorCode = UixErrorCodes.InvalidParams,
            };
        }

        session.ClientName = request.Client;
        server.Log.Info($"client #{session.Id} is '{request.Client}'");
        // Drivers = the ready ones (SPEC-PHASE3 §2); driverStatus names every configured driver with its state.
        var statuses = server.Elements.DriverStatuses;
        return new HelloResult
        {
            ServerVersion = server.Options.ServerVersion,
            ProtocolVersion = ProtocolInfo.Version,
            Drivers = statuses.Where(s => s.State == DriverState.Ready).Select(s => s.Tech).ToArray(),
            Capabilities = server.Options.Capabilities,
            DriverStatus = statuses,
        };
    }

    [JsonRpcMethod(UixMethods.SystemShutdown, UseSingleObjectParameterDeserialization = true)]
    public EmptyResult Shutdown(ShutdownParams? request = null)
    {
        server.Log.Info($"shutdown requested by client #{session.Id} ('{session.ClientName}')");
        server.RequestShutdown(afterResponse: true);
        return EmptyResult.Instance;
    }

    [JsonRpcMethod(UixMethods.TreeRoots, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeRootsResult> TreeRootsAsync(TreeRootsParams? request = null, CancellationToken cancellationToken = default) =>
        GuardAsync(UixMethods.TreeRoots, async () => new TreeRootsResult
        {
            Nodes = await server.Elements.GetRootsAsync(request?.View ?? TreeView.Control, cancellationToken).ConfigureAwait(false),
        });

    [JsonRpcMethod(UixMethods.TreeChildren, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeChildrenResult> TreeChildrenAsync(TreeChildrenParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        var offset = request.Offset ?? 0;
        var limit = request.Limit ?? ProtocolLimits.DefaultChildrenLimit;
        if (offset < 0)
        {
            throw InvalidParams("offset must be >= 0.");
        }

        if (limit is < 1 or > ProtocolLimits.MaxChildrenLimit)
        {
            throw InvalidParams($"limit must be between 1 and {ProtocolLimits.MaxChildrenLimit}.");
        }

        return GuardAsync(UixMethods.TreeChildren, async () =>
        {
            var page = await server.Elements.GetChildrenAsync(request.ElementId, request.View ?? TreeView.Control, offset, limit, cancellationToken)
                .ConfigureAwait(false);
            return new TreeChildrenResult { Nodes = page.Nodes, Total = page.Total };
        });
    }

    [JsonRpcMethod(UixMethods.TreeAncestors, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeAncestorsResult> TreeAncestorsAsync(TreeAncestorsParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        return GuardAsync(UixMethods.TreeAncestors, async () => new TreeAncestorsResult
        {
            Nodes = await server.Elements.GetPathAsync(request.ElementId, request.View ?? TreeView.Control, cancellationToken).ConfigureAwait(false),
        });
    }

    [JsonRpcMethod(UixMethods.ElementProperties, UseSingleObjectParameterDeserialization = true)]
    public Task<ElementPropertiesResult> ElementPropertiesAsync(ElementPropertiesParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        return GuardAsync(UixMethods.ElementProperties, () => server.Elements.GetPropertiesAsync(request.ElementId, cancellationToken));
    }

    [JsonRpcMethod(UixMethods.ElementFromPoint, UseSingleObjectParameterDeserialization = true)]
    public Task<ElementFromPointResult> ElementFromPointAsync(ElementFromPointParams request, CancellationToken cancellationToken = default) =>
        GuardAsync(UixMethods.ElementFromPoint, async () =>
        {
            var located = await server.Elements.FromPointAsync(request.X, request.Y, request.Tech, strict: true, cancellationToken).ConfigureAwait(false)
                ?? throw new LocalRpcException(request.Tech is null
                    ? $"No element at {request.X},{request.Y}."
                    : $"No {request.Tech} element at {request.X},{request.Y}.") { ErrorCode = UixErrorCodes.NotFound };
            return new ElementFromPointResult { Node = located.Node };
        });

    [JsonRpcMethod(UixMethods.ElementScreenshot, UseSingleObjectParameterDeserialization = true)]
    public Task<ElementScreenshotResult> ElementScreenshotAsync(ElementScreenshotParams request, CancellationToken cancellationToken = default)
    {
        if ((request.ElementId is null) == (request.Rect is null))
        {
            throw InvalidParams("Give exactly one of 'elementId' or 'rect'.");
        }

        if (request.ElementId is { } id)
        {
            RequireElementId(id);
        }
        else if (request.Rect is { Width: <= 0 } or { Height: <= 0 })
        {
            throw InvalidParams("rect width and height must be positive.");
        }

        if (request.Padding is < 0 or > ProtocolLimits.MaxScreenshotPadding)
        {
            throw InvalidParams($"padding must be between 0 and {ProtocolLimits.MaxScreenshotPadding}.");
        }

        if (request.MaxDimension is < ProtocolLimits.MinScreenshotDimension or > ProtocolLimits.MaxScreenshotDimension)
        {
            throw InvalidParams($"maxDimension must be between {ProtocolLimits.MinScreenshotDimension} and {ProtocolLimits.MaxScreenshotDimension}.");
        }

        return GuardAsync(UixMethods.ElementScreenshot, async () =>
        {
            try
            {
                return await server.Screenshots.CaptureAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (NotCapturableException ex)
            {
                throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.NotCapturable };
            }
            catch (InvalidScreenshotRequestException ex)
            {
                throw InvalidParams(ex.Message);
            }
        });
    }

    [JsonRpcMethod(UixMethods.PickerStart, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> PickerStartAsync(PickerStartParams? request = null)
    {
        try
        {
            await server.Picker.StartAsync(session, request?.Tech).ConfigureAwait(false);
            return EmptyResult.Instance;
        }
        catch (PickerBusyException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.PickerBusy };
        }
        catch (UnsupportedTechException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.UnsupportedTech };
        }
    }

    [JsonRpcMethod(UixMethods.PickerCancel, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> PickerCancelAsync(PickerCancelParams? request = null)
    {
        await server.Picker.CancelAsync(PickerCancelReason.Request).ConfigureAwait(false);
        return EmptyResult.Instance;
    }

    [JsonRpcMethod(UixMethods.SelectorParse, UseSingleObjectParameterDeserialization = true)]
    public SelectorParseResult SelectorParse(SelectorParseParams request)
    {
        RequireSelectorText(request.Text);
        return server.Selectors.Parse(request.Text);
    }

    [JsonRpcMethod(UixMethods.SelectorValidate, UseSingleObjectParameterDeserialization = true)]
    public Task<SelectorValidateResult> SelectorValidateAsync(SelectorValidateParams request, CancellationToken cancellationToken = default)
    {
        RequireSelectorText(request.Text);
        var timeoutMs = request.TimeoutMs ?? ProtocolLimits.DefaultValidateTimeoutMs;
        if (timeoutMs is < 1 or > ProtocolLimits.MaxValidateTimeoutMs)
        {
            throw InvalidParams($"timeoutMs must be between 1 and {ProtocolLimits.MaxValidateTimeoutMs}.");
        }

        var maxResults = request.MaxResults ?? ProtocolLimits.DefaultValidateMaxResults;
        if (maxResults is < 1 or > ProtocolLimits.MaxValidateMaxResults)
        {
            throw InvalidParams($"maxResults must be between 1 and {ProtocolLimits.MaxValidateMaxResults}.");
        }

        return GuardAsync(UixMethods.SelectorValidate, async () =>
        {
            try
            {
                return await server.Selectors.ValidateAsync(
                    request.Text, TimeSpan.FromMilliseconds(timeoutMs), maxResults, request.Highlight ?? false, cancellationToken).ConfigureAwait(false);
            }
            catch (SelectorSyntaxException ex)
            {
                throw new LocalRpcException(ex.Message)
                {
                    ErrorCode = UixErrorCodes.SelectorSyntax,
                    ErrorData = new SelectorSyntaxErrorData
                    {
                        Start = ex.Diagnostic.Span.Start,
                        End = ex.Diagnostic.Span.End,
                        Expected = ex.Diagnostic.Expected ?? [],
                    },
                };
            }
        });
    }

    [JsonRpcMethod(UixMethods.SelectorGenerate, UseSingleObjectParameterDeserialization = true)]
    public Task<SelectorGenerateResult> SelectorGenerateAsync(SelectorGenerateParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        return GuardAsync(UixMethods.SelectorGenerate, () => GuardTargetAsync(() => server.Selectors.GenerateAsync(
            request.ElementId, TimeSpan.FromMilliseconds(ProtocolLimits.GenerateTimeoutMs), cancellationToken, webAlternative: true)));
    }

    [JsonRpcMethod(UixMethods.SelectorModel, UseSingleObjectParameterDeserialization = true)]
    public Task<SelectorModelResult> SelectorModelAsync(SelectorModelParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        if (request.Text is { } text)
        {
            RequireSelectorText(text);
        }

        return GuardAsync(UixMethods.SelectorModel, () => GuardTargetAsync(() => server.Selectors.ModelAsync(
            request.ElementId, request.Text, TimeSpan.FromMilliseconds(ProtocolLimits.GenerateTimeoutMs), cancellationToken)));
    }

    [JsonRpcMethod(UixMethods.SelectorAnchor, UseSingleObjectParameterDeserialization = true)]
    public Task<SelectorAnchorResult> SelectorAnchorAsync(SelectorAnchorParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        RequireElementId(request.AnchorElementId);
        if (request.ContextElementId is { } context)
        {
            RequireElementId(context);
        }

        return GuardAsync(UixMethods.SelectorAnchor, () => GuardTargetAsync(() => server.Selectors.AnchorAsync(
            request.ElementId, request.AnchorElementId, request.ContextElementId, TimeSpan.FromMilliseconds(ProtocolLimits.GenerateTimeoutMs), cancellationToken)));
    }

    [JsonRpcMethod(UixMethods.SelectorBuild, UseSingleObjectParameterDeserialization = true)]
    public SelectorBuildResult SelectorBuild(SelectorBuildParams request)
    {
        var segments = request.Model.Segments;
        if (segments.Count > ProtocolLimits.MaxModelSegments)
        {
            throw InvalidParams($"model.segments may contain at most {ProtocolLimits.MaxModelSegments} entries.");
        }

        foreach (var segment in segments)
        {
            if (segment is null || segment.Attributes is null || segment.Attributes.Any(a => a is null))
            {
                throw InvalidParams("model.segments and their attributes must not contain null entries.");
            }

            if (segment.Nth is < 1)
            {
                throw InvalidParams("nth is 1-based and must be at least 1.");
            }

            if (segment.Anchors is { } anchors && anchors.Any(a => a is null || a.Selector is null || a.MaxDistance is < 1))
            {
                throw InvalidParams("model.segments[].anchors must not contain null entries; every anchor needs a selector and maxDistance ≥ 1.");
            }

            // SPEC-PHASE2 §5.2: only meaningful for "fuzzy" (ignored otherwise), then 0 < t ≤ 1 with at most 3 decimals.
            foreach (var attribute in segment.Attributes)
            {
                if (attribute is { Op: FilterOp.Fuzzy, Threshold: { } t } && !(t > 0 && t <= 1 && Math.Round(t, 3) == t))
                {
                    throw InvalidParams($"threshold of '{attribute.Key}' must be greater than 0 and at most 1, with at most 3 decimal places.");
                }
            }
        }

        return server.Selectors.Build(request.Model);
    }

    [JsonRpcMethod(UixMethods.HighlightShow, UseSingleObjectParameterDeserialization = true)]
    public Task<HighlightShowResult> HighlightShowAsync(HighlightShowParams request, CancellationToken cancellationToken = default)
    {
        if (request.Targets.Count is 0 or > ProtocolLimits.MaxHighlightTargets)
        {
            throw InvalidParams($"targets must contain 1 to {ProtocolLimits.MaxHighlightTargets} entries.");
        }

        foreach (var target in request.Targets)
        {
            if (target is null || (target.ElementId is null) == (target.Rect is null))
            {
                throw InvalidParams("Every target needs exactly one of 'elementId' or 'rect'.");
            }

            if (target.ElementId is { } id)
            {
                RequireElementId(id);
            }
            else if (target.Rect is { Width: <= 0 } or { Height: <= 0 })
            {
                throw InvalidParams("rect width and height must be positive.");
            }
        }

        var color = request.Color is null ? HighlightService.DefaultColorRgb : ParseColor(request.Color);
        var durationMs = request.DurationMs ?? ProtocolLimits.DefaultHighlightDurationMs;
        if (durationMs is < 1 or > ProtocolLimits.MaxHighlightDurationMs)
        {
            throw InvalidParams($"durationMs must be between 1 and {ProtocolLimits.MaxHighlightDurationMs}.");
        }

        return GuardAsync(UixMethods.HighlightShow, async () =>
        {
            var boxes = new List<HighlightBox>(request.Targets.Count);
            foreach (var target in request.Targets)
            {
                if (target.Rect is { } rect)
                {
                    boxes.Add(new HighlightBox(SelectorService.ToScreenRect(rect), request.Label));
                    continue;
                }

                // Fresh rectangle: the element may have moved since it was found. Offscreen or without rectangle = skipped
                // (e.g. list items scrolled out of view would otherwise be framed outside their list).
                var node = await server.Elements.DescribeAsync(target.ElementId!, cancellationToken).ConfigureAwait(false);
                if (node.Rect is { Width: > 0, Height: > 0 } bounds && !node.IsOffscreen)
                {
                    boxes.Add(new HighlightBox(SelectorService.ToScreenRect(bounds), request.Label ?? NodeLabels.For(node)));
                }
            }

            var highlightId = await server.Highlights.ShowAsync(boxes, color, TimeSpan.FromMilliseconds(durationMs)).ConfigureAwait(false);
            return new HighlightShowResult { HighlightId = highlightId };
        });
    }

    [JsonRpcMethod(UixMethods.HighlightClear, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> HighlightClearAsync(HighlightClearParams? request = null)
    {
        await server.Highlights.ClearAsync(request?.HighlightId).ConfigureAwait(false);
        return EmptyResult.Instance;
    }

    private static async Task<T> GuardTargetAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (SelectorTargetException ex)
        {
            throw InvalidParams(ex.Message);
        }
    }

    /// <summary><c>#RRGGBB</c> → 0xRRGGBB.</summary>
    internal static uint ParseColor(string color) =>
        color.Length == 7 && color[0] == '#' &&
        uint.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? rgb
            : throw InvalidParams($"color '{color}' is invalid; expected '#RRGGBB'.");

    private static void RequireSelectorText(string text)
    {
        if (text.Length > ProtocolLimits.MaxSelectorLength)
        {
            throw InvalidParams($"text is longer than {ProtocolLimits.MaxSelectorLength} characters.");
        }
    }

    private static void RequireElementId(string elementId)
    {
        if (!ElementRegistry.IsWellFormed(elementId))
        {
            throw InvalidParams($"elementId '{elementId}' is malformed; expected an id like 'e:42' from an earlier response.");
        }
    }

    private static LocalRpcException InvalidParams(string message) => new(message) { ErrorCode = UixErrorCodes.InvalidParams };

    /// <summary>Maps driver failures to protocol errors (SPEC §6.4); a target app can never crash the daemon (AK5).</summary>
    private async Task<T> GuardAsync<T>(string method, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ElementStaleException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.ElementStale };
        }
        catch (ElementAccessDeniedException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.AccessDenied };
        }
        catch (UnsupportedTechException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.UnsupportedTech };
        }
        catch (TimeoutException ex)
        {
            server.Log.Warn($"{method} (client #{session.Id}) timed out: {ex.Message}");
            var message = ex is SelectorTimeoutException ? ex.Message : ex.Message + " The target application may be hung.";
            throw new LocalRpcException(message) { ErrorCode = UixErrorCodes.Timeout };
        }
        catch (Exception ex) when (ex is not (LocalRpcException or OperationCanceledException))
        {
            server.Log.Error($"{method} (client #{session.Id}) failed: {ex}");
            throw;
        }
    }
}
