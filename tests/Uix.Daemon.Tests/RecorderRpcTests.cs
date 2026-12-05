using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Recorder;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary>
/// <c>recorder.*</c> and <c>code.export</c> over the real pipe (SPEC-PHASE5 §6): notifications only to the owner, the owner's
/// disconnect (invariant 4a), AK-R3 (mutual exclusion with picker and executed actions, dryRun allowed) and AK-R2 (a password
/// typed during a recording appears in no response, notification, log, audit or export).
/// </summary>
public sealed class RecorderRpcTests : IAsyncDisposable
{
    private const string Secret = "Sup3rGeheim";

    private readonly FakeRecorderPlatform _recorder = new();
    private readonly ActionHarness _harness;

    public RecorderRpcTests()
    {
        _harness = new ActionHarness(ActionHarness.Allow("fake.exe"), recorder: _recorder);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    private static int Y(int button) => (button * 100) + 50;

    private void Field(int button, string? value, bool sensitive = false) =>
        _harness.Driver.Configure(_harness.Node($"e:{100 + button}"), s =>
        {
            s.Editable = true;
            s.Value = value;
            s.Sensitive = sensitive;
        });

    [Fact]
    public async Task Steps_and_states_go_only_to_the_owner()
    {
        await using var owner = await _harness.ConnectAsync();
        await using var other = await _harness.ConnectAsync();
        var ownerSteps = new List<RecordedStep>();
        var states = new List<RecorderState>();
        var otherEvents = 0;
        owner.RecorderStep += n => { lock (ownerSteps) { ownerSteps.Add(n.Step); } };
        owner.RecorderStateChanged += n => { lock (states) { states.Add(n.State); } };
        other.RecorderStep += _ => Interlocked.Increment(ref otherEvents);
        other.RecorderStateChanged += _ => Interlocked.Increment(ref otherEvents);

        await owner.RecorderStartAsync(cancellationToken: Ct);
        _recorder.Click(40, Y(1));
        await WaitAsync(() => { lock (ownerSteps) { return ownerSteps.Count == 1; } });
        var stopped = await owner.RecorderStopAsync(Ct);

        var step = Assert.Single(stopped.Steps);
        Assert.Equal(RecordedStepKind.Click, step.Kind);
        Assert.NotNull(step.Selector);
        Assert.Equal([RecorderState.Recording, RecorderState.Stopped], states);
        Assert.Equal(0, Volatile.Read(ref otherEvents));
    }

    [Fact]
    public async Task Another_connection_cannot_start_pause_or_stop()
    {
        await using var owner = await _harness.ConnectAsync();
        await using var other = await _harness.ConnectAsync();
        await owner.RecorderStartAsync(cancellationToken: Ct);

        var start = await Assert.ThrowsAsync<UixRpcException>(() => other.RecorderStartAsync(cancellationToken: Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, start.Code);
        var pause = await Assert.ThrowsAsync<UixRpcException>(() => other.RecorderPauseAsync(Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, pause.Code);
        var stop = await Assert.ThrowsAsync<UixRpcException>(() => other.RecorderStopAsync(Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, stop.Code);
        Assert.True(_recorder.HooksInstalled);

        await owner.RecorderPauseAsync(Ct);
        Assert.False(_recorder.HooksInstalled);
        await owner.RecorderResumeAsync(Ct);
        Assert.True(_recorder.HooksInstalled);
    }

    [Fact]
    public async Task The_owners_disconnect_removes_hooks_and_badge_at_once()
    {
        var owner = await _harness.ConnectAsync();
        await owner.RecorderStartAsync(cancellationToken: Ct);
        Assert.True(_recorder.HooksInstalled);
        Assert.False(_recorder.Badge);
        await owner.DisposeAsync();
        await WaitAsync(() => !_recorder.HooksInstalled && _recorder.Badge is null);
        Assert.False(_harness.Server.Exclusion.IsRecording);

        // The next client can record at once.
        await using var next = await _harness.ConnectAsync();
        await next.RecorderStartAsync(cancellationToken: Ct);
    }

    [Fact]
    public async Task AK_R3_recording_picking_and_executed_actions_exclude_each_other()
    {
        await using var owner = await _harness.ConnectAsync();
        await using var other = await _harness.ConnectAsync();
        await owner.RecorderStartAsync(cancellationToken: Ct);

        // Executed actions: PickerBusy (-32005, reason recorderActive in the audit); nothing executed.
        var click = await Assert.ThrowsAsync<UixRpcException>(() => other.ClickAsync("window >> button[aid=\"el1\"]", cancellationToken: Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, click.Code);
        Assert.Empty(_harness.Driver.Executed);
        Assert.Contains(InputExclusion.RecorderActive, _harness.AuditText, StringComparison.Ordinal);

        // dryRun stays allowed.
        var dry = await other.ClickAsync("window >> button[aid=\"el1\"]", options: new ActionOptions { DryRun = true }, cancellationToken: Ct);
        Assert.True(dry.DryRun);
        Assert.False(dry.Executed);

        // Picking: PickerBusy.
        var pick = await Assert.ThrowsAsync<UixRpcException>(() => other.InvokeAsync<EmptyResult>(UixMethods.PickerStart, new PickerStartParams(), Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, pick.Code);
        Assert.Equal(0, _harness.Picker.StartCount);

        await owner.RecorderStopAsync(Ct);

        // And the other way round: a running pick refuses a recording.
        await other.InvokeAsync<EmptyResult>(UixMethods.PickerStart, new PickerStartParams(), Ct);
        var start = await Assert.ThrowsAsync<UixRpcException>(() => owner.RecorderStartAsync(cancellationToken: Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, start.Code);
        Assert.Equal(1, _recorder.StartCount); // only the first recording installed hooks
        await other.InvokeAsync<EmptyResult>(UixMethods.PickerCancel, new PickerCancelParams(), Ct);

        // After the recording, actions run again.
        var executed = await other.ClickAsync("window >> button[aid=\"el1\"]", cancellationToken: Ct);
        Assert.True(executed.Executed);
    }

    [Fact]
    public async Task An_action_in_progress_refuses_a_recording()
    {
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        _harness.Driver.BeforeExecute = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
        };
        await using var actor = await _harness.ConnectAsync();
        await using var owner = await _harness.ConnectAsync();
        var running = actor.ClickAsync("window >> button[aid=\"el1\"]", cancellationToken: Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var refused = await Assert.ThrowsAsync<UixRpcException>(() => owner.RecorderStartAsync(cancellationToken: Ct));
        Assert.Equal(UixErrorCodes.PickerBusy, refused.Code);
        Assert.Equal(0, _recorder.StartCount);

        release.SetResult();
        Assert.True((await running).Executed);
        await owner.RecorderStartAsync(cancellationToken: Ct);
        Assert.True(_recorder.HooksInstalled);
    }

    [Fact]
    public async Task Code_export_turns_steps_into_code_and_validates_its_input()
    {
        await using var client = await _harness.ConnectAsync();
        RecordedStep[] steps =
        [
            new() { Id = 1, Kind = RecordedStepKind.Click, Selector = """window[name="A"] >> button[name="OK"]""", Warnings = [] },
            new() { Id = 2, Kind = RecordedStepKind.Type, Selector = """window[name="A"] >> edit[aid="pw"]""", Redacted = true, RedactedReason = "sensitive", Warnings = [] },
        ];
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            var result = await client.CodeExportAsync(new CodeExportParams { Steps = steps, Language = language, TimeoutMs = 2000 }, Ct);
            Assert.Contains("OK", result.Code, StringComparison.Ordinal);
            Assert.Contains("UIX_SECRET_1", result.Code, StringComparison.Ordinal);
        }

        var tooMany = Enumerable.Range(1, ProtocolLimits.MaxRecordedSteps + 1)
            .Select(i => new RecordedStep { Id = i, Kind = RecordedStepKind.Click, Selector = "window", Warnings = [] }).ToArray();
        var e = await Assert.ThrowsAsync<UixRpcException>(() => client.CodeExportAsync(new CodeExportParams { Steps = tooMany, Language = CodeLanguage.Python }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, e.Code);
        e = await Assert.ThrowsAsync<UixRpcException>(() => client.CodeExportAsync(new CodeExportParams { Steps = steps, Language = CodeLanguage.Cli, TimeoutMs = -1 }, Ct));
        Assert.Equal(UixErrorCodes.InvalidParams, e.Code);
        var raw = await _harness.RawAsync(UixMethods.CodeExport, """{"steps":[],"language":"cobol"}""");
        Assert.Contains("\"error\"", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_R2_a_password_typed_during_a_recording_appears_nowhere()
    {
        _harness.Platform.SetApp("fake.exe");
        Field(1, value: Secret, sensitive: true);
        Field(2, value: "");
        await using var raw = new NamedPipeClientStream(".", _harness.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        using var reader = new StreamReader(raw, Encoding.UTF8, leaveOpen: true);
        var lines = new StringBuilder();
        var stopId = 3;
        var reading = Task.Run(async () =>
        {
            while (await reader.ReadLineAsync(Ct) is { } line)
            {
                lock (lines)
                {
                    lines.AppendLine(line);
                }

                if (line.StartsWith($"{{\"jsonrpc\":\"2.0\",\"id\":{stopId},", StringComparison.Ordinal))
                {
                    return;
                }
            }
        }, Ct);

        await SendAsync(raw, 1, UixMethods.SystemHello, """{"client":"ak-r2","protocolVersion":1}""");
        await SendAsync(raw, 2, UixMethods.RecorderStart, "{}");
        await WaitAsync(() => _recorder.HooksInstalled);
        _recorder.Click(40, Y(1));
        _recorder.Type(Secret);      // the password field: counted only
        _recorder.Click(40, Y(2));
        _recorder.Type("Sup3r");     // a part of the secret in a normal field is fine, but the full secret must never appear
        _harness.Driver.Configure(_harness.Node("e:102"), s => s.Value = "Sup3r");
        _recorder.Key(0x0D);
        await WaitAsync(() => { lock (lines) { return lines.ToString().Contains("\"keys\":\"Enter\"", StringComparison.Ordinal); } });
        await SendAsync(raw, stopId, UixMethods.RecorderStop, "{}");
        await reading.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        string wire;
        lock (lines)
        {
            wire = lines.ToString();
        }

        var stopLine = wire.Split('\n').Single(l => l.StartsWith($"{{\"jsonrpc\":\"2.0\",\"id\":{stopId},", StringComparison.Ordinal));
        var steps = JsonDocument.Parse(stopLine).RootElement.GetProperty("result").GetProperty("steps").Deserialize<RecordedStep[]>(UixJson.Options)!;
        Assert.Contains(steps, s => s is { Kind: RecordedStepKind.Type, Redacted: true });
        Assert.Contains(steps, s => s is { Kind: RecordedStepKind.Type, Text: "Sup3r" });

        var export = "";
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            export += await _harness.RawAsync(UixMethods.CodeExport, JsonSerializer.Serialize(new CodeExportParams { Steps = steps, Language = language }, UixJson.Options));
        }

        var everything = wire + export + _harness.DaemonLog + _harness.AuditText;
        Assert.DoesNotContain(Secret, everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Geheim", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sup3r", _harness.DaemonLog, StringComparison.Ordinal);
        Assert.Equal(0, _recorder.Translations);
    }

    private static async Task SendAsync(Stream pipe, int id, string method, string paramsJson)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{paramsJson}}}""" + "\n"), Ct);
        await pipe.FlushAsync(Ct);
    }

    private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("condition not met");
            }

            await Task.Delay(10, Ct);
        }
    }
}
