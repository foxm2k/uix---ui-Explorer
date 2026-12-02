using System.Text.Json;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

public class ElementRegistryTests
{
    [Fact]
    public void Same_identity_gets_the_same_id()
    {
        var registry = new ElementRegistry();
        var a = registry.Register("uia:1.2", new object());
        var b = registry.Register("uia:1.2", new object());
        var c = registry.Register("uia:9", new object());
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.StartsWith("e:", a);
    }

    [Fact]
    public void Least_recently_used_entries_are_evicted()
    {
        var registry = new ElementRegistry(capacity: 2);
        var first = registry.Register("a", 1);
        var second = registry.Register("b", 2);
        Assert.True(registry.TryGet(first, out _)); // touch "a"
        registry.Register("c", 3);

        Assert.True(registry.TryGet(first, out var element));
        Assert.Equal(1, element);
        Assert.False(registry.TryGet(second, out _));
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void Capacity_is_a_hard_limit()
    {
        var registry = new ElementRegistry(capacity: 3);
        var ids = Enumerable.Range(0, 100).Select(i => registry.Register($"k{i}", i)).ToArray();

        Assert.Equal(3, registry.Count);
        Assert.Equal(97, registry.Evicted);
        Assert.All(ids[..97], id => Assert.False(registry.TryGet(id, out _)));
        Assert.All(ids[97..], id => Assert.True(registry.TryGet(id, out _)));
    }

    [Fact]
    public void Ids_are_never_reused_after_eviction_or_removal()
    {
        var registry = new ElementRegistry(capacity: 1);
        var first = registry.Register("a", 1);
        Assert.True(registry.Remove(first));
        Assert.False(registry.Remove(first));
        var again = registry.Register("a", 1);   // same identity, but the old id is gone for good
        Assert.NotEqual(first, again);
        var other = registry.Register("b", 2);    // evicts "a"
        Assert.False(registry.TryGet(again, out _));
        Assert.NotEqual(again, other);
    }

    [Fact]
    public void Re_registering_refreshes_the_native_reference()
    {
        var registry = new ElementRegistry();
        var id = registry.Register("a", "old");
        Assert.Equal(id, registry.Register("a", "new"));
        Assert.True(registry.TryGet(id, out var element));
        Assert.Equal("new", element);
    }

    [Fact]
    public void Re_registering_an_equal_handle_keeps_the_stored_one_and_releases_nothing()
    {
        // Regression (S16): an MSAA handle binds its COM reference lazily; replacing it by an equal, unbound handle dropped the
        // binding without a release.
        var registry = new ElementRegistry();
        var stored = new CountingHandle("x");
        var id = registry.Register("msaa:x", stored);
        var equal = new CountingHandle("x");
        Assert.Equal(id, registry.Register("msaa:x", equal));
        Assert.True(registry.TryGet(id, out var element));
        Assert.Same(stored, element);
        Assert.Equal(0, stored.Releases);
        Assert.Equal(0, equal.Releases);

        var different = new CountingHandle("y");
        registry.Register("msaa:x", different);
        Assert.Equal(1, stored.Releases);
        Assert.True(registry.TryGet(id, out element));
        Assert.Same(different, element);
    }

    private sealed class CountingHandle(string key) : Elements.IReleasableHandle
    {
        public int Releases { get; private set; }

        public void Release() => Releases++;

        public override bool Equals(object? obj) => obj is CountingHandle other && other.Key == Key;

        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);

        private string Key { get; } = key;
    }

    [Fact]
    public void Concurrent_registration_respects_the_capacity()
    {
        var registry = new ElementRegistry(capacity: 50);
        Parallel.For(0, 10_000, i =>
        {
            var id = registry.Register($"k{i % 500}", i);
            registry.TryGet(id, out _);
        });
        Assert.True(registry.Count <= 50);
    }

    [Theory]
    [InlineData("e:1", true)]
    [InlineData("e:123456789", true)]
    [InlineData("e:0", false)]
    [InlineData("e:-1", false)]
    [InlineData("e:+1", false)]
    [InlineData("e: 1", false)]
    [InlineData("e:", false)]
    [InlineData("E:1", false)]
    [InlineData("1", false)]
    [InlineData(null, false)]
    public void Element_id_format_is_validated(string? id, bool expected) =>
        Assert.Equal(expected, ElementRegistry.IsWellFormed(id));
}

public sealed class DiscoveryFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uix-tests", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "daemon.json");

    [Fact]
    public void Written_file_describes_this_daemon_and_is_removed_again()
    {
        DaemonHost.WriteDiscoveryFile(FilePath, "uix.v1.test", NullLog.Instance);

        var info = JsonSerializer.Deserialize<DiscoveryInfo>(File.ReadAllText(FilePath), UixJson.Options)!;
        Assert.Equal("uix.v1.test", info.Pipe);
        Assert.Equal(Environment.ProcessId, info.Pid);
        Assert.Equal(ProtocolInfo.Version, info.ProtocolVersion);

        DaemonHost.DeleteDiscoveryFile(FilePath, NullLog.Instance);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void File_of_another_daemon_is_left_alone()
    {
        Directory.CreateDirectory(_dir);
        var foreign = new DiscoveryInfo
        {
            Pipe = "p",
            Pid = Environment.ProcessId + 1,
            ProtocolVersion = 1,
            ServerVersion = "x",
            StartedAt = DateTimeOffset.Now,
        };
        File.WriteAllText(FilePath, JsonSerializer.Serialize(foreign, UixJson.Options));

        DaemonHost.DeleteDiscoveryFile(FilePath, NullLog.Instance);
        Assert.True(File.Exists(FilePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
