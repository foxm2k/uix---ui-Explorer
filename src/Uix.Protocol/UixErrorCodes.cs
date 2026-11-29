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
}
