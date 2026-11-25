using System.Text.Json;

namespace Caddy.Statistics;

/// <summary>
/// One line of Caddy's access log, reduced to what statistics and protection need (ARCHITECTURE.md, section 6). No body and no cookie is in the log; of the headers only
/// the user agent and the response's content type are read. The path is shortened and has no query before it is kept anywhere (a query can carry a secret).
/// </summary>
public sealed record AccessEvent(DateTimeOffset At, string Client, string Host, string Method, string Path, string RawPath, int Status, long Bytes, int DurationMs, string UserAgent, string ContentType)
{
    /// <summary>A page view: a GET answered 2xx or 304 with an HTML body. Assets and API calls are only requests (a simplification of the old rule; a single-page app's client-side navigation is invisible).</summary>
    public bool IsPageView => Method == "GET" && (Status is >= 200 and < 300 || Status == 304) && ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);
}

public static class AccessLine
{
    public const int MaxPath = 300;

    /// <summary>The first two segments of a path, without a query: <c>/item/8f3…/edit?x=1</c> becomes <c>/item/8f3…</c> would still be endless, so the second segment is kept only when it is short and not an identifier.</summary>
    public static string Shorten(string uri)
    {
        var q = uri.IndexOfAny(['?', '#']); if (q >= 0) uri = uri[..q];
        var parts = uri.Split('/', 3, StringSplitOptions.None);   // "", first, rest
        if (parts.Length < 2) return "/";
        var first = parts[1];
        if (parts.Length < 3 || parts[2].Length == 0) return first.Length == 0 ? "/" : "/" + Clip(first, 60);
        var second = parts[2].Split('/')[0];
        return "/" + Clip(first, 60) + "/" + (LooksLikeAnId(second) ? "*" : Clip(second, 60));
    }

    private static bool LooksLikeAnId(string s) => s.Length > 20 || s.Count(char.IsDigit) * 2 >= s.Length && s.Length >= 3 || s.Length >= 8 && s.All(c => char.IsAsciiHexDigit(c) || c == '-');
    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Reads one line of the access log; null when it is not one (a partial line, another logger, no client or no status).</summary>
    public static AccessEvent? TryParse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("request", out var req) || !root.TryGetProperty("status", out var st) || !st.TryGetInt32(out var status)) return null;
            var client = (req.TryGetProperty("client_ip", out var c) ? c.GetString() : null) ?? (req.TryGetProperty("remote_ip", out var r) ? r.GetString() : null);
            if (string.IsNullOrEmpty(client)) return null;
            var ts = root.TryGetProperty("ts", out var t) && t.TryGetDouble(out var seconds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : DateTimeOffset.UtcNow;
            var uri = req.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "";
            var host = req.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            var colon = host.LastIndexOf(':'); if (colon > 0 && !host.EndsWith(']') && host[(colon + 1)..].All(char.IsAsciiDigit)) host = host[..colon];   // no port in the name of a host
            var method = req.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            var ua = Header(req, "headers", "User-Agent");
            var type = Header(root, "resp_headers", "Content-Type");
            var bytes = root.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var b) ? b : 0;
            var ms = root.TryGetProperty("duration", out var d) && d.TryGetDouble(out var secs) ? (int)Math.Clamp(secs * 1000, 0, int.MaxValue) : 0;
            return new AccessEvent(ts, Caddy.Protection.SafeText.Clean(client, 64), Caddy.Protection.SafeText.Clean(host, 253).ToLowerInvariant(), Caddy.Protection.SafeText.Clean(method, 10), Caddy.Protection.SafeText.Clean(Shorten(uri), 130), Caddy.Protection.SafeText.Clean(uri, MaxPath), status, bytes, ms, Caddy.Protection.SafeText.Clean(ua, 200), Caddy.Protection.SafeText.Clean(type, 80));
        }
        catch (JsonException) { return null; }
    }

    private static string Header(JsonElement parent, string group, string name) =>
        parent.TryGetProperty(group, out var hs) && hs.ValueKind == JsonValueKind.Object && hs.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() > 0 ? v[0].GetString() ?? "" : "";
}
