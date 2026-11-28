namespace Uix.Protocol;

/// <summary>Server-side limits that clients can rely on (SPEC §6.4).</summary>
public static class ProtocolLimits
{
    /// <summary>Default <c>limit</c> of <c>tree.children</c>.</summary>
    public const int DefaultChildrenLimit = 1000;

    /// <summary>Largest accepted <c>limit</c> of <c>tree.children</c>.</summary>
    public const int MaxChildrenLimit = 5000;
}
