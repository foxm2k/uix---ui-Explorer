namespace Uix.Protocol;

/// <summary>JSON-RPC method and notification names (SPEC §6.4).</summary>
public static class UixMethods
{
    public const string SystemHello = "system.hello";
    public const string SystemShutdown = "system.shutdown";

    public const string TreeRoots = "tree.roots";
    public const string TreeChildren = "tree.children";
    public const string TreeAncestors = "tree.ancestors";
    public const string TreeWatch = "tree.watch";
    public const string TreeUnwatch = "tree.unwatch";

    public const string ElementProperties = "element.properties";
    public const string ElementFromPoint = "element.fromPoint";
    public const string ElementScreenshot = "element.screenshot";

    public const string PageSnapshot = "page.snapshot";
    public const string PageAnnotatedScreenshot = "page.annotatedScreenshot";

    public const string PickerStart = "picker.start";
    public const string PickerCancel = "picker.cancel";

    public const string HighlightShow = "highlight.show";
    public const string HighlightClear = "highlight.clear";

    public const string SelectorParse = "selector.parse";
    public const string SelectorValidate = "selector.validate";
    public const string SelectorGenerate = "selector.generate";
    public const string SelectorModel = "selector.model";
    public const string SelectorBuild = "selector.build";
    public const string SelectorAnchor = "selector.anchor";

    public const string ActionClick = "action.click";
    public const string ActionType = "action.type";
    public const string ActionSendKeys = "action.sendKeys";
    public const string ActionInvoke = "action.invoke";
    public const string ActionSelect = "action.select";
    public const string ActionFocus = "action.focus";

    public const string RecorderStart = "recorder.start";
    public const string RecorderPause = "recorder.pause";
    public const string RecorderResume = "recorder.resume";
    public const string RecorderStop = "recorder.stop";
    public const string CodeExport = "code.export";

    // Notifications (server -> client)
    public const string PickerHover = "picker.hover";
    public const string PickerPicked = "picker.picked";
    public const string PickerCancelled = "picker.cancelled";
    public const string PickerPaused = "picker.paused";
    public const string TreeChanged = "tree.changed";
    public const string RecorderStep = "recorder.step";
    public const string RecorderStepUpdated = "recorder.stepUpdated";
    public const string RecorderStateChanged = "recorder.state";
}
