namespace Uix.Protocol.Dtos;

public sealed record HelloParams
{
    public required string Client { get; init; }
    public required int ProtocolVersion { get; init; }
}

public sealed record HelloResult
{
    public required string ServerVersion { get; init; }
    public required int ProtocolVersion { get; init; }
    public required IReadOnlyList<string> Drivers { get; init; }
    public required IReadOnlyList<string> Capabilities { get; init; }
}

public sealed record ShutdownParams;

/// <summary>Content of the discovery file (<see cref="ProtocolInfo.DefaultDiscoveryFilePath"/>).</summary>
public sealed record DiscoveryInfo
{
    /// <summary>Pipe name without the <c>\\.\pipe\</c> prefix.</summary>
    public required string Pipe { get; init; }
    public required int Pid { get; init; }
    public required int ProtocolVersion { get; init; }
    public required string ServerVersion { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
}
