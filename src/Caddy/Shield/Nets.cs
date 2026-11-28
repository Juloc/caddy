using System.Net;
using System.Net.Sockets;
using Caddy.Protection;

namespace Caddy.Shield;

/// <summary>An inclusive range of addresses of one family (IPv4 numbers are below 2^32). Pure value, no clock, no network.</summary>
public readonly record struct IpRange(bool V6, UInt128 Start, UInt128 End);

/// <summary>
/// Networks as numbers (ARCHITECTURE.md, section 12): strict parsing, merging, the fewest CIDRs for a range, and lookups on sorted ranges.
/// A line is a network only in its canonical text, with no host bits set and not wider than /8 (IPv4) or /16 (IPv6).
/// </summary>
public static class Nets
{
    public const int MinPrefix4 = 8, MinPrefix6 = 16;

    public static UInt128 Number(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes(); UInt128 n = 0;
        foreach (var x in b) n = (n << 8) | x;
        return n;
    }

    public static bool IsV6(IPAddress ip) => !ip.IsIPv4MappedToIPv6 && ip.AddressFamily == AddressFamily.InterNetworkV6;

    public static IPAddress Address(bool v6, UInt128 n)
    {
        var len = v6 ? 16 : 4; var b = new byte[len];
        for (var i = len - 1; i >= 0; i--) { b[i] = (byte)(n & 0xFF); n >>= 8; }
        return new IPAddress(b);
    }

    /// <summary>"203.0.113.0/24" or a bare canonical address. Null for anything else (spaces, zone ids, host bits, too wide a network, a prefix that is not a plain number).</summary>
    public static IpRange? ParseNetwork(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 49) return null;
        var slash = text.IndexOf('/');
        var addr = slash < 0 ? text : text[..slash];
        if (AddressRules.Normalize(addr) is not { } ip) return null;
        var v6 = IsV6(ip); var bits = v6 ? 128 : 32;
        var prefix = bits;
        if (slash >= 0)
        {
            var p = text[(slash + 1)..];
            if (p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit) || p.Length > 1 && p[0] == '0' || !int.TryParse(p, out prefix) || prefix > bits) return null;
        }
        if (prefix < (v6 ? MinPrefix6 : MinPrefix4)) return null;
        var start = Number(ip); var size = prefix == bits ? 1 : (UInt128)1 << (bits - prefix);
        if (prefix < bits && start % size != 0) return null;   // host bits are set
        return new IpRange(v6, start, start + size - 1);
    }

    /// <summary>A network (or one address) of the owner's own lists, as <see cref="AddressRules"/> accepts it: the range it covers.</summary>
    public static IpRange? FromOwnerText(string text)
    {
        if (AddressRules.Canonical(text) is not { } c) return null;
        var slash = c.IndexOf('/');
        if (slash < 0) { var one = Number(IPAddress.Parse(c)); return new IpRange(IsV6(IPAddress.Parse(c)), one, one); }
        var ip = IPAddress.Parse(c[..slash]); var v6 = IsV6(ip); var bits = v6 ? 128 : 32; var prefix = int.Parse(c[(slash + 1)..]);
        var start = Number(ip); var size = prefix == bits ? 1 : (UInt128)1 << (bits - prefix);
        return new IpRange(v6, start, start + size - 1);
    }

    /// <summary>Sorted, overlapping and adjacent ranges joined; IPv4 first. The input is not changed.</summary>
    public static List<IpRange> Merge(IEnumerable<IpRange> ranges)
    {
        var all = ranges.OrderBy(r => r.V6).ThenBy(r => r.Start).ToList();
        var merged = new List<IpRange>();
        foreach (var r in all)
        {
            if (merged.Count > 0 && merged[^1] is var last && last.V6 == r.V6 && (r.Start <= last.End || last.End + 1 == r.Start && last.End != UInt128.MaxValue))
                merged[^1] = last with { End = r.End > last.End ? r.End : last.End };
            else merged.Add(r);
        }
        return merged;
    }

    /// <summary>The fewest CIDRs for one range.</summary>
    public static IEnumerable<string> ToCidrs(IpRange r)
    {
        var bits = r.V6 ? 128 : 32; var s = r.Start; var e = r.End;
        while (true)
        {
            var tz = s == 0 ? bits : Math.Min(bits, (int)UInt128.TrailingZeroCount(s));
            var len = e - s + 1;
            var lg = len == 0 ? 128 : 127 - (int)UInt128.LeadingZeroCount(len);
            var k = Math.Min(Math.Min(tz, lg), bits);
            yield return Address(r.V6, s) + "/" + (bits - k);
            if (k >= 128) yield break;
            var next = s + ((UInt128)1 << k);
            if (next <= s || next > e) yield break;
            s = next;
        }
    }

    /// <summary>Merged, then the fewest CIDRs, IPv4 before IPv6, in order.</summary>
    public static List<string> Aggregate(IEnumerable<IpRange> ranges) => [.. Merge(ranges).SelectMany(ToCidrs)];

    /// <summary>Is the address inside one of these ranges? <paramref name="merged"/> must come from <see cref="Merge"/>.</summary>
    public static bool Contains(IReadOnlyList<IpRange> merged, IPAddress ip)
    {
        var v6 = IsV6(ip); var n = Number(ip);
        return Find(merged, v6, n, n);
    }

    /// <summary>Does the range touch any of these (merged, sorted) ranges?</summary>
    public static bool Intersects(IReadOnlyList<IpRange> merged, IpRange r) => Find(merged, r.V6, r.Start, r.End);

    private static bool Find(IReadOnlyList<IpRange> merged, bool v6, UInt128 start, UInt128 end)
    {
        int lo = 0, hi = merged.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2; var m = merged[mid];
            var cmp = m.V6 != v6 ? (m.V6 ? 1 : -1) : m.End < start ? -1 : m.Start > end ? 1 : 0;
            if (cmp == 0) return true;
            if (cmp < 0) lo = mid + 1; else hi = mid - 1;
        }
        return false;
    }

    /// <summary>The ranges that must never be blocked whatever a list says: this machine's own network (loopback, private, link-local, unique-local, carrier-grade NAT).</summary>
    public static readonly string[] NeverAlways =
    [
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16",
        "::1/128", "fc00::/7", "fe80::/10",
    ];

    /// <summary>A short digest of a list of CIDR strings (the name under which a set of ranges is stored once).</summary>
    public static string Digest(IEnumerable<string> cidrs)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', cidrs)));
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }
}
