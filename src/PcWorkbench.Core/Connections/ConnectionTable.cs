using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Connections;

/// <summary>One open TCP connection and the process that owns it.</summary>
public sealed record TcpConnection(int Pid, IPEndPoint Local, IPEndPoint Remote, string State);

/// <summary>Reads Windows' TCP connection table (IPv4 and IPv6) with owning process ids. No administrator rights needed.</summary>
public static class ConnectionTable
{
    private const int AF_INET = 2, AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    public static IReadOnlyList<TcpConnection> Read()
    {
        var list = new List<TcpConnection>();
        list.AddRange(ReadFamily(AF_INET));
        list.AddRange(ReadFamily(AF_INET6));
        return list;
    }

    private static IEnumerable<TcpConnection> ReadFamily(int af)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            size += 4096;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                uint err = GetExtendedTcpTable(buf, ref size, false, af, TCP_TABLE_OWNER_PID_ALL, 0);
                if (err == 122) continue;   // ERROR_INSUFFICIENT_BUFFER: the table grew, try again
                if (err != 0) return [];
                return af == AF_INET ? ParseV4(buf) : ParseV6(buf);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        return [];
    }

    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid (6 x uint32)
    private static List<TcpConnection> ParseV4(IntPtr buf)
    {
        int count = Marshal.ReadInt32(buf);
        var list = new List<TcpConnection>(count);
        IntPtr row = buf + 4;
        for (int i = 0; i < count; i++, row += 24)
        {
            uint state = (uint)Marshal.ReadInt32(row);
            var local = new IPEndPoint(new IPAddress((uint)Marshal.ReadInt32(row + 4)), Port(Marshal.ReadInt32(row + 8)));
            var remote = new IPEndPoint(new IPAddress((uint)Marshal.ReadInt32(row + 12)), Port(Marshal.ReadInt32(row + 16)));
            list.Add(new TcpConnection(Marshal.ReadInt32(row + 20), local, remote, StateName(state)));
        }
        return list;
    }

    // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScope, localPort, remoteAddr[16], remoteScope, remotePort, state, pid
    private static List<TcpConnection> ParseV6(IntPtr buf)
    {
        int count = Marshal.ReadInt32(buf);
        var list = new List<TcpConnection>(count);
        IntPtr row = buf + 4;
        var addr = new byte[16];
        for (int i = 0; i < count; i++, row += 56)
        {
            Marshal.Copy(row, addr, 0, 16);
            var local = new IPEndPoint(new IPAddress(addr), Port(Marshal.ReadInt32(row + 20)));
            Marshal.Copy(row + 24, addr, 0, 16);
            var remote = new IPEndPoint(new IPAddress(addr), Port(Marshal.ReadInt32(row + 44)));
            uint state = (uint)Marshal.ReadInt32(row + 48);
            list.Add(new TcpConnection(Marshal.ReadInt32(row + 52), local, remote, StateName(state)));
        }
        return list;
    }

    /// <summary>Ports are stored in network byte order in the low 16 bits.</summary>
    private static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    private static string StateName(uint s) => s switch
    {
        1 => "Closed", 2 => "Listen", 3 => "SynSent", 4 => "SynReceived", 5 => "Established", 6 => "FinWait1", 7 => "FinWait2",
        8 => "CloseWait", 9 => "Closing", 10 => "LastAck", 11 => "TimeWait", 12 => "DeleteTcb", _ => "Unknown",
    };

    /// <summary>
    /// Addresses that aren't "the internet": this PC, the home network, link-local and multicast. These are grouped as
    /// "Your network" instead of being looked up.
    /// </summary>
    public static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224 || b[0] == 0;
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC;
    }
}
