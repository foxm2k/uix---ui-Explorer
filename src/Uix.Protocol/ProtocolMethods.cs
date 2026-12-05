using Uix.Protocol.Dtos;

namespace Uix.Protocol;

/// <summary>A request method: the client sends <see cref="ParamsType"/> and gets <see cref="ResultType"/>.</summary>
public sealed record ProtocolMethod(string Name, Type ParamsType, Type ResultType);

/// <summary>A server-to-client notification carrying <see cref="ParamsType"/>.</summary>
public sealed record ProtocolNotification(string Name, Type ParamsType);

/// <summary>
/// Registry of every method and notification with its DTOs (SPEC §6.4). Single source for the schema export
/// (<c>tools/SchemaExport</c>), the generated TypeScript method map and, later, the MCP tool schemas.
/// </summary>
public static class ProtocolMethods
{
    public static IReadOnlyList<ProtocolMethod> Methods { get; } =
    [
        new(UixMethods.SystemHello, typeof(HelloParams), typeof(HelloResult)),
        new(UixMethods.SystemShutdown, typeof(ShutdownParams), typeof(EmptyResult)),
        new(UixMethods.TreeRoots, typeof(TreeRootsParams), typeof(TreeRootsResult)),
        new(UixMethods.TreeChildren, typeof(TreeChildrenParams), typeof(TreeChildrenResult)),
        new(UixMethods.TreeAncestors, typeof(TreeAncestorsParams), typeof(TreeAncestorsResult)),
        new(UixMethods.ElementProperties, typeof(ElementPropertiesParams), typeof(ElementPropertiesResult)),
        new(UixMethods.ElementFromPoint, typeof(ElementFromPointParams), typeof(ElementFromPointResult)),
        new(UixMethods.ElementScreenshot, typeof(ElementScreenshotParams), typeof(ElementScreenshotResult)),
        new(UixMethods.PickerStart, typeof(PickerStartParams), typeof(EmptyResult)),
        new(UixMethods.PickerCancel, typeof(PickerCancelParams), typeof(EmptyResult)),
        new(UixMethods.HighlightShow, typeof(HighlightShowParams), typeof(HighlightShowResult)),
        new(UixMethods.HighlightClear, typeof(HighlightClearParams), typeof(EmptyResult)),
        new(UixMethods.SelectorParse, typeof(SelectorParseParams), typeof(SelectorParseResult)),
        new(UixMethods.SelectorValidate, typeof(SelectorValidateParams), typeof(SelectorValidateResult)),
        new(UixMethods.SelectorGenerate, typeof(SelectorGenerateParams), typeof(SelectorGenerateResult)),
        new(UixMethods.SelectorModel, typeof(SelectorModelParams), typeof(SelectorModelResult)),
        new(UixMethods.SelectorBuild, typeof(SelectorBuildParams), typeof(SelectorBuildResult)),
        new(UixMethods.SelectorAnchor, typeof(SelectorAnchorParams), typeof(SelectorAnchorResult)),
        new(UixMethods.ActionClick, typeof(ClickParams), typeof(ActionResult)),
        new(UixMethods.ActionType, typeof(TypeParams), typeof(ActionResult)),
        new(UixMethods.ActionSendKeys, typeof(SendKeysParams), typeof(ActionResult)),
        new(UixMethods.ActionInvoke, typeof(InvokeParams), typeof(ActionResult)),
        new(UixMethods.ActionSelect, typeof(SelectParams), typeof(ActionResult)),
        new(UixMethods.ActionFocus, typeof(FocusParams), typeof(ActionResult)),
        new(UixMethods.TreeWatch, typeof(TreeWatchParams), typeof(TreeWatchResult)),
        new(UixMethods.TreeUnwatch, typeof(TreeUnwatchParams), typeof(EmptyResult)),
        new(UixMethods.PageSnapshot, typeof(PageSnapshotParams), typeof(PageSnapshotResult)),
        new(UixMethods.PageAnnotatedScreenshot, typeof(AnnotatedScreenshotParams), typeof(AnnotatedScreenshotResult)),
        new(UixMethods.RecorderStart, typeof(RecorderStartParams), typeof(RecorderStartResult)),
        new(UixMethods.RecorderPause, typeof(RecorderPauseParams), typeof(EmptyResult)),
        new(UixMethods.RecorderResume, typeof(RecorderResumeParams), typeof(EmptyResult)),
        new(UixMethods.RecorderStop, typeof(RecorderStopParams), typeof(RecorderStopResult)),
        new(UixMethods.CodeExport, typeof(CodeExportParams), typeof(CodeExportResult)),
    ];

    public static IReadOnlyList<ProtocolNotification> Notifications { get; } =
    [
        new(UixMethods.PickerHover, typeof(PickerHoverNotification)),
        new(UixMethods.PickerPicked, typeof(PickerPickedNotification)),
        new(UixMethods.PickerCancelled, typeof(PickerCancelledNotification)),
        new(UixMethods.PickerPaused, typeof(PickerPausedNotification)),
        new(UixMethods.TreeChanged, typeof(TreeChangedNotification)),
        new(UixMethods.RecorderStep, typeof(RecorderStepNotification)),
        new(UixMethods.RecorderStepUpdated, typeof(RecorderStepUpdatedNotification)),
        new(UixMethods.RecorderStateChanged, typeof(RecorderStateNotification)),
    ];

    /// <summary>
    /// Types that travel only inside <c>error.data</c> or in files, not as params/results, but are still part of the
    /// exported schema (e.g. <see cref="SelectorSyntaxErrorData"/>).
    /// </summary>
    public static IReadOnlyList<Type> ExtraTypes { get; } = [typeof(SelectorSyntaxErrorData), typeof(ActionErrorData)];

    /// <summary>Error codes by name (<see cref="UixErrorCodes"/>), in declaration order.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> ErrorCodes { get; } =
        typeof(UixErrorCodes).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(int))
            .OrderBy(f => f.MetadataToken)
            .Select(f => new KeyValuePair<string, int>(f.Name, (int)f.GetRawConstantValue()!))
            .ToArray();
}
