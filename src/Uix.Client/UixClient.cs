using System.IO.Pipes;
using StreamJsonRpc;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Client;

/// <summary>.NET client for the Uix daemon: connect (with auto-start), call methods, receive notifications.</summary>
public sealed partial class UixClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _stream;
    private readonly JsonRpc _rpc;

    private UixClient(NamedPipeClientStream stream, bool daemonWasStarted)
    {
        _stream = stream;
        DaemonWasStarted = daemonWasStarted;
        _rpc = new ClientRpc(UixWire.CreateHandler(stream));
        _rpc.AddLocalRpcTarget(new NotificationTarget(this), new JsonRpcTargetOptions());
        Completion = _rpc.Completion.ContinueWith(static _ => { }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _rpc.StartListening();
    }

    public event Action<PickerHoverNotification>? PickerHover;

    public event Action<PickerPickedNotification>? PickerPicked;

    public event Action<PickerCancelledNotification>? PickerCancelled;

    /// <summary>F2 paused the picker (S8).</summary>
    public event Action<PickerPausedNotification>? PickerPaused;

    /// <summary><c>tree.changed</c>: changes of the elements this connection watches (<see cref="TreeWatchAsync"/>, capability <c>treeWatch</c>).</summary>
    public event Action<TreeChangedNotification>? TreeChanged;

    /// <summary><c>recorder.step</c>: a new recorded step (only on the connection that started the recording, capability <c>recorder</c>).</summary>
    public event Action<RecorderStepNotification>? RecorderStep;

    /// <summary><c>recorder.stepUpdated</c>: a step changed (selector ready, double click); replaces the step with the same id.</summary>
    public event Action<RecorderStepUpdatedNotification>? RecorderStepUpdated;

    /// <summary><c>recorder.state</c>: recording, paused or stopped.</summary>
    public event Action<RecorderStateNotification>? RecorderStateChanged;

    public HelloResult Server { get; private set; } = null!;

    /// <summary>True if this client started the daemon.</summary>
    public bool DaemonWasStarted { get; }

    /// <summary>Completes (never faults) when the connection to the daemon ends.</summary>
    public Task Completion { get; }

    public static async Task<UixClient> ConnectAsync(UixClientOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new UixClientOptions();
        var connection = await DaemonConnection.ConnectAsync(options, cancellationToken).ConfigureAwait(false);
        var stream = connection.Stream;
        var started = connection.DaemonWasStarted;
        var client = new UixClient(stream, started);
        try
        {
            client.Server = await client.InvokeAsync<HelloResult>(
                UixMethods.SystemHello,
                new HelloParams { Client = options.ClientName, ProtocolVersion = ProtocolInfo.Version },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return client;
    }

    /// <exception cref="UixRpcException">The daemon answered with an error (see <see cref="UixRpcException.Code"/>).</exception>
    public async Task<TResult> InvokeAsync<TResult>(string method, object parameters, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _rpc.InvokeWithParameterObjectAsync<TResult>(method, parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteRpcException ex) when (UixRpcException.From(ex) is { } normalized)
        {
            throw normalized;
        }
    }

    public Task PickerStartAsync(CancellationToken cancellationToken = default) => PickerStartAsync(null, cancellationToken);

    /// <param name="tech">Preferred driver while hovering (SPEC-PHASE3 §3.5); <c>null</c> = the router decides.</param>
    public Task PickerStartAsync(string? tech, CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.PickerStart, new PickerStartParams { Tech = tech }, cancellationToken);

    public Task PickerCancelAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.PickerCancel, new PickerCancelParams(), cancellationToken);

    public Task ShutdownAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.SystemShutdown, new ShutdownParams(), cancellationToken);

    public Task<TreeRootsResult> TreeRootsAsync(TreeView? view = null, CancellationToken cancellationToken = default) =>
        InvokeAsync<TreeRootsResult>(UixMethods.TreeRoots, new TreeRootsParams { View = view }, cancellationToken);

    public Task<TreeChildrenResult> TreeChildrenAsync(TreeChildrenParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<TreeChildrenResult>(UixMethods.TreeChildren, request, cancellationToken);

    public Task<TreeAncestorsResult> TreeAncestorsAsync(string elementId, TreeView? view = null, CancellationToken cancellationToken = default) =>
        InvokeAsync<TreeAncestorsResult>(UixMethods.TreeAncestors, new TreeAncestorsParams { ElementId = elementId, View = view }, cancellationToken);

    /// <summary>Changes this connection's watch set (SPEC-PHASE5 §3); changes arrive as <see cref="TreeChanged"/>.</summary>
    public Task<TreeWatchResult> TreeWatchAsync(TreeWatchParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<TreeWatchResult>(UixMethods.TreeWatch, request, cancellationToken);

    /// <summary>Empties this connection's watch set.</summary>
    public Task TreeUnwatchAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.TreeUnwatch, new TreeUnwatchParams(), cancellationToken);

    public Task<ElementPropertiesResult> ElementPropertiesAsync(string elementId, CancellationToken cancellationToken = default) =>
        InvokeAsync<ElementPropertiesResult>(UixMethods.ElementProperties, new ElementPropertiesParams { ElementId = elementId }, cancellationToken);

    public Task<ElementFromPointResult> ElementFromPointAsync(int x, int y, CancellationToken cancellationToken = default) =>
        ElementFromPointAsync(x, y, null, cancellationToken);

    /// <param name="tech">Only this driver's element (SPEC-PHASE3 §3.5); <c>null</c> = the router decides.</param>
    public Task<ElementFromPointResult> ElementFromPointAsync(int x, int y, string? tech, CancellationToken cancellationToken = default) =>
        InvokeAsync<ElementFromPointResult>(UixMethods.ElementFromPoint, new ElementFromPointParams { X = x, Y = y, Tech = tech }, cancellationToken);

    public Task<ElementScreenshotResult> ElementScreenshotAsync(ElementScreenshotParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ElementScreenshotResult>(UixMethods.ElementScreenshot, request, cancellationToken);

    /// <summary>Compact text snapshot of an element's subtree for language models (SPEC-PHASE5 §5, capability <c>snapshot</c>).</summary>
    public Task<PageSnapshotResult> PageSnapshotAsync(PageSnapshotParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<PageSnapshotResult>(UixMethods.PageSnapshot, request, cancellationToken);

    /// <summary>Screenshot with numbered marks on the interactive elements (Set-of-Mark, SPEC-PHASE5 §5.4).</summary>
    public Task<AnnotatedScreenshotResult> PageAnnotatedScreenshotAsync(AnnotatedScreenshotParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<AnnotatedScreenshotResult>(UixMethods.PageAnnotatedScreenshot, request, cancellationToken);

    public Task<SelectorParseResult> SelectorParseAsync(string text, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorParseResult>(UixMethods.SelectorParse, new SelectorParseParams { Text = text }, cancellationToken);

    /// <exception cref="UixRpcException"><c>SelectorSyntax</c> if the text does not parse, <c>Timeout</c> if the evaluation exceeds <c>timeoutMs</c>.</exception>
    public Task<SelectorValidateResult> SelectorValidateAsync(SelectorValidateParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorValidateResult>(UixMethods.SelectorValidate, request, cancellationToken);

    public Task<SelectorGenerateResult> SelectorGenerateAsync(string elementId, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorGenerateResult>(UixMethods.SelectorGenerate, new SelectorGenerateParams { ElementId = elementId }, cancellationToken);

    /// <param name="text">Selector text to map onto the element ("re-link"); <c>null</c> = the generated selection.</param>
    public Task<SelectorModelResult> SelectorModelAsync(string elementId, string? text = null, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorModelResult>(UixMethods.SelectorModel, new SelectorModelParams { ElementId = elementId, Text = text }, cancellationToken);

    public Task<SelectorBuildResult> SelectorBuildAsync(SelectorModel model, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorBuildResult>(UixMethods.SelectorBuild, new SelectorBuildParams { Model = model }, cancellationToken);

    public Task<SelectorAnchorResult> SelectorAnchorAsync(SelectorAnchorParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<SelectorAnchorResult>(UixMethods.SelectorAnchor, request, cancellationToken);

    public Task<HighlightShowResult> HighlightShowAsync(HighlightShowParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<HighlightShowResult>(UixMethods.HighlightShow, request, cancellationToken);

    public Task HighlightClearAsync(string? highlightId = null, CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.HighlightClear, new HighlightClearParams { HighlightId = highlightId }, cancellationToken);

    // ----- actions (SPEC-PHASE4 §5, capability "actions"); errors: ActionsDisabled, ActionDenied, NotActionable, ActionFailed
    // with UixRpcException.ActionError, plus ElementStale, Timeout, AccessDenied, PickerBusy, InvalidParams, SelectorSyntax.

    public Task<ActionResult> ActionClickAsync(ClickParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionClick, request, cancellationToken);

    /// <remarks>The text never appears in a log, an exception or a result (invariant 19).</remarks>
    public Task<ActionResult> ActionTypeAsync(TypeParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionType, request, cancellationToken);

    public Task<ActionResult> ActionSendKeysAsync(SendKeysParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionSendKeys, request, cancellationToken);

    public Task<ActionResult> ActionInvokeAsync(InvokeParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionInvoke, request, cancellationToken);

    public Task<ActionResult> ActionSelectAsync(SelectParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionSelect, request, cancellationToken);

    public Task<ActionResult> ActionFocusAsync(FocusParams request, CancellationToken cancellationToken = default) =>
        InvokeAsync<ActionResult>(UixMethods.ActionFocus, request, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _rpc.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }

    /// <summary>Keeps <c>error.data</c> as a <see cref="System.Text.Json.JsonElement"/> (<see cref="UixRpcException.ErrorData"/>).</summary>
    private sealed class ClientRpc(IJsonRpcMessageHandler handler) : JsonRpc(handler)
    {
        protected override Type? GetErrorDetailsDataType(StreamJsonRpc.Protocol.JsonRpcError error) => typeof(System.Text.Json.JsonElement);
    }

    /// <summary>Receives server-to-client notifications.</summary>
    private sealed class NotificationTarget(UixClient owner)
    {
        [JsonRpcMethod(UixMethods.PickerHover, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerHover(PickerHoverNotification notification) => owner.PickerHover?.Invoke(notification);

        [JsonRpcMethod(UixMethods.PickerPicked, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerPicked(PickerPickedNotification notification) => owner.PickerPicked?.Invoke(notification);

        [JsonRpcMethod(UixMethods.PickerCancelled, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerCancelled(PickerCancelledNotification notification) => owner.PickerCancelled?.Invoke(notification);

        [JsonRpcMethod(UixMethods.PickerPaused, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerPaused(PickerPausedNotification notification) => owner.PickerPaused?.Invoke(notification);

        [JsonRpcMethod(UixMethods.TreeChanged, UseSingleObjectParameterDeserialization = true)]
        public void OnTreeChanged(TreeChangedNotification notification) => owner.TreeChanged?.Invoke(notification);

        [JsonRpcMethod(UixMethods.RecorderStep, UseSingleObjectParameterDeserialization = true)]
        public void OnRecorderStep(RecorderStepNotification notification) => owner.RecorderStep?.Invoke(notification);

        [JsonRpcMethod(UixMethods.RecorderStepUpdated, UseSingleObjectParameterDeserialization = true)]
        public void OnRecorderStepUpdated(RecorderStepUpdatedNotification notification) => owner.RecorderStepUpdated?.Invoke(notification);

        [JsonRpcMethod(UixMethods.RecorderStateChanged, UseSingleObjectParameterDeserialization = true)]
        public void OnRecorderState(RecorderStateNotification notification) => owner.RecorderStateChanged?.Invoke(notification);
    }
}
