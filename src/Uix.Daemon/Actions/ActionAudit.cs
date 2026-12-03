using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Actions;

/// <summary>The resolved target as the audit log records it (name cut to 80 characters).</summary>
public sealed record AuditTarget(string Tech, string Role, string? Name, string? Process, int Pid, Rect? Rect);

/// <summary>
/// One line of <c>actions.log</c> (SPEC-PHASE4 §3.6). <see cref="Text"/> is only ever a redaction marker, or – with
/// <c>audit.logText</c> and a non-sensitive target – the text itself; the service decides that, the writer never sees a secret
/// otherwise.
/// </summary>
public sealed record ActionAuditEntry
{
    public required DateTimeOffset Time { get; init; }

    public required string Client { get; init; }

    public int? ClientPid { get; init; }

    public required string Method { get; init; }

    public required bool DryRun { get; init; }

    public string? Selector { get; init; }

    public string? ElementId { get; init; }

    public AuditTarget? Target { get; init; }

    /// <summary>Requested mode.</summary>
    public string? Mode { get; init; }

    /// <summary>Implementation used or planned, e.g. <c>uia.invoke</c>.</summary>
    public string? MethodUsed { get; init; }

    /// <summary><c>executed</c>, <c>dispatched</c>, <c>denied</c>, <c>notActionable</c>, <c>failed</c>, <c>cancelled</c>, <c>dryRun</c>.</summary>
    public required string Outcome { get; init; }

    public int? ErrorCode { get; init; }

    public string? Reason { get; init; }

    /// <summary><c>dryRun</c>: the policy rule a real run would violate.</summary>
    public string? Policy { get; init; }

    /// <summary><c>&lt;redacted N chars&gt;</c> (or the text with <c>audit.logText</c> for a non-sensitive target).</summary>
    public string? Text { get; init; }

    public bool? Sensitive { get; init; }

    /// <summary><c>sendKeys</c>: canonical chords (named keys only, never secret).</summary>
    public string? Keys { get; init; }

    /// <summary><c>select</c>: <c>itemText</c> or <c>#nth</c>.</summary>
    public string? Item { get; init; }

    public int? WaitedMs { get; init; }

    /// <summary>Hardware keyboard actions: how the target window came to the front (<c>setForeground</c>, <c>click</c>, <c>titleBar</c>).</summary>
    public string? Activation { get; init; }

    public required int DurationMs { get; init; }

    public static string Redacted(string text) => $"<redacted {text.Length.ToString(CultureInfo.InvariantCulture)} chars>";
}

/// <summary>
/// JSON Lines audit of every <c>action.*</c> call (also dry runs and refusals), rotated by size. Failures to write are reported
/// once to the daemon log and never fail the action.
/// </summary>
public sealed class ActionAudit(ActionAuditOptions options, IDaemonLog log) : IDisposable
{
    private static readonly JsonSerializerOptions s_json = new(Protocol.UixJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // A log file, not HTML: "<redacted 12 chars>" stays readable (SPEC-PHASE4 §3.6).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Lock _gate = new();
    private bool _failed;

    public string Path { get; } = options.EffectivePath;

    public void Write(ActionAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var line = JsonSerializer.Serialize(entry, s_json);
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                Rotate();
                File.AppendAllText(Path, line + "\n");
                _failed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!_failed)
                {
                    log.Warn($"action audit: cannot write '{Path}': {ex.Message}");
                    _failed = true;
                }
            }
        }
    }

    public void Dispose()
    {
    }

    private void Rotate()
    {
        var file = new FileInfo(Path);
        if (!file.Exists || file.Length < options.MaxSizeMb * 1024L * 1024L)
        {
            return;
        }

        for (var i = options.Keep - 1; i >= 1; i--)
        {
            var from = $"{Path}.{i.ToString(CultureInfo.InvariantCulture)}";
            if (File.Exists(from))
            {
                File.Move(from, $"{Path}.{(i + 1).ToString(CultureInfo.InvariantCulture)}", overwrite: true);
            }
        }

        File.Move(Path, Path + ".1", overwrite: true);
        var surplus = $"{Path}.{(options.Keep + 1).ToString(CultureInfo.InvariantCulture)}";
        if (File.Exists(surplus))
        {
            File.Delete(surplus);
        }
    }
}
