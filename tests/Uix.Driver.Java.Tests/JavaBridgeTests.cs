using System.Collections.Concurrent;
using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Java.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Driver.Java.Tests;

/// <summary>
/// Bridge lifecycle against <see cref="FakeJab"/>: AK-J2 diagnoses (missing DLL, load error, bridge off in the JVM, 32-bit JVM,
/// disabled), the handshake, the busy bridge with a frozen event dispatch thread, and strict reference accounting under
/// concurrent releases (CLAUDE.md invariant 15).
/// </summary>
public sealed class JavaBridgeTests
{
    private static CancellationToken Ct => JavaTestFixture.Ct;

    [Fact]
    public async Task Missing_dll_is_a_diagnosis_and_never_loads_anything()
    {
        using var java = new JavaTestFixture(o => o with { Provider = new FakeJabProvider(null, path: null) });
        Assert.False(java.Driver.Availability.IsReady);
        Assert.Contains("WindowsAccessBridge-64.dll not found", java.Driver.Availability.Reason, StringComparison.Ordinal);
        Assert.Contains("64-bit Java", java.Driver.StatusDetail, StringComparison.Ordinal);
        Assert.False(await java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct));
        Assert.Empty(await java.FindAsync("*"));
        Assert.Null(await java.Driver.FromPointAsync(130, 275, Ct));
        Assert.Empty(await java.Driver.GetEntryRootsAsync(JavaTestFixture.Window, Ct));
        Assert.False(java.Driver.IsStarted);
        Assert.Contains(java.Logs, l => l.Contains("cannot be inspected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Load_error_makes_the_driver_unavailable_with_the_reason()
    {
        var provider = new FakeJabProvider(null, loadError: "export Windows_run missing");
        using var java = new JavaTestFixture(o => o with { Provider = provider });
        Assert.True(java.Driver.Availability.IsReady); // nothing tried yet
        Assert.False(await java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct));
        Assert.Equal(1, provider.Loads);
        Assert.False(java.Driver.Availability.IsReady);
        Assert.Contains("export Windows_run missing", java.Driver.StatusDetail, StringComparison.Ordinal);
        Assert.False(await java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct));
        Assert.Equal(1, provider.Loads); // never retried
    }

    [Fact]
    public async Task Disabled_driver_claims_nothing_and_loads_nothing()
    {
        using var java = new JavaTestFixture(o => o with { Enabled = false });
        Assert.Equal("disabled in config.json (drivers.java.enabled: false)", java.Driver.StatusDetail);
        Assert.False(await java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct));
        Assert.Equal(0, java.Provider.Loads);
    }

    [Fact]
    public async Task Windows_that_are_no_awt_top_level_windows_never_start_the_bridge()
    {
        using var java = new JavaTestFixture(addWindow: false);
        java.Host.AddWindow(0x30, 1, className: "Chrome_WidgetWin_1");
        java.Host.AddWindow(0x31, 1, className: "SunAwtCanvas", topLevel: false);
        Assert.False(await java.Driver.ClaimsAsync(0x30, Ct));
        Assert.False(await java.Driver.ClaimsAsync(0x31, Ct));
        Assert.False(await java.Driver.ClaimsAsync(0x999, Ct));
        Assert.Equal(0, java.Provider.Loads);
        Assert.Contains("starts with the first Java window", java.Driver.StatusDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Java_window_is_claimed_once_the_jvm_answered_the_handshake()
    {
        using var java = new JavaTestFixture();
        java.Jab.HandshakeDelay = TimeSpan.FromMilliseconds(80);
        Assert.True(await java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct));
        Assert.True(java.Driver.IsStarted);
        Assert.Contains("(running)", java.Driver.StatusDetail, StringComparison.Ordinal);
        Assert.Contains(java.Logs, l => l.StartsWith("Java Access Bridge started", StringComparison.Ordinal));
        java.AssertClean();
    }

    /// <summary>Regression (S17): the first search, attach or hit test starts the bridge and must wait for the JVM's hello too.</summary>
    [Theory]
    [InlineData("find")]
    [InlineData("entry")]
    [InlineData("point")]
    public async Task First_use_after_the_start_waits_for_the_handshake(string use)
    {
        using var java = new JavaTestFixture();
        java.Jab.HandshakeDelay = TimeSpan.FromMilliseconds(80);
        var found = use switch
        {
            "find" => (await java.FindAsync("push-button")).Count,
            "entry" => (await java.Driver.GetEntryRootsAsync(JavaTestFixture.Window, Ct)).Count,
            _ => await java.Driver.FromPointAsync(130, 275, Ct) is null ? 0 : 1,
        };
        Assert.True(found > 0, use);
        java.AssertClean();
    }

    [Fact]
    public async Task Awt_window_of_a_jvm_without_the_bridge_gets_the_enable_hint()
    {
        using var java = new JavaTestFixture(addWindow: false);
        java.Host.AddWindow(0x40, 5000);
        var sw = Stopwatch.StartNew();
        Assert.False(await java.Driver.ClaimsAsync(0x40, Ct));
        Assert.True(sw.Elapsed >= java.Options.HandshakeTimeout - TimeSpan.FromMilliseconds(20), "asked again during the handshake");
        var detail = java.Driver.StatusDetail;
        Assert.Contains("java.exe (pid 5000): the Access Bridge is not enabled in this JVM", detail, StringComparison.Ordinal);
        Assert.Contains("-Djavax.accessibility.assistive_technologies=com.sun.java.accessibility.AccessBridge", detail, StringComparison.Ordinal);
        Assert.Contains("jabswitch -enable", detail, StringComparison.Ordinal);
        Assert.Contains("not enabled for all JVMs", detail, StringComparison.Ordinal);
        Assert.Single(java.Logs, l => l.Contains("pid 5000", StringComparison.Ordinal)); // logged once per process
        Assert.False(await java.Driver.ClaimsAsync(0x40, Ct));
        Assert.Single(java.Logs, l => l.Contains("pid 5000", StringComparison.Ordinal));

        java.Host.RemoveWindow(0x40); // window gone: the diagnosis goes too
        Assert.DoesNotContain("pid 5000", java.Driver.StatusDetail, StringComparison.Ordinal);
        java.AssertClean();
    }

    [Fact]
    public async Task Java_selector_on_a_jvm_without_the_bridge_sets_the_diagnosis_too()
    {
        using var java = new JavaTestFixture(addWindow: false);
        java.Host.AddWindow(0x41, 5001);
        Assert.Empty(await java.FindAsync("*"));
        Assert.Contains("(pid 5001): the Access Bridge is not enabled in this JVM", java.Driver.StatusDetail, StringComparison.Ordinal);
        java.AssertClean();
    }

    [Fact]
    public async Task Awt_window_of_a_32_bit_jvm_is_diagnosed_as_unsupported()
    {
        using var java = new JavaTestFixture(addWindow: false);
        java.Host.AddWindow(0x50, 6000);
        java.Host.Set32Bit(6000);
        Assert.False(await java.Driver.ClaimsAsync(0x50, Ct));
        Assert.Contains("java.exe (pid 6000): 32-bit Java is not supported in Phase 3", java.Driver.StatusDetail, StringComparison.Ordinal);
        java.AssertClean();
    }

    [Fact]
    public async Task Enabled_for_all_jvms_is_read_from_the_accessibility_properties_without_writing()
    {
        var file = Path.Combine(Path.GetTempPath(), $"uix-accessibility-{Guid.NewGuid():N}.properties");
        try
        {
            using var java = new JavaTestFixture(o => o with { AccessibilityPropertiesPath = file });
            Assert.Contains("not enabled for all JVMs", java.Driver.StatusDetail, StringComparison.Ordinal);
            File.WriteAllText(file, "#assistive_technologies=com.sun.java.accessibility.AccessBridge\n");
            Assert.False(java.Options.IsEnabledForAllJvms());
            File.WriteAllText(file, "assistive_technologies=com.sun.java.accessibility.AccessBridge\nscreen_magnifier_present=true\n");
            var written = File.GetLastWriteTimeUtc(file);
            Assert.True(java.Options.IsEnabledForAllJvms());
            Assert.DoesNotContain("not enabled for all JVMs", java.Driver.StatusDetail, StringComparison.Ordinal);
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Options_load_drivers_java_enabled()
    {
        var file = Path.Combine(Path.GetTempPath(), $"uix-config-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, "{ \"drivers\": { \"java\": { \"enabled\": false } } }");
            Assert.False(JavaOptions.Load(file).Enabled);
            File.WriteAllText(file, "{ \"drivers\": { \"msaa\": { \"enabled\": false } } }");
            Assert.True(JavaOptions.Load(file).Enabled);
            File.WriteAllText(file, "{ broken");
            var broken = JavaOptions.Load(file);
            Assert.True(broken.Enabled);
            Assert.Single(broken.Warnings);
            Assert.True(JavaOptions.Load(file + ".missing").Enabled);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// SPEC-PHASE3 §8: a call that hangs on a blocked event dispatch thread marks the bridge busy after the call budget; waiting and
    /// new Java calls fail with <c>Timeout</c> at once, and the bridge recovers when the call returns – without leaking references.
    /// </summary>
    [Fact]
    public async Task Frozen_event_dispatch_thread_makes_the_bridge_busy_until_it_answers()
    {
        using var java = new JavaTestFixture();
        var save = (await java.FindAsync("push-button"))[0];
        save.Handle.Retain();
        java.Jab.Freeze();
        try
        {
            var sw = Stopwatch.StartNew();
            var hung = await Assert.ThrowsAsync<TimeoutException>(() => java.Driver.DescribeAsync(save.Handle, Ct));
            Assert.InRange(sw.Elapsed, java.Options.CallBudget - TimeSpan.FromMilliseconds(50), java.Options.CallBudget + TimeSpan.FromSeconds(1));
            Assert.Contains("Java Access Bridge busy:", hung.Message, StringComparison.Ordinal);
            Assert.Contains($"0x{JavaTestFixture.Window:X}", hung.Message, StringComparison.Ordinal);

            sw.Restart();
            var fast = await Assert.ThrowsAsync<TimeoutException>(() => java.Driver.GetChildrenAsync(save.Handle, Ct));
            Assert.True(sw.ElapsedMilliseconds < 100, $"busy bridge answered after {sw.ElapsedMilliseconds} ms");
            Assert.Contains("busy", fast.Message, StringComparison.Ordinal);
            Assert.Contains("busy", java.Driver.StatusDetail, StringComparison.Ordinal);

            // Searches report the busy window as skipped (PartialResult) instead of failing.
            var found = await java.Driver.FindAsync(java.Driver.Root, JavaTestFixture.Segment("*"), Combinator.Descendant, Ct);
            Assert.Empty(found.Candidates);
            Assert.Contains(found.Skipped, s => s.StartsWith("java: Java Access Bridge busy", StringComparison.Ordinal));
            Assert.Equal(1, java.Driver.Diagnostics.BusyEvents);
        }
        finally
        {
            java.Jab.Thaw();
        }

        await Wait.UntilAsync(() => java.Driver.Bridge?.Busy is null, TimeSpan.FromSeconds(5), "bridge recovered");
        Assert.Equal("Speichern", (await java.Driver.DescribeAsync(save.Handle, Ct)).GetAttribute("name"));
        Assert.Contains(java.Logs, l => l.StartsWith("Java Access Bridge responds again", StringComparison.Ordinal));
        save.Handle.Release();
        java.AssertClean();
    }

    [Fact]
    public async Task Cancelled_and_timed_out_jobs_release_their_references()
    {
        using var java = new JavaTestFixture(o => o with { CallBudget = TimeSpan.FromSeconds(10), SearchTimeout = TimeSpan.FromMilliseconds(150) });
        java.Jab.CallDelay = TimeSpan.FromMilliseconds(5); // a search takes longer than its timeout
        var result = await java.Driver.FindAsync(java.Driver.Root, JavaTestFixture.Segment("*"), Combinator.Descendant, Ct);
        Assert.Contains(result.Skipped, s => s.Contains("did not finish within", StringComparison.Ordinal));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            java.Driver.FindAsync(java.Driver.Root, JavaTestFixture.Segment("*"), Combinator.Descendant, cts.Token).AsTask());
        java.Jab.CallDelay = TimeSpan.Zero;
        await Wait.UntilAsync(() => java.Driver.Diagnostics.TransientReferences == 0, TimeSpan.FromSeconds(5), "abandoned jobs ended");
        java.AssertClean();
    }

    /// <summary>
    /// CLAUDE.md invariant 15: searches, hit tests, describes and registry pins/unpins from many threads, with sweeps releasing
    /// objects meanwhile. Every reference is released exactly once, never used after its release, only on the call thread.
    /// </summary>
    [Fact]
    public async Task Concurrent_use_and_release_never_leak_or_use_a_released_reference()
    {
        using var java = new JavaTestFixture(o => o with { ReleaseDelay = TimeSpan.Zero, UnpinnedLifetime = TimeSpan.FromMilliseconds(5), MaintenanceInterval = TimeSpan.FromMilliseconds(2) });
        var handles = new ConcurrentBag<JavaHandle>();
        var stale = 0;
        var workers = Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            var random = new Random(worker);
            for (var round = 0; round < 40; round++)
            {
                try
                {
                    var nodes = round % 3 == 0
                        ? [(await java.Driver.FromPointAsync(130, 275, Ct))!]
                        : await java.FindAsync(round % 2 == 0 ? "push-button" : "*");
                    foreach (var node in nodes.Where(_ => random.Next(3) == 0))
                    {
                        node.Handle.Retain(); // what the registry does when it stores the handle
                        handles.Add(node.Handle);
                    }

                    if (handles.TryTake(out var other))
                    {
                        if (random.Next(2) == 0)
                        {
                            other.Release(); // eviction on another thread while jobs run
                        }
                        else
                        {
                            await java.Driver.DescribeAsync(other, Ct);
                            handles.Add(other);
                        }
                    }
                }
                catch (ElementStaleException)
                {
                    Interlocked.Increment(ref stale); // a handle whose object was released: correct, never a crash
                }
            }
        }, Ct)).ToArray();
        await Task.WhenAll(workers);

        foreach (var handle in handles)
        {
            handle.Release();
        }

        await java.SettleAsync();
        Assert.Equal(0, java.Driver.Objects.Count);
        Assert.True(java.Jab.IssuedReferences > 500, $"only {java.Jab.IssuedReferences} references");
        Assert.True(java.Driver.Diagnostics.Released > 0);
        java.AssertClean();
    }

    [Fact]
    public async Task Dispose_releases_every_reference_including_pinned_ones()
    {
        var java = new JavaTestFixture(o => o with { UnpinnedLifetime = TimeSpan.FromMinutes(5) });
        var all = await java.FindAsync("*");
        foreach (var node in all.Take(3))
        {
            node.Handle.Retain();
        }

        Assert.True(java.Jab.LiveReferences >= all.Count);
        java.AssertClean();
        Assert.True(all.All(n => n.Handle.IsReleased));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => java.Driver.DescribeAsync(all[0].Handle, Ct));
    }

    /// <summary>Review S17 (9): a driver disposed while the bridge starts disposes the bridge once it is up.</summary>
    [Fact]
    public async Task Dispose_during_the_bridge_start_disposes_the_bridge_later()
    {
        var java = new JavaTestFixture();
        java.Jab.RunGate.Reset();
        var claim = java.Driver.ClaimsAsync(JavaTestFixture.Window, Ct);
        await Wait.UntilAsync(() => java.Provider.Loads == 1, TimeSpan.FromSeconds(5), "bridge loading");
        java.Driver.Dispose();
        java.Jab.RunGate.Set();
        try
        {
            await claim; // disposed underneath the claim: either outcome is fine, it must only end
        }
        catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException or TimeoutException)
        {
        }

        await Wait.UntilAsync(() => java.Driver.Bridge?.IsDisposed == true, TimeSpan.FromSeconds(5), "bridge disposed after its start");
        Assert.Equal(0, java.Jab.LiveReferences);
        Assert.Empty(java.Jab.Violations);
    }

    [Fact]
    public async Task Bridge_runs_windows_run_on_its_own_pump_thread_and_calls_on_one_call_thread()
    {
        using var java = new JavaTestFixture();
        await java.FindAsync("*");
        var bridge = java.Driver.Bridge!;
        Assert.Equal(bridge.PumpThreadId, java.Jab.RunThread);
        Assert.Equal(bridge.CallThreadId, Assert.Single(java.Jab.CallThreads));
        Assert.NotEqual(Environment.CurrentManagedThreadId, bridge.CallThreadId);
        java.AssertClean();
    }

    [Theory]
    [InlineData("push button", "push-button")]
    [InlineData("page tab list", "page-tab-list")]
    [InlineData("AWT component", "awt-component")]
    [InlineData("  text ", "text")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    public void Roles_are_canonical_english_names(string? roleEnUs, string expected) => Assert.Equal(expected, JavaVocabulary.RoleName(roleEnUs));

    [Theory]
    [InlineData("java::push-button[name=\"OK\"]", null)]
    [InlineData("java::push-button[vname=\"OK\"]", null)]
    [InlineData("java::pushbutton", "UnknownRole")]
    [InlineData("java::push-button[aid=\"x\"]", "UnknownKey")]
    [InlineData("java::push-button[attr.id=\"x\"]", "UnknownKey")]
    public void Vocabulary_checks_roles_and_keys(string selector, string? code)
    {
        var segment = SelectorParser.Parse(selector).Ast!.Steps[0].Segment;
        var diagnostics = JavaVocabulary.Check(segment).ToArray();
        if (code is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            Assert.Contains(diagnostics, d => d.Code.ToString() == code);
        }
    }
}
