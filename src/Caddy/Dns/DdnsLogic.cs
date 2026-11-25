using System.Net;
using System.Net.Sockets;

namespace Caddy.Dns;

public enum DdnsStep { Nothing, Write, Wait, Uncertain, Flapping }

/// <summary>What a run found out about a job and what it must do: nothing, write the address now, wait for the second sight, be uncertain, or stop for flapping.</summary>
public sealed record DdnsDecision(DdnsStep Step, string? Address, string? SeenValue, DateTimeOffset? SeenAt, string? Detail);

/// <summary>
/// The pure rules of a DDNS job (ARCHITECTURE.md, section 9): which address is plausible, what two services must agree on, when a new address is written
/// (seen twice, at least 60 seconds apart), when a job is flapping, and how long to wait after an error. No clock, no network.
/// </summary>
public static class DdnsLogic
{
    public const int FlapLimitPerHour = 6, SeenTwiceSeconds = 60, MaxBackoffMinutes = 60;

    /// <summary>A global unicast address of the right family: not private, loopback, link-local, CGNAT, documentation, multicast, unspecified (IPv6: not ULA either).</summary>
    public static bool IsPlausible(string? text, bool v6, bool allowDocumentation = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 45 || text.Contains('%') || text != text.Trim() || !IPAddress.TryParse(text, out var ip) || ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0) return false;   // no zone id
        if (v6)
        {
            if (ip.AddressFamily != AddressFamily.InterNetworkV6 || ip.IsIPv4MappedToIPv6) return false;
            var b = ip.GetAddressBytes();
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return false;
            if ((b[0] & 0xFE) == 0xFC) return false;                                            // fc00::/7 unique local
            if (b[0] == 0x20 && b[1] == 0x02) return false;                                     // 2002::/16 6to4
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0) return false;           // 2001::/32 Teredo
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0x02 && b[4] == 0 && b[5] == 0) return false;   // 2001:2::/48 benchmarking
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && (b[3] & 0xF0) is 0x10 or 0x20) return false;            // 2001:10::/28 and 2001:20::/28
            if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0) return false;               // 3fff::/20 documentation
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return allowDocumentation;   // 2001:db8::/32
            return (b[0] & 0xE0) == 0x20;                                                       // 2000::/3 is where global unicast lives
        }
        if (ip.AddressFamily != AddressFamily.InterNetwork || !text.All(c => char.IsAsciiDigit(c) || c == '.') || text.Count(c => c == '.') != 3 || ip.ToString() != text) return false;   // an IPv4 address only in its canonical spelling
        var a = ip.GetAddressBytes();
        if (a[0] == 0 || a[0] == 10 || a[0] == 127 || a[0] >= 224) return false;               // unspecified, private, loopback, multicast and reserved
        if (a[0] == 172 && a[1] is >= 16 and <= 31) return false;
        if (a[0] == 192 && a[1] == 168) return false;
        if (a[0] == 169 && a[1] == 254) return false;                                          // link-local
        if (a[0] == 100 && a[1] is >= 64 and <= 127) return false;                             // CGNAT
        if (a[0] == 198 && (a[1] & 0xFE) == 18) return false;                                  // 198.18.0.0/15 benchmarking
        if (a[0] == 192 && a[1] == 0 && a[2] == 0) return false;                               // 192.0.0.0/24 protocol assignments
        if (a[0] == 192 && a[1] == 88 && a[2] == 99) return false;                             // 192.88.99.0/24 old 6to4 relay
        var doc = (a[0] == 192 && a[1] == 0 && a[2] == 2) || (a[0] == 198 && a[1] == 51 && a[2] == 100) || (a[0] == 203 && a[1] == 0 && a[2] == 113);
        if (doc && !allowDocumentation) return false;
        return true;
    }

    public static string Normalize(string text) => IPAddress.Parse(text.Trim()).ToString();

    /// <summary>
    /// One run's decision. <paramref name="a"/> and <paramref name="b"/> are the two services' answers (null: no answer). Both must be plausible and equal, else
    /// "uncertain" and nothing changes. A new address (not the one last set) is written when seen twice at least 60 seconds apart; the very first value of a job
    /// is written at once; more than 6 writes in the last hour is flapping.
    /// </summary>
    public static DdnsDecision Decide(string? a, string? b, bool v6, string? lastValue, string? seenValue, DateTimeOffset? seenAt, IReadOnlyList<DateTimeOffset> changeTimes, DateTimeOffset now, bool allowDocumentation = false)
    {
        if (!IsPlausible(a, v6, allowDocumentation) || !IsPlausible(b, v6, allowDocumentation))
            return new(DdnsStep.Uncertain, null, seenValue, seenAt, $"{a ?? "-"} / {b ?? "-"}");
        var x = Normalize(a!);
        if (x != Normalize(b!)) return new(DdnsStep.Uncertain, null, seenValue, seenAt, $"{x} / {Normalize(b!)}");
        if (lastValue is not null && x == lastValue) return new(DdnsStep.Nothing, x, null, null, null);   // steady: the sighting of another address is forgotten
        if (lastValue is null) return new(DdnsStep.Write, x, null, null, null);                              // the first value of a job
        if (changeTimes.Count(t => now - t < TimeSpan.FromHours(1)) >= FlapLimitPerHour) return new(DdnsStep.Flapping, x, seenValue, seenAt, null);
        if (seenValue == x && seenAt is { } first && now - first >= TimeSpan.FromSeconds(SeenTwiceSeconds)) return new(DdnsStep.Write, x, null, null, null);
        return new(DdnsStep.Wait, x, seenValue == x ? seenValue : x, seenValue == x && seenAt is not null ? seenAt : now, null);   // the first sight (or the second one too early) waits
    }

    /// <summary>After this many errors in a row: 1, 2, 4 … minutes, at most 60.</summary>
    public static TimeSpan Backoff(int consecutiveErrors) => TimeSpan.FromMinutes(Math.Min(MaxBackoffMinutes, 1 << Math.Clamp(consecutiveErrors - 1, 0, 6)));

    /// <summary>The interval plus up to 10 % (<paramref name="jitter"/> is 0..1), so many jobs do not wake at the same second.</summary>
    public static TimeSpan Next(int intervalSeconds, double jitter) => TimeSpan.FromSeconds(intervalSeconds * (1 + 0.1 * Math.Clamp(jitter, 0, 1)));
}
