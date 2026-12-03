namespace Uix.Protocol;

/// <summary>JSON-RPC error codes used by Uix (SPEC §6.4).</summary>
public static class UixErrorCodes
{
    public const int InvalidParams = -32602;
    public const int SelectorSyntax = -32001;
    public const int ElementStale = -32002;
    public const int Timeout = -32003;
    public const int AccessDenied = -32004;
    public const int PickerBusy = -32005;
    public const int NotFound = -32006;
    public const int UnsupportedTech = -32007;

    /// <summary><c>element.screenshot</c>: nothing visible to capture (offscreen, no rectangle, outside the screens, capture failed).</summary>
    public const int NotCapturable = -32008;

    /// <summary><c>action.*</c> on a daemon started without <c>--allow-actions</c> (SPEC-PHASE4 §4.4); <c>dryRun</c> still works.</summary>
    public const int ActionsDisabled = -32009;

    /// <summary>The policy forbids this action (<c>data.reason</c>: <c>notAllowlisted</c>, <c>protectedProcess</c>, …).</summary>
    public const int ActionDenied = -32010;

    /// <summary>The target did not become actionable (<c>data.reason</c>: <c>notFound</c>, <c>ambiguous</c>, <c>notVisible</c>, …).</summary>
    public const int NotActionable = -32011;

    /// <summary>The action started but could not be completed (<c>data.reason</c>: <c>foregroundDenied</c>, <c>userInput</c>, …).</summary>
    public const int ActionFailed = -32012;
}
