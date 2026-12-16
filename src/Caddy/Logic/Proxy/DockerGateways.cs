using System.Net;
using System.Net.Sockets;

namespace Caddy.Proxy;

/// <summary>
/// The gateway addresses of the Docker networks this app is attached to (ARCHITECTURE.md, section 13): the first host address of each network the app is directly connected to, and the gateway of the default route.
/// A request that Docker's userland proxy hands over arrives from such an address, so it says nothing about who the client is: it is never "the home network" and never exempt from the country rule.
/// The parsing is pure (text of <c>/proc/net/route</c> and <c>/proc/net/ipv6_route</c> in, canonical addresses out); <see cref="DockerGateways"/> reads the two files once, at start.
/// </summary>
public static class GatewayRoutes
{
    private const int RouteUp = 0x1, RouteGateway = 0x2;

    /// <summary>The gateways in the text of <c>/proc/net/route</c> (columns Iface, Destination, Gateway, Flags, RefCnt, Use, Metric, Mask; addresses in hex, first octet in the lowest byte), sorted and without doubles.</summary>
    public static IReadOnlyList<string> FromIpv4(string? text)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 8 || f[0] == "Iface" || f[0] == "lo") continue;
            if (!TryHex(f[1], out var dest) || !TryHex(f[2], out var gateway) || !TryHex(f[3], out var flags) || !TryHex(f[7], out var mask)) continue;
            if ((flags & RouteUp) == 0) continue;
            if (dest == 0 && mask == 0)
            {
                if ((flags & RouteGateway) != 0 && gateway != 0) Add(found, Octets(gateway));   // the default route: the gateway of the network the app leaves by
                continue;
            }
            if (gateway != 0 || dest == 0) continue;
            // a network the app is connected to: its first host address (the one Docker gives the bridge), when the mask is a prefix and there is room for a host
            var net = ToNumber(Octets(dest)); var m = ToNumber(Octets(mask));
            var host = ~m;
            if (m == 0 || (host & (host + 1)) != 0 || host < 3) continue;
            var first = (net & m) + 1;
            var bytes = new[] { (byte)(first >> 24), (byte)(first >> 16), (byte)(first >> 8), (byte)first };
            Add(found, bytes);
        }
        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>The gateways in the text of <c>/proc/net/ipv6_route</c> (columns destination, its prefix length, source, its prefix length, next hop, metric, refcount, use, flags, interface; all hex), sorted and without doubles.</summary>
    public static IReadOnlyList<string> FromIpv6(string? text)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 10 || f[9] == "lo") continue;
            if (f[0].Length != 32 || f[4].Length != 32 || !TryHex(f[1], out var prefix) || !TryHex(f[8], out var flags)) continue;
            if ((flags & RouteUp) == 0 || !TryBytes(f[0], out var dest) || !TryBytes(f[4], out var hop)) continue;
            var hopZero = hop.All(b => b == 0);
            if (prefix == 0)
            {
                if ((flags & RouteGateway) != 0 && !hopZero && !IsLinkLocal(hop)) Add(found, hop);   // the default route
                continue;
            }
            if (!hopZero || prefix > 126 || dest.All(b => b == 0) || IsLinkLocal(dest) || dest[0] == 0xff) continue;
            // a network the app is connected to: its first host address (the destination is the network address)
            var first = (byte[])dest.Clone();
            for (var i = 15; i >= 0 && ++first[i] == 0; i--) { }
            Add(found, first);
        }
        return [.. found.Order(StringComparer.Ordinal)];
    }

    private static void Add(HashSet<string> set, byte[] bytes)
    {
        var ip = new IPAddress(bytes);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || IsLinkLocal(bytes)) return;
        set.Add(ip.ToString());
    }

    private static bool IsLinkLocal(byte[] b) => b.Length == 4 ? b[0] == 169 && b[1] == 254 : b[0] == 0xfe && (b[1] & 0xc0) == 0x80;

    private static byte[] Octets(uint v) => [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];

    private static uint ToNumber(byte[] b) => (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];

    private static bool TryHex(string s, out uint value) => uint.TryParse(s, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out value);

    private static bool TryBytes(string hex, out byte[] bytes)
    {
        try { bytes = Convert.FromHexString(hex); return bytes.Length == 16; }
        catch (FormatException) { bytes = []; return false; }
    }
}

/// <summary>The gateways of the Docker networks of this app, read once when the app starts (a network joined later is told by the setting <c>proxy.gateways</c>, or is seen after a restart).</summary>
public sealed class DockerGateways
{
    public const string RouteFile = "/proc/net/route", Ipv6RouteFile = "/proc/net/ipv6_route";

    /// <summary>Canonical text, sorted, without doubles; empty when none is known (a machine without these files, or an app that is not on a Docker network).</summary>
    public IReadOnlyList<string> Found { get; }

    /// <summary>Reads the two files of this machine.</summary>
    public DockerGateways() : this(Read(RouteFile), Read(Ipv6RouteFile)) { }

    /// <summary>From the text of the two files (tests); a missing file is null.</summary>
    public DockerGateways(string? ipv4Routes, string? ipv6Routes) => Found = [.. GatewayRoutes.FromIpv4(ipv4Routes).Concat(GatewayRoutes.FromIpv6(ipv6Routes)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The addresses the builder gets: what was found plus the owner's own list (<c>proxy.gateways</c>), canonical, sorted, without doubles; null when there are none, so the document stays as it was.</summary>
    public IReadOnlyList<string>? With(IEnumerable<string>? own)
    {
        var all = Caddy.Protection.AddressRules.CanonicalList(Found.Concat(own ?? [])).Order(StringComparer.Ordinal).ToArray();
        return all.Length == 0 ? null : all;
    }
}

/// <summary>
/// The gateways as they are now (ARCHITECTURE.md, section 13): what the app found at start plus the owner's list (<c>proxy.gateways</c>), read from the setting each time. They are a fact of the machine, not a saved choice, so every apply builds with these and never with the ones a revision stored.
/// </summary>
public sealed class GatewaySource(Base.Web.Settings.SettingsStore store, DockerGateways? found = null)
{
    private readonly DockerGateways _found = found ?? new DockerGateways(null, null);

    /// <summary>Canonical, sorted, without doubles; null when none is known.</summary>
    public async Task<IReadOnlyList<string>?> CurrentAsync(CancellationToken ct) => _found.With(ProxySettingRules.Read(await store.GetInstanceAsync(ct)).Gateways);
}

/// <summary>An entry of the owner's home addresses or of the never-block list that is a gateway address (a single address, or its /32 or /128) never counts: it is left out of the configuration and refused when it is saved. A range that only contains a gateway stays.</summary>
public static class GatewayEntries
{
    /// <summary>The code of the field error (<c>form.error.gateway_home</c>: "This is a Docker network gateway; it can never count as home.").</summary>
    public const string RefusedCode = "gateway_home";

    /// <summary>Do two sets of gateways differ? None known and an empty list are the same.</summary>
    public static bool Differs(IReadOnlyList<string>? built, IReadOnlyList<string>? current) =>
        !(built ?? []).Order(StringComparer.Ordinal).SequenceEqual((current ?? []).Order(StringComparer.Ordinal), StringComparer.Ordinal);

    public static bool IsGateway(string? entry, IReadOnlyList<string>? gateways)
    {
        if (gateways is not { Count: > 0 } || string.IsNullOrWhiteSpace(entry)) return false;
        var text = entry.Trim(); var slash = text.IndexOf('/');
        System.Net.IPAddress? ip;
        if (slash < 0) ip = Caddy.Protection.AddressRules.Normalize(text);
        else
        {
            ip = Caddy.Protection.AddressRules.Normalize(text[..slash]);
            if (ip is null || !int.TryParse(text[(slash + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bits) || bits != (ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128)) return false;
        }
        return ip is not null && gateways.Any(g => Caddy.Protection.AddressRules.Normalize(g) is { } one && one.Equals(ip));
    }

    /// <summary>The entries without the gateways, in their order.</summary>
    public static IReadOnlyList<string> Without(IEnumerable<string> entries, IReadOnlyList<string>? gateways) =>
        gateways is not { Count: > 0 } ? [.. entries] : [.. entries.Where(x => !IsGateway(x, gateways))];
}
