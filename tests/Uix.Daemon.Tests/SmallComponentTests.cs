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
