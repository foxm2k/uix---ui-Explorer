using Uix.Protocol.Dtos;

namespace Uix.Daemon.Elements;

internal static class NodeLabels
{
    /// <summary>Overlay label <c>role · name</c> (falls back to aid/class; other techs first: <c>java · button · OK</c>), single line, at most 60 characters of detail.</summary>
    public static string For(NodeSummary node)
    {
        // Elements of other drivers name their tech first (SPEC-PHASE3 §3.5): "java · button · OK".
        var role = string.Equals(node.Tech, "uia", StringComparison.OrdinalIgnoreCase) ? node.Role : $"{node.Tech} · {node.Role}";
        var detail = node.Name ?? node.AutomationId ?? node.ClassName;
        if (string.IsNullOrWhiteSpace(detail))
        {
            return role;
        }

        detail = detail.ReplaceLineEndings(" ");
        return $"{role} · {(detail.Length > 60 ? detail[..57] + "…" : detail)}";
    }
}
