using System.Net;
using System.Net.Sockets;

namespace Caddy.Dns;

/// <summary>
/// The one way the DNS part of the app opens a connection to somewhere an administrator named (the provider, the address services): no system proxy, no redirects,
/// and outside the development setup no connection to this machine or to a private, link-local or unique-local network (the address is checked where it is connected to,
/// so a name that resolves to one is refused as well). Review of milestone 3, points 8 and 9.
/// </summary>
public static class Outbound
{
    public static bool Allowed(IPAddress a, bool development)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.IsIPv6Multicast) return false;
        if (development) return true;
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) return false;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (b.Take(12).All(x => x == 0)) return false;                                                        // ::/96 (IPv4-compatible, deprecated)
            if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0)) return false;   // 64:ff9b::/96 NAT64 (reaches IPv4 hosts)
            return (b[0] & 0xFE) != 0xFC;                                                                         // fc00::/7 unique local
        }
        return !(b[0] == 192 && b[1] == 0 && b[2] == 0 || b[0] == 198 && (b[1] & 0xFE) == 18 || b[0] == 0 || b[0] == 10 || b[0] >= 224 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    public static SocketsHttpHandler Handler(bool development) => new()
    {
        AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = (await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(a => Allowed(a, development)).ToArray();
            if (addresses.Length == 0) throw new HttpRequestException("That address is not allowed.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    };

    public static HttpClient Client(bool development, TimeSpan timeout, int maxAnswer) => new(Handler(development), disposeHandler: true) { Timeout = timeout, MaxResponseContentBufferSize = maxAnswer };
}
