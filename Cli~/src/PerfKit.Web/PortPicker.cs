using System.Net;
using System.Net.Sockets;

namespace PerfKit.Web;

public static class PortPicker
{
    /// <summary>First port in [start, start+count) that is free on both IPv4 and IPv6 loopback (IPv6 skipped if the OS has none).</summary>
    public static int FirstFree(int start, int count)
    {
        var ipv6 = Socket.OSSupportsIPv6;
        for (int p = start; p < start + count && p <= 65535; p++)
        {
            if (IsFree(IPAddress.Loopback, p) && (!ipv6 || IsFree(IPAddress.IPv6Loopback, p)))
                return p;
        }
        throw new InvalidOperationException($"Không còn cổng trống trong khoảng {start}–{start + count - 1}");
    }

    private static bool IsFree(IPAddress address, int port)
    {
        try
        {
            var l = new TcpListener(address, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }
}
