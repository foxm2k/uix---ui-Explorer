using Uix.Protocol.Dtos;

namespace Uix.Daemon.Elements;

internal static class NodeLabels
{
    /// <summary>Overlay label <c>role · name</c> (falls back to aid/class), single line, at most 60 characters of detail.</summary>
    public static string For(NodeSummary node)
    {
        var detail = node.Name ?? node.AutomationId ?? node.ClassName;
        if (string.IsNullOrWhiteSpace(detail))
        {
            return node.Role;
        }

        detail = detail.ReplaceLineEndings(" ");
        return $"{node.Role} · {(detail.Length > 60 ? detail[..57] + "…" : detail)}";
    }
}
