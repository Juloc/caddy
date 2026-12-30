using System.Security.Cryptography;
using System.Text;

namespace Caddy.Gate;

/// <summary>What a browser says about the page a request comes from: <c>Origin</c>, <c>Sec-Fetch-Site</c> and whether it opens a WebSocket. A program that is no browser says nothing.</summary>
public readonly record struct RequestSource(string? Origin = null, string? FetchSite = null, bool Socket = false);

/// <summary>The pure rules of the gate (ARCHITECTURE.md, section 4): which return paths and hosts are safe, how secrets are compared.</summary>
public static class GateRules
{
    /// <summary><see cref="OutCookie"/>: this browser signed out at this host, so the gate page asks before it hands out a ticket again; a sign-in takes it away.</summary>
    public const string SessionCookie = "__Host-gate", NonceCookie = "__Host-gate-nonce", OutCookie = "__Host-gate-out";
    public static readonly TimeSpan HandoffLifetime = TimeSpan.FromSeconds(60), SessionLifetime = TimeSpan.FromHours(12), NonceLifetime = TimeSpan.FromMinutes(10);

    /// <summary>A nonce as <c>Ids.Token(32)</c> makes it: 43 characters of base64url. What a browser sends back is checked before it is reused.</summary>
    public static bool IsNonce(string? s) => s is { Length: 43 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>May a GET at <c>/__gate/out</c> end the session? Only when the browser says it is not cross-site: <c>Sec-Fetch-Site</c> missing (an old client, a plain link typed by hand), <c>same-origin</c> or <c>none</c> (typed or bookmarked). <c>cross-site</c> and <c>same-site</c> only get the redirect, so another page cannot sign the person out with an image or a link.</summary>
    public static bool MayEndSession(string? secFetchSite) => string.IsNullOrEmpty(secFetchSite) || secFetchSite is "same-origin" or "none";

    /// <summary>
    /// Does this request belong to the protected host itself? Refused is only what the browser itself marks as coming from a page of another address: a request with an <c>Origin</c> that is not this host (a form that sends, a script, a socket). A link, a
    /// redirect, a frame and a picture carry no <c>Origin</c> and pass; so does a program that is no browser. An <c>Origin</c> of <c>null</c> (a page with a strict referrer policy sends it to itself too) counts as foreign when the browser says so or when a
    /// socket is opened (for a socket not every browser sends the rest).
    /// </summary>
    public static bool FromOwnPages(RequestSource source, string host, int? port)
    {
        if (source.FetchSite is "same-origin" or "none") return true;
        if (string.IsNullOrEmpty(source.Origin)) return true;
        if (source.Origin == "null") return string.IsNullOrEmpty(source.FetchSite) && !source.Socket;
        return Uri.TryCreate(source.Origin, UriKind.Absolute, out var o) && o.Scheme == "https" && string.Equals(o.Host, host, StringComparison.OrdinalIgnoreCase) && o.Port == (port ?? 443);
    }

    /// <summary>
    /// The path to continue to after the sign-in. It must be a plain path of this host: it starts with one '/', not with '//' or '/\', has no
    /// control character and no backslash, and is not longer than 2000. Anything else becomes '/'.
    /// </summary>
    public static string SafeReturn(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 2000 || path[0] != '/') return "/";
        if (path.Length > 1 && (path[1] == '/' || path[1] == '\\')) return "/";
        return path.Any(c => char.IsControl(c) || c == '\\' || c == '\u2028' || c == '\u2029') ? "/" : path;
    }

    /// <summary>"Host:443" to ("host", 443); the port is null when there is none. Null when it is not a host name with an optional port.</summary>
    public static (string Host, int? Port)? SplitAuthority(string? authority)
    {
        if (string.IsNullOrWhiteSpace(authority) || authority.Length > 260) return null;
        var s = authority.Trim().ToLowerInvariant();
        int? port = null;
        var colon = s.LastIndexOf(':');
        if (colon >= 0)
        {
            if (!int.TryParse(s[(colon + 1)..], out var p) || p is < 1 or > 65535) return null;
            port = p; s = s[..colon];
        }
        if (s.EndsWith('.')) s = s[..^1];
        return Caddy.Proxy.ProxyValidator.IsUpstreamHost(s) && !s.Contains(':') ? (s, port) : null;
    }

    /// <summary>Does a route's host (possibly "*.example.com") match this host? A wildcard matches one label.</summary>
    public static bool HostMatches(string pattern, string host)
    {
        pattern = pattern.ToLowerInvariant(); host = host.ToLowerInvariant();
        if (!pattern.StartsWith("*.", StringComparison.Ordinal)) return pattern == host;
        var rest = pattern[1..];
        return host.EndsWith(rest, StringComparison.Ordinal) && host.Length > rest.Length && !host[..^rest.Length].Contains('.');
    }

    /// <summary>The port a visitor reaches the proxy on: 443 unless the installation says otherwise (a test setup does).</summary>
    public static bool PortAllowed(int? port, int publicPort) => port is null || port == publicPort;

    /// <summary>What the sign-in page needs to ask for a ticket, as one URL-safe segment: the host (with its port), the path to come back to and the nonce.</summary>
    public static string Pack(string host, string returnPath, string nonce) =>
        System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { host, ret = returnPath, n = nonce })));

    /// <summary>What the sign-in page reads from the one segment of its address (the inverse of <see cref="Pack"/>): the host with its port, the path to come back to and the nonce. Nothing in it is trusted yet: the host is checked by the service that asks for the ticket, the return path by <see cref="SafeReturn"/>.</summary>
    public sealed record Packed(string Host, string ReturnPath, string Nonce);

    /// <summary>The packed segment as its three parts, or null when it is not one (too long, not base64url, not the object <see cref="Pack"/> writes, a part of the wrong kind or size). Never throws.</summary>
    public static Packed? Unpack(string? segment)
    {
        if (string.IsNullOrEmpty(segment) || segment.Length > 4096) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(segment));
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            string? Part(string name) => root.TryGetProperty(name, out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : null;
            return Part("host") is { Length: > 0 and <= 260 } host && Part("n") is { Length: > 0 and <= 100 } nonce ? new Packed(host, Part("ret") is { Length: <= 2000 } ret ? ret : "/", nonce) : null;
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>The value of a cookie by its exact name (case counts: the proxy's removal of the cookies is case-insensitive, so a differently written name must not count here).</summary>
    public static string? CookieValue(IEnumerable<string> cookieHeaders, string name)
    {
        foreach (var header in cookieHeaders)
            foreach (var part in header.Split(';'))
            {
                var p = part.AsSpan().Trim();
                var eq = p.IndexOf('=');
                if (eq > 0 && p[..eq].SequenceEqual(name)) return p[(eq + 1)..].ToString();
            }
        return null;
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>A comparison that takes the same time wherever the texts differ: both are hashed first, so the length does not leak either.</summary>
    public static bool SecretEquals(string? presented, string expected) =>
        presented is not null && CryptographicOperations.FixedTimeEquals(Hash(presented), Hash(expected));
}
