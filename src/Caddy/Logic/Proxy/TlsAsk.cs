using System.Net;

namespace Caddy.Proxy;

/// <summary>
/// The question the proxy asks before it makes a certificate on demand (the first start without a domain, ARCHITECTURE.md section 16): "may you have one for this name?". The answer is yes for an IP literal (a visit by the bare address of the machine,
/// whichever it is) and for the hosts of <c>CADDY_BOOT_ROUTES</c>; for every other name it is no, so a stranger cannot make the internal issuer sign names of his choice.
/// </summary>
public static class TlsAsk
{
    /// <summary>Where the app answers it (an own door of the base, <c>Service/Tls/TlsAskEndpoints.cs</c>); the proxy appends <c>?domain=</c>.</summary>
    public const string Path = "/api/tls/ask";

    /// <summary>Whether <paramref name="name"/> is one of the machine's addresses or a host of the boot routes (entries <c>host=host:port</c>). Case does not matter; an IPv6 literal may come in brackets.</summary>
    public static bool Allowed(string? name, IReadOnlyList<string>? bootRoutes)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255) return false;
        var n = name.Trim().TrimStart('[').TrimEnd(']');
        if (n.Contains('%') || n.Contains('/')) return false;   // no zone, no network: a name, not an address
        if (IPAddress.TryParse(n, out _) && (n.Contains('.') && n.Count(c => c == '.') == 3 || n.Contains(':'))) return true;
        var host = name.Trim().ToLowerInvariant();
        return bootRoutes?.Any(e => e.StartsWith(host + "=", StringComparison.Ordinal)) == true;
    }
}
