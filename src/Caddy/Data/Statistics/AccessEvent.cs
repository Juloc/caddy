using System.Text.Json;

namespace Caddy.Statistics;

/// <summary>
/// One line of Caddy's access log, reduced to what statistics and protection need (ARCHITECTURE.md, section 6). No body, no query and no headers are in the log: the four values
/// below stand as fields of their own (<see cref="LogFields"/>). A line of an older configuration still has the headers and is read from them. The path is shortened and has no query
/// before it is kept anywhere.
/// </summary>
public sealed record AccessEvent(DateTimeOffset At, string Client, string Host, string Method, string Path, string RawPath, int Status, long Bytes, int DurationMs, string UserAgent, string ContentType)
{
    /// <summary>The client is one of the owner's addresses (set by <see cref="StatsStore.ClassifyAsync"/> when the line is read, never by the parser).</summary>
    public bool Own { get; init; }

    /// <summary>The path of the response's Location header (no query, at most 200 characters), for a redirect; null otherwise. Memory only: the target check tells a redirect of the upstream from the redirect to the gate's sign-in.</summary>
    public string? Location { get; init; }

    /// <summary>Which rule of the proxy refused this request (<see cref="Refusal"/>: rate, block, list or country), from the marker header of the answer; null when none did.</summary>
    public string? Refused { get; init; }

    /// <summary>A page view: a GET answered 2xx or 304 with an HTML body. Assets and API calls are only requests (a simplification of the old rule; a single-page app's client-side navigation is invisible).</summary>
    public bool IsPageView => Method == "GET" && (Status is >= 200 and < 300 || Status == 304) && ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The marker every refusal of the proxy carries (the header <see cref="Header"/>) and the four values it can have. Anything else in the header is not a marker.</summary>
public static class Refusal
{
    public const string Header = "X-Caddy-Refused";
    public const string Rate = "rate", Block = "block", List = "list", Country = "country";
    public static readonly string[] All = [Rate, Block, List, Country];

    /// <summary>The marker as one of the four values, or null (a header the app did not put there is ignored, so an upstream cannot make up a refusal).</summary>
    public static string? Known(string? value)
    {
        foreach (var k in All) if (string.Equals(value, k, StringComparison.Ordinal)) return k;
        return null;
    }
}

/// <summary>The fields a line of the access log has instead of the headers, the only header values that are written: the proxy sets them (<c>ConfigBuilder</c>), <see cref="AccessLine"/> reads them.</summary>
public static class LogFields
{
    public const string UserAgent = "user_agent", ContentType = "content_type", Location = "location", Refused = "refused";
}

public static class AccessLine
{
    public const int MaxPath = 300;
    /// <summary>The user agent of a line that says nothing about it (the proxy's own redirect from http to https runs no handler of the app): such a line is not judged by its agent.</summary>
    public const string AgentNotLogged = "(not logged)";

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
        if (line.Contains(Caddy.Protection.LogTail.TruncatedMarker, StringComparison.Ordinal)) return TryParseTruncated(line);
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("request", out var req) || !root.TryGetProperty("status", out var st) || !st.TryGetInt32(out var status)) return null;
            var client = (req.TryGetProperty("client_ip", out var c) ? c.GetString() : null) ?? (req.TryGetProperty("remote_ip", out var r) ? r.GetString() : null);
            if (string.IsNullOrEmpty(client)) return null;
            var ts = root.TryGetProperty("ts", out var t) && t.TryGetDouble(out var seconds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : TimeProvider.System.GetUtcNow();
            var uri = req.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "";
            var host = req.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            var colon = host.LastIndexOf(':'); if (colon > 0 && !host.EndsWith(']') && host[(colon + 1)..].All(char.IsAsciiDigit)) host = host[..colon];   // no port in the name of a host
            var method = req.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            var ua = root.TryGetProperty(LogFields.UserAgent, out _) || req.TryGetProperty("headers", out _) ? Kept(root, LogFields.UserAgent, req, "headers", "User-Agent") : AgentNotLogged;
            var type = Kept(root, LogFields.ContentType, root, "resp_headers", "Content-Type");
            var bytes = root.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var b) ? b : 0;
            var ms = root.TryGetProperty("duration", out var d) && d.TryGetDouble(out var secs) ? (int)Math.Clamp(secs * 1000, 0, int.MaxValue) : 0;
            return new AccessEvent(ts, Caddy.Protection.SafeText.Clean(client, 64), Caddy.Protection.SafeText.Clean(host, 253).ToLowerInvariant(), Method(method), Caddy.Protection.SafeText.Clean(Shorten(uri), 130), Caddy.Protection.SafeText.Clean(uri, MaxPath), status, bytes, ms, Caddy.Protection.SafeText.Clean(ua, 200), Caddy.Protection.SafeText.Clean(type, 80))
            { Refused = Refusal.Known(Kept(root, LogFields.Refused, root, "resp_headers", Refusal.Header)), Location = LocationPath(Kept(root, LogFields.Location, root, "resp_headers", "Location")) };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return null; }   // a field of the wrong type (GetString) or a time out of range is an unparsed line, not a failed cycle
    }

    /// <summary>The Location of a redirect without its query and fragment (a query can carry a secret), clipped; null when there is none.</summary>
    public static string? LocationPath(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        var q = location.IndexOfAny(['?', '#']);
        return Caddy.Protection.SafeText.Clean(q >= 0 ? location[..q] : location, 200);
    }

    private static readonly HashSet<string> Methods = new(["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "CONNECT", "TRACE"], StringComparer.Ordinal);

    /// <summary>A method of the fixed list, else "other": an attacker-chosen method would otherwise make a new row of the statistics that is kept for ever.</summary>
    public static string Method(string? method) => method is not null && Methods.Contains(method.ToUpperInvariant()) ? method.ToUpperInvariant() : "other";

    private static string Field(string text, string name, bool quoted)
    {
        var key = "\"" + name + "\":";
        var at = text.IndexOf(key, StringComparison.Ordinal); if (at < 0) return "";
        at += key.Length;
        if (quoted) { if (at >= text.Length || text[at] != '"') return ""; var end = text.IndexOf('"', at + 1); return end < 0 ? "" : text[(at + 1)..end]; }
        var stop = at; while (stop < text.Length && (char.IsAsciiDigit(text[stop]) || text[stop] is '.' or '-' or 'e' or 'E' or '+')) stop++;
        return text[at..stop];
    }

    /// <summary>A line that was too long (padded headers): its beginning has who and what, its end has the answer. Counted as a request; the user agent is unknown, so it is not judged.</summary>
    private static AccessEvent? TryParseTruncated(string line)
    {
        var cut = line.IndexOf(Caddy.Protection.LogTail.TruncatedMarker, StringComparison.Ordinal);
        string head = line[..cut], tail = line[(cut + 1)..];
        var client = Field(head, "client_ip", true); if (client.Length == 0) client = Field(head, "remote_ip", true);
        if (client.Length == 0 || !int.TryParse(Field(tail, "status", false), out var status)) return null;
        var ts = double.TryParse(Field(head, "ts", false), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : TimeProvider.System.GetUtcNow();
        var uri = Field(head, "uri", true); var host = Field(head, "host", true);
        var colon = host.LastIndexOf(':'); if (colon > 0 && !host.EndsWith(']') && host[(colon + 1)..].All(char.IsAsciiDigit)) host = host[..colon];
        long.TryParse(Field(tail, "size", false), out var bytes);
        var ms = double.TryParse(Field(tail, "duration", false), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs) ? (int)Math.Clamp(secs * 1000, 0, int.MaxValue) : 0;
        var P = Caddy.Protection.SafeText.Clean;
        return new AccessEvent(ts, P(client, 64), P(host, 253).ToLowerInvariant(), Method(Field(head, "method", true)), P(Shorten(uri), 130), P(uri, MaxPath), status, bytes, ms, "(long line)", "") { Refused = Refusal.Known(TailMarker(tail)) };
    }

    /// <summary>The marker in the end of a long line (it comes last in the log line): <c>"refused":"list"</c>, or in a line of an older configuration <c>"X-Caddy-Refused":["list"]</c>.</summary>
    private static string? TailMarker(string tail)
    {
        foreach (var key in new[] { "\"" + LogFields.Refused + "\":\"", "\"" + Refusal.Header + "\":[\"" })
        {
            var at = tail.IndexOf(key, StringComparison.Ordinal); if (at < 0) continue;
            at += key.Length;
            var end = tail.IndexOf('"', at);
            return end < 0 ? null : tail[at..end];
        }
        return null;
    }

    /// <summary>A value of the line: the field of its own, or the header of a line written by an older configuration.</summary>
    private static string Kept(JsonElement root, string field, JsonElement parent, string group, string header) =>
        root.TryGetProperty(field, out var v) ? v.GetString() ?? "" : Header(parent, group, header);

    private static string Header(JsonElement parent, string group, string name) =>
        parent.TryGetProperty(group, out var hs) && hs.ValueKind == JsonValueKind.Object && hs.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() > 0 ? v[0].GetString() ?? "" : "";
}
