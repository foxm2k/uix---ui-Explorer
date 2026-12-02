using System.Buffers.Binary;
using System.Net;
using Windows.Win32;
using Windows.Win32.NetworkManagement.IpHelper;

namespace Uix.Platform.Windows;

/// <param name="Address">Local address the socket listens on.</param>
/// <param name="Port">Local port.</param>
/// <param name="ProcessId">Owning process.</param>
public readonly record struct ListeningSocket(IPAddress Address, int Port, int ProcessId)
{
    /// <summary>Bound to a loopback address only (127.0.0.0/8 or ::1), i.e. not reachable from the network.</summary>
    public bool IsLoopback => IPAddress.IsLoopback(Address);
}

/// <summary>Listening TCP sockets with their owning process (<c>GetExtendedTcpTable</c>, IPv4 and IPv6).</summary>
public static class TcpListeners
{
    private const uint AfInet = 2;
    private const uint AfInet6 = 23;

    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, owningPid (6 × DWORD).
    private const int Row4Size = 24;

    // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScopeId, localPort, remoteAddr[16], remoteScopeId, remotePort, state, owningPid.
    private const int Row6Size = 56;

    /// <summary>All listening sockets; empty if the table cannot be read.</summary>
    public static IReadOnlyList<ListeningSocket> All()
    {
        var result = new List<ListeningSocket>();
        Read(AfInet, result);
        Read(AfInet6, result);
        return result;
    }

    private static void Read(uint family, List<ListeningSocket> result)
    {
        uint size = 0;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = new byte[Math.Max(size, 4)];
            size = (uint)buffer.Length;
            var error = PInvoke.GetExtendedTcpTable(buffer, ref size, false, family, TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_LISTENER, 0);

            if (error == 122) // ERROR_INSUFFICIENT_BUFFER: the table grew, retry with the new size
            {
                continue;
            }

            if (error != 0)
            {
                return;
            }

            Parse(buffer, family, result);
            return;
        }
    }

    internal static void Parse(ReadOnlySpan<byte> table, uint family, List<ListeningSocket> result)
    {
        if (table.Length < 4)
        {
            return;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        var rowSize = family == AfInet ? Row4Size : Row6Size;
        for (var i = 0; i < count && 4 + ((i + 1) * rowSize) <= table.Length; i++)
        {
            var row = table.Slice(4 + (i * rowSize), rowSize);
            if (family == AfInet)
            {
                var address = new IPAddress(row.Slice(4, 4));
                result.Add(new ListeningSocket(address, Port(row.Slice(8, 4)), (int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(20, 4))));
            }
            else
            {
                var address = new IPAddress(row[..16], BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(16, 4)));
                result.Add(new ListeningSocket(address, Port(row.Slice(20, 4)), (int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(52, 4))));
            }
        }
    }

    /// <summary>The port is stored in network byte order in the low 16 bits of a DWORD.</summary>
    private static int Port(ReadOnlySpan<byte> dword) => (dword[0] << 8) | dword[1];
}
