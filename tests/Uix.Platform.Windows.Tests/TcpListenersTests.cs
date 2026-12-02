using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Uix.Platform.Windows.Tests;

/// <summary>S15: listening sockets with their process (CDP discovery reads the loopback ports of browser processes).</summary>
public sealed class TcpListenersTests
{
    [Fact]
    public void Ipv4_and_ipv6_rows_are_parsed_with_port_and_process()
    {
        var v4 = new byte[4 + 24];
        BinaryPrimitives.WriteUInt32LittleEndian(v4, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(v4.AsSpan(4), 2); // LISTEN
        IPAddress.Loopback.GetAddressBytes().CopyTo(v4, 8);
        v4[12] = 0x24; // port 9222 in network byte order
        v4[13] = 0x06;
        BinaryPrimitives.WriteUInt32LittleEndian(v4.AsSpan(24), 4711);
        var result = new List<ListeningSocket>();
        TcpListeners.Parse(v4, 2, result);

        var v6 = new byte[4 + 56];
        BinaryPrimitives.WriteUInt32LittleEndian(v6, 1);
        IPAddress.IPv6Loopback.GetAddressBytes().CopyTo(v6, 4);
        v6[24] = 0x23;
        v6[25] = 0x82; // port 9090
        BinaryPrimitives.WriteUInt32LittleEndian(v6.AsSpan(56), 815);
        TcpListeners.Parse(v6, 23, result);

        Assert.Equal([new ListeningSocket(IPAddress.Loopback, 9222, 4711), new ListeningSocket(IPAddress.IPv6Loopback, 9090, 815)], result);
        Assert.All(result, r => Assert.True(r.IsLoopback));
        Assert.False(new ListeningSocket(IPAddress.Any, 1, 1).IsLoopback);
    }

    [Fact]
    public void Own_loopback_listener_is_reported_with_this_process()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var mine = Assert.Single(TcpListeners.All(), l => l.Port == port && l.Address.AddressFamily == AddressFamily.InterNetwork);
            Assert.Equal(Environment.ProcessId, mine.ProcessId);
            Assert.True(mine.IsLoopback);
        }
        finally
        {
            listener.Stop();
        }
    }
}
