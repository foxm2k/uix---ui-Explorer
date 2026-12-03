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
    /// <summary>Drivers that are ready (the host <c>uia</c> always).</summary>
    public required IReadOnlyList<string> Drivers { get; init; }
    public required IReadOnlyList<string> Capabilities { get; init; }

    /// <summary>All configured drivers with their state (SPEC-PHASE3 §2, capability <c>multitech</c>); absent from older daemons.</summary>
    public IReadOnlyList<DriverStatus>? DriverStatus { get; init; }

    /// <summary>The action policy (SPEC-PHASE4 §3.2, capability <c>actions</c>); absent from older daemons.</summary>
    public ActionPolicyInfo? ActionPolicy { get; init; }
}

/// <summary>State of one configured driver.</summary>
public sealed record DriverStatus
{
    public required string Tech { get; init; }

    public required DriverState State { get; init; }

    /// <summary>Why it is not ready, with a hint (e.g. how to enable the Java Access Bridge); absent when ready.</summary>
    public string? Detail { get; init; }
}

public enum DriverState
{
    Ready,

    /// <summary>A prerequisite is missing (e.g. no CDP endpoint, no Java Access Bridge); the daemon runs without it.</summary>
    Unavailable,

    /// <summary>Switched off by configuration.</summary>
    Disabled,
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
