using System.Globalization;
using StreamJsonRpc;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon.Actions;
using Uix.Daemon.Elements;
using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Daemon.Recorder;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Selectors;
using Uix.Daemon.Snapshots;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using CoreActionMode = Uix.Core.Actions.ActionMode;
using WireActionMode = Uix.Protocol.Dtos.ActionMode;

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
            ActionPolicy = server.Actions.PolicyInfo,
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

    [JsonRpcMethod(UixMethods.TreeWatch, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeWatchResult> TreeWatchAsync(TreeWatchParams request, CancellationToken cancellationToken = default)
    {
        foreach (var (list, name) in new[] { (request.Add, "add"), (request.Remove, "remove") })
        {
            if (list is null)
            {
                continue;
            }

            if (list.Count > ProtocolLimits.MaxWatchPerConnection)
            {
                throw InvalidParams($"{name} has more than {ProtocolLimits.MaxWatchPerConnection} entries.");
            }

            foreach (var id in list)
            {
                RequireElementId(id);
            }
        }

        return GuardAsync(UixMethods.TreeWatch, () => server.Watches.WatchAsync(session, request.Add, request.Remove, request.View, cancellationToken));
    }

    [JsonRpcMethod(UixMethods.TreeUnwatch, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> TreeUnwatchAsync(TreeUnwatchParams? request = null)
    {
        await server.Watches.UnwatchAsync(session).ConfigureAwait(false);
        return EmptyResult.Instance;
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

    [JsonRpcMethod(UixMethods.PageSnapshot, UseSingleObjectParameterDeserialization = true)]
    public Task<PageSnapshotResult> PageSnapshotAsync(PageSnapshotParams request, CancellationToken cancellationToken = default)
    {
        RequireRoot(request.ElementId, request.Selector);
        if (request.MaxNodes is < 1 or > ProtocolLimits.MaxSnapshotNodes)
        {
            throw InvalidParams($"maxNodes must be between 1 and {ProtocolLimits.MaxSnapshotNodes}.");
        }

        if (request.MaxChars is < ProtocolLimits.MinSnapshotChars or > ProtocolLimits.MaxSnapshotChars)
        {
            throw InvalidParams($"maxChars must be between {ProtocolLimits.MinSnapshotChars} and {ProtocolLimits.MaxSnapshotChars}.");
        }

        return GuardAsync(UixMethods.PageSnapshot, () => GuardSnapshotAsync(() => server.Snapshots.SnapshotAsync(request, cancellationToken)));
    }

    [JsonRpcMethod(UixMethods.PageAnnotatedScreenshot, UseSingleObjectParameterDeserialization = true)]
    public Task<AnnotatedScreenshotResult> PageAnnotatedScreenshotAsync(AnnotatedScreenshotParams request, CancellationToken cancellationToken = default)
    {
        RequireRoot(request.ElementId, request.Selector);
        if (request.Padding is < 0 or > ProtocolLimits.MaxScreenshotPadding)
        {
            throw InvalidParams($"padding must be between 0 and {ProtocolLimits.MaxScreenshotPadding}.");
        }

        if (request.MaxDimension is < ProtocolLimits.MinScreenshotDimension or > ProtocolLimits.MaxScreenshotDimension)
        {
            throw InvalidParams($"maxDimension must be between {ProtocolLimits.MinScreenshotDimension} and {ProtocolLimits.MaxScreenshotDimension}.");
        }

        if (request.MaxMarks is < 1 or > ProtocolLimits.MaxScreenshotMarks)
        {
            throw InvalidParams($"maxMarks must be between 1 and {ProtocolLimits.MaxScreenshotMarks}.");
        }

        return GuardAsync(UixMethods.PageAnnotatedScreenshot, () => GuardSnapshotAsync(async () =>
        {
            try
            {
                return await server.Snapshots.AnnotatedScreenshotAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (NotCapturableException ex)
            {
                throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.NotCapturable };
            }
        }));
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

    [JsonRpcMethod(UixMethods.RecorderStart, UseSingleObjectParameterDeserialization = true)]
    public async Task<RecorderStartResult> RecorderStartAsync(RecorderStartParams? request = null)
    {
        try
        {
            await server.Recorder.StartAsync(session, request?.PreferTech).ConfigureAwait(false);
            return new RecorderStartResult();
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

    [JsonRpcMethod(UixMethods.RecorderPause, UseSingleObjectParameterDeserialization = true)]
    public Task<EmptyResult> RecorderPauseAsync(RecorderPauseParams? request = null) =>
        RecorderCallAsync(async () =>
        {
            await server.Recorder.PauseAsync(session).ConfigureAwait(false);
            return EmptyResult.Instance;
        });

    [JsonRpcMethod(UixMethods.RecorderResume, UseSingleObjectParameterDeserialization = true)]
    public Task<EmptyResult> RecorderResumeAsync(RecorderResumeParams? request = null) =>
        RecorderCallAsync(async () =>
        {
            await server.Recorder.ResumeAsync(session).ConfigureAwait(false);
            return EmptyResult.Instance;
        });

    [JsonRpcMethod(UixMethods.RecorderStop, UseSingleObjectParameterDeserialization = true)]
    public Task<RecorderStopResult> RecorderStopAsync(RecorderStopParams? request = null) =>
        RecorderCallAsync(async () => new RecorderStopResult { Steps = await server.Recorder.StopAsync(session).ConfigureAwait(false) });

    private static async Task<T> RecorderCallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (RecorderNotActiveException ex)
        {
            throw InvalidParams(ex.Message);
        }
    }

    /// <summary><c>code.export</c> (SPEC-PHASE5 §6.6): stateless; the steps (and their texts) are never logged.</summary>
    [JsonRpcMethod(UixMethods.CodeExport, UseSingleObjectParameterDeserialization = true)]
    public CodeExportResult CodeExport(CodeExportParams request)
    {
        if (request?.Steps is null)
        {
            throw InvalidParams("steps is required.");
        }

        if (request.Steps.Count > ProtocolLimits.MaxRecordedSteps)
        {
            throw InvalidParams($"At most {ProtocolLimits.MaxRecordedSteps} steps can be exported.");
        }

        if (request.TimeoutMs is < 0 or > ProtocolLimits.MaxActionTimeoutMs)
        {
            throw InvalidParams($"timeoutMs must be 0–{ProtocolLimits.MaxActionTimeoutMs}.");
        }

        if (request.Steps.Any(s => s is null || s.Warnings is null) || !Enum.IsDefined(request.Language))
        {
            throw InvalidParams("Every step needs id, kind and warnings; language must be python, csharp or cli.");
        }

        return CodeExportMapper.Export(request);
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

    [JsonRpcMethod(UixMethods.ActionClick, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionClickAsync(ClickParams request, CancellationToken cancellationToken = default)
    {
        if (request.ClickCount is < 1 or > 2)
        {
            throw InvalidParams("clickCount must be 1 or 2.");
        }

        var core = new ActionRequest
        {
            Kind = ActionKind.Click,
            Mode = ToCore(request.Mode),
            Button = request.Button switch
            {
                MouseButton.Right => ClickButton.Right,
                MouseButton.Middle => ClickButton.Middle,
                _ => ClickButton.Left,
            },
            ClickCount = request.ClickCount ?? 1,
            Modifiers = ParseModifiers(request.Modifiers),
            Offset = request.Offset is { } offset ? new ActionPoint(offset.X, offset.Y) : null,
        };
        return RunActionAsync(UixMethods.ActionClick, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    [JsonRpcMethod(UixMethods.ActionType, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionTypeAsync(TypeParams request, CancellationToken cancellationToken = default)
    {
        // Never echo the text: the messages name only its length (invariant 19).
        if (request.Text.Length is 0 or > ProtocolLimits.MaxTypeTextLength)
        {
            throw InvalidParams($"text must have 1 to {ProtocolLimits.MaxTypeTextLength} characters (got {request.Text.Length}).");
        }

        var core = new ActionRequest
        {
            Kind = ActionKind.Type,
            Mode = ToCore(request.Mode),
            Text = request.Text,
            Replace = request.Replace ?? true,
            Sensitive = request.Sensitive ?? false,
        };
        return RunActionAsync(UixMethods.ActionType, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    [JsonRpcMethod(UixMethods.ActionSendKeys, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionSendKeysAsync(SendKeysParams request, CancellationToken cancellationToken = default)
    {
        var parsed = KeyChordParser.Parse(request.Keys);
        if (parsed.Error is { } error)
        {
            throw new LocalRpcException($"Invalid keys at {error.Start}: {error.Message}")
            {
                ErrorCode = UixErrorCodes.InvalidParams,
                ErrorData = new SelectorSyntaxErrorData { Start = error.Start, End = error.End, Expected = error.Expected },
            };
        }

        var core = new ActionRequest { Kind = ActionKind.SendKeys, Mode = ToCore(request.Mode), Keys = parsed.Sequence };
        return RunActionAsync(UixMethods.ActionSendKeys, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    [JsonRpcMethod(UixMethods.ActionInvoke, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionInvokeAsync(InvokeParams request, CancellationToken cancellationToken = default)
    {
        var core = new ActionRequest { Kind = ActionKind.Invoke, Mode = SemanticOnly(request.Mode, "invoke") };
        return RunActionAsync(UixMethods.ActionInvoke, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    [JsonRpcMethod(UixMethods.ActionSelect, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionSelectAsync(SelectParams request, CancellationToken cancellationToken = default)
    {
        if (request.ItemText is not null && request.ItemNth is not null)
        {
            throw InvalidParams("Give at most one of 'itemText' or 'itemNth'.");
        }

        if (request.ItemNth is < 1)
        {
            throw InvalidParams("itemNth is 1-based and must be at least 1.");
        }

        var core = new ActionRequest
        {
            Kind = ActionKind.Select,
            Mode = ToCore(request.Mode),
            ItemText = request.ItemText,
            ItemNth = request.ItemNth,
            Additive = request.Additive ?? false,
        };
        return RunActionAsync(UixMethods.ActionSelect, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    [JsonRpcMethod(UixMethods.ActionFocus, UseSingleObjectParameterDeserialization = true)]
    public Task<ActionResult> ActionFocusAsync(FocusParams request, CancellationToken cancellationToken = default)
    {
        var core = new ActionRequest { Kind = ActionKind.Focus, Mode = SemanticOnly(request.Mode, "focus") };
        return RunActionAsync(UixMethods.ActionFocus, request.ElementId, request.Selector, request.TimeoutMs, request.DryRun, request.ProcessScope, core, cancellationToken);
    }

    private Task<ActionResult> RunActionAsync(
        string method, string? elementId, string? selector, int? timeoutMs, bool? dryRun, IReadOnlyList<string>? processScope, ActionRequest request,
        CancellationToken cancellationToken)
    {
        if ((elementId is null) == (selector is null))
        {
            throw InvalidParams("Give exactly one of 'elementId' or 'selector'.");
        }

        if (elementId is not null)
        {
            RequireElementId(elementId);
        }
        else
        {
            RequireSelectorText(selector!);
        }

        if (timeoutMs is < 0 or > ProtocolLimits.MaxActionTimeoutMs)
        {
            throw InvalidParams($"timeoutMs must be between 0 and {ProtocolLimits.MaxActionTimeoutMs}.");
        }

        IReadOnlyList<ProcessRule>? scope = null;
        if (processScope is not null)
        {
            try
            {
                scope = processScope.Select(p => ProcessRule.Parse(p ?? "", allowConfirmation: false)).ToArray();
            }
            catch (ArgumentException ex)
            {
                throw InvalidParams($"processScope: {ex.Message}");
            }
        }

        var call = new ActionCall
        {
            Method = method,
            ElementId = elementId,
            Selector = selector,
            TimeoutMs = timeoutMs,
            DryRun = dryRun ?? false,
            Scope = scope,
            Request = request,
        };
        return GuardAsync(method, async () =>
        {
            try
            {
                return await server.Actions.RunAsync(Caller(), call, cancellationToken).ConfigureAwait(false);
            }
            catch (ActionRejectedException ex)
            {
                throw new LocalRpcException(ex.Message)
                {
                    ErrorCode = ex.Verdict.Code,
                    ErrorData = ex.Verdict.Code == UixErrorCodes.ActionsDisabled ? null : new ActionErrorData { Reason = ex.Verdict.Reason, Process = ex.Verdict.Process },
                };
            }
            catch (ActionNotActionableException ex)
            {
                throw new LocalRpcException(ex.Message)
                {
                    ErrorCode = UixErrorCodes.NotActionable,
                    ErrorData = new ActionErrorData
                    {
                        Reason = ex.Reason,
                        Count = ex.Count,
                        WaitedMs = (int)Math.Clamp(ex.Waited.TotalMilliseconds, 0, int.MaxValue),
                        Unmet = ex.Unmet.Count == 0 ? null : ex.Unmet,
                        Matches = ex.Matches.Count == 0 ? null : ex.Matches.Select(server.Elements.Register).ToArray(),
                    },
                };
            }
            catch (ActionFailedException ex)
            {
                throw new LocalRpcException(ex.Message)
                {
                    ErrorCode = UixErrorCodes.ActionFailed,
                    ErrorData = new ActionErrorData { Reason = ex.Reason, Partial = ex.Partial ? true : null },
                };
            }
            catch (PickerBusyException ex)
            {
                throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.PickerBusy };
            }
            catch (SelectorSyntaxException ex)
            {
                throw new LocalRpcException(ex.Message)
                {
                    ErrorCode = UixErrorCodes.SelectorSyntax,
                    ErrorData = new SelectorSyntaxErrorData { Start = ex.Diagnostic.Span.Start, End = ex.Diagnostic.Span.End, Expected = ex.Diagnostic.Expected ?? [] },
                };
            }
        });
    }

    private ActionCaller Caller()
    {
        if (!session.ClientProcessResolved)
        {
            session.ClientProcessId = server.ActionPlatform?.ClientProcessId(session.Connection);
            session.ClientProcessResolved = true;
        }

        return new ActionCaller(session.Id, session.ClientName, session.ClientProcessId);
    }

    private static CoreActionMode ToCore(WireActionMode? mode) => mode switch
    {
        WireActionMode.Semantic => CoreActionMode.Semantic,
        WireActionMode.Hardware => CoreActionMode.Hardware,
        _ => CoreActionMode.Auto,
    };

    private static CoreActionMode SemanticOnly(WireActionMode? mode, string action) => mode == WireActionMode.Hardware
        ? throw InvalidParams($"{action} is always semantic; mode 'hardware' is not possible.")
        : ToCore(mode);

    private static KeyModifiers ParseModifiers(IReadOnlyList<string>? modifiers)
    {
        var result = KeyModifiers.None;
        foreach (var modifier in modifiers ?? [])
        {
            result |= modifier?.ToLowerInvariant() switch
            {
                "ctrl" or "control" => KeyModifiers.Ctrl,
                "shift" => KeyModifiers.Shift,
                "alt" => KeyModifiers.Alt,
                _ => throw InvalidParams($"Unknown modifier '{modifier}'; expected 'ctrl', 'shift' or 'alt'."),
            };
        }

        return result;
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

    /// <summary>Exactly one of <c>elementId</c>/<c>selector</c>, each well-formed (snapshots, SPEC-PHASE5 §5.1).</summary>
    private static void RequireRoot(string? elementId, string? selector)
    {
        if ((elementId is null) == (selector is null))
        {
            throw InvalidParams("Give exactly one of 'elementId' or 'selector'.");
        }

        if (elementId is not null)
        {
            RequireElementId(elementId);
        }
        else
        {
            RequireSelectorText(selector!);
        }
    }

    /// <summary>Root selector errors of snapshots: syntax → <c>SelectorSyntax</c>, not exactly one match → <c>InvalidParams</c>.</summary>
    private static async Task<T> GuardSnapshotAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (SnapshotRootException ex)
        {
            throw InvalidParams(ex.Message);
        }
        catch (SelectorSyntaxException ex)
        {
            throw new LocalRpcException(ex.Message)
            {
                ErrorCode = UixErrorCodes.SelectorSyntax,
                ErrorData = new SelectorSyntaxErrorData { Start = ex.Diagnostic.Span.Start, End = ex.Diagnostic.Span.End, Expected = ex.Diagnostic.Expected ?? [] },
            };
        }
    }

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
