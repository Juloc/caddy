using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Base.Web.Settings;

namespace Caddy.Protection;

/// <summary>Addresses and networks as the owner writes them: "203.0.113.5", "2001:db8::1", "198.51.100.0/24".</summary>
public static class AddressRules
{
    public static IPAddress? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 45 || text.Contains('%') || !IPAddress.TryParse(text.Trim(), out var ip)) return null;   // a zone id is no address here
        // only an address in its own canonical text: no leading zeros (read as octal elsewhere), no odd spelling; the IPv4-mapped form is the IPv4 address
        if (ip.ToString() != text.Trim()) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip;
    }

    /// <summary>The canonical text of an address or network as it is stored and written to the guard: IPv4-mapped forms as IPv4, a network masked to its network address ("198.51.100.77/24" is "198.51.100.0/24").</summary>
    public static string? Canonical(string? s)
    {
        if (!IsAddressOrNetwork(s)) return null;
        if (!s!.Contains('/')) return Normalize(s)!.ToString();
        var parts = s.Split('/'); var ip = Normalize(parts[0])!; var bits = int.Parse(parts[1]);
        var b = ip.GetAddressBytes();
        for (var i = 0; i < b.Length; i++) { var keep = Math.Clamp(bits - i * 8, 0, 8); b[i] &= (byte)(keep == 0 ? 0 : 0xFF << (8 - keep)); }
        return new IPAddress(b) + "/" + bits;
    }

    public static IReadOnlyList<string> CanonicalList(IEnumerable<string>? list) => [.. (list ?? []).Select(Canonical).Where(x => x is not null).Select(x => x!).Distinct()];

    public static bool IsAddressOrNetwork(string? s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 60) return false;
        if (!s.Contains('/')) return Normalize(s) is not null;
        var parts = s.Split('/');
        // a network of the owner's own or of a front proxy is never wider than a /8 (IPv4) or a /32 (IPv6): a wide one would take the whole protection with it
        return parts.Length == 2 && Normalize(parts[0]) is { } ip && int.TryParse(parts[1], out var bits) && bits >= (ip.AddressFamily == AddressFamily.InterNetwork ? 8 : 32) && bits <= (ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
    }

    public static bool InNetworks(IPAddress ip, IEnumerable<string> list)
    {
        foreach (var item in list)
        {
            if (!item.Contains('/')) { if (Normalize(item) is { } one && one.Equals(ip)) return true; continue; }
            var parts = item.Split('/');
            if (parts.Length == 2 && Normalize(parts[0]) is { } net && int.TryParse(parts[1], out var bits) && net.AddressFamily == ip.AddressFamily && new IPNetwork(net, bits).Contains(ip)) return true;
        }
        return false;
    }

    /// <summary>The key an address is compared by where one person may come from many addresses: IPv4 as it is, IPv6 as its /64 ("2001:db8:0:1::/64").</summary>
    public static string PrefixKey(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork) return ip.ToString();
        var b = ip.GetAddressBytes(); Array.Clear(b, 8, 8);
        return new IPAddress(b).ToString() + "/64";
    }

    /// <summary>The key of an address as the table or the guard's file writes it ("2001:db8::5", "2001:db8::5/128" or "2001:db8:0:0::/64" all become the /64 key; IPv4 stays as it is). Text that is no address is returned as it is.</summary>
    public static string KeyOfText(string text)
    {
        var host = text.Contains('/') ? text[..text.IndexOf('/')] : text;
        return IPAddress.TryParse(host, out var ip) ? PrefixKey(ip) : text;
    }

    /// <summary>An address that can be blocked: not unspecified, not multicast, not the IPv4 broadcast.</summary>
    public static bool IsBlockable(IPAddress ip) =>
        !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.Equals(IPAddress.Broadcast) && !ip.IsIPv6Multicast && !(ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] >= 224);
}
