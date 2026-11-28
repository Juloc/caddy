using System.Text.Json;

namespace Caddy.Protection;

/// <summary>One line of Caddy's access log, reduced to what the rating needs. No body, no cookie, no header but the user agent.</summary>
public sealed record LogEvent(DateTimeOffset At, string Client, string Host, string Path, int Status, string UserAgent);

public static class AccessLogParser
{
    /// <summary>Reads one JSON line of the access log; null when it is not one (a partial line, another logger, no client or no status).</summary>
    public static LogEvent? TryParse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("request", out var req) || !root.TryGetProperty("status", out var st) || !st.TryGetInt32(out var status)) return null;
            var client = (req.TryGetProperty("client_ip", out var c) ? c.GetString() : null) ?? (req.TryGetProperty("remote_ip", out var r) ? r.GetString() : null);
            if (string.IsNullOrEmpty(client)) return null;
            var ts = root.TryGetProperty("ts", out var t) && t.TryGetDouble(out var seconds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : TimeProvider.System.GetUtcNow();   // a line without a time (never from Caddy): now, CODE-05
            var uri = req.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "";
            var host = req.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            var ua = req.TryGetProperty("headers", out var hs) && hs.TryGetProperty("User-Agent", out var uas) && uas.ValueKind == JsonValueKind.Array && uas.GetArrayLength() > 0 ? uas[0].GetString() ?? "" : "";
            return new LogEvent(ts, client, host, uri.Length > 300 ? uri[..300] : uri, status, ua.Length > 200 ? ua[..200] : ua);
        }
        catch (JsonException) { return null; }
    }
}

public sealed record Thresholds(
    bool RateOn = true, int RatePerMinute = 400, int RateMinutes = 3,
    bool ErrorsOn = true, int ErrorsMinRequests = 40, int ErrorsPercent = 80,
    bool ScannerOn = true, int ScannerHits = 5, IReadOnlyList<string>? ScannerExtra = null,
    bool AgentOn = true, int AgentMinRequests = 20);

public sealed record MinuteBucket(long Minute, int Requests, int Errors, int Scanner, int BadAgent);

/// <summary>A client's last 15 minutes in per-minute buckets, newest last.</summary>
public sealed record ClientWindow(string Client, IReadOnlyList<MinuteBucket> Minutes, string? Address = null)
{
    public int Requests => Minutes.Sum(m => m.Requests);
    public int Errors => Minutes.Sum(m => m.Errors);
    public int Scanner => Minutes.Sum(m => m.Scanner);
    public int BadAgent => Minutes.Sum(m => m.BadAgent);
}

/// <summary>A rule that fired and what it saw (<see cref="A"/> and <see cref="B"/> fill the sentence of that rule: see <c>RuleSentences</c> in the page).</summary>
public sealed record RuleHit(string Rule, string Client, int A, int B);

/// <summary>
/// The rating (ARCHITECTURE.md, section 10): a few named rules over what the log reader counted, each alone testable, each with a switch and thresholds.
/// Pure, no clock, no outside lookup, no score. Every rule needs a count well above one request, so no rule fires on a single request.
/// </summary>
public static class ProtectionRules
{
    /// <summary>A client that did nothing for this many minutes is not rated for an automatic block any more (its past burst is over).</summary>
    public const int ActiveMinutes = 5;

    public static bool IsActive(ClientWindow w, DateTimeOffset now) => w.Minutes.Count > 0 && w.Minutes.Max(m => m.Minute) >= now.ToUnixTimeSeconds() / 60 - ActiveMinutes + 1;

    public const int WindowMinutes = 15;
    /// <summary>Names a scanner asks for, matched as whole path segments (or consecutive segments): "/.git" is the segment ".git", not ".github" or ".gitignore"; "/.env" is not ".envrc".</summary>
    public static readonly string[] ScannerPaths = ["/.env", "/.git", "/wp-login.php", "/wp-admin", "/xmlrpc.php", "/phpmyadmin", "/cgi-bin", "/vendor/phpunit", "/etc/passwd", "/.aws", "/.ds_store", "/server-status"];
    /// <summary>Encoded traversal, matched anywhere (it is not a name).</summary>
    private static readonly string[] Traversal = ["..%2f", "%2e%2e", "..%5c"];
    public static readonly string[] AttackTools = ["sqlmap", "nikto", "masscan", "zgrab", "nmap", "acunetix", "dirbuster", "gobuster", "wpscan", "nuclei", "havij"];

    private static string[] Segments(string path)
    {
        return path.Replace('?', '/').Replace('#', '/').ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);   // the query counts as more segments: a scanner puts its names there too
    }

    private static bool HasRun(string[] have, string pattern)
    {
        var want = pattern.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (want.Length == 0) return false;
        for (var i = 0; i + want.Length <= have.Length; i++)
        {
            var all = true;
            for (var j = 0; j < want.Length && all; j++) all = have[i + j] == want[j];
            if (all) return true;
        }
        return false;
    }

    public static bool IsScannerPath(string path, IReadOnlyList<string>? extra = null)
    {
        var lower = path.ToLowerInvariant();
        if (Traversal.Any(t => lower.Contains(t, StringComparison.Ordinal))) return true;
        var segs = Segments(path);
        return ScannerPaths.Any(p => HasRun(segs, p)) || (extra?.Any(p => p.Length > 0 && HasRun(segs, p)) ?? false);
    }

    /// <summary>An empty user agent or one of a short list of attack tools. An ordinary scripting client (curl, a library) is not on it.</summary>
    public static bool IsBadAgent(string userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return true;
        var ua = userAgent.ToLowerInvariant();
        return AttackTools.Any(t => ua.Contains(t, StringComparison.Ordinal));
    }

    public static IReadOnlyList<RuleHit> Evaluate(ClientWindow w, Thresholds t, DateTimeOffset now)
    {
        var hits = new List<RuleHit>();
        if (t.RateOn && RateHit(w, t, now.ToUnixTimeSeconds() / 60) is { } rate) hits.Add(rate);
        if (t.ErrorsOn && w.Requests >= t.ErrorsMinRequests && w.Errors * 100 >= (long)t.ErrorsPercent * w.Requests) hits.Add(new("errors", w.Client, w.Requests, w.Errors * 100 / w.Requests));
        if (t.ScannerOn && w.Scanner >= t.ScannerHits) hits.Add(new("scanner", w.Client, w.Scanner, 0));
        if (t.AgentOn && w.BadAgent >= t.AgentMinRequests) hits.Add(new("agent", w.Client, w.BadAgent, 0));
        return hits;
    }

    /// <summary>The average per minute over the last N whole minutes before the current one (which is not complete) reaches the threshold: a flood that stopped does not count.</summary>
    private static RuleHit? RateHit(ClientWindow w, Thresholds t, long nowMinute)
    {
        var from = nowMinute - t.RateMinutes;
        var inside = w.Minutes.Where(m => m.Minute >= from && m.Minute < nowMinute).Sum(m => m.Requests);
        return inside >= (long)t.RatePerMinute * t.RateMinutes ? new RuleHit("rate", w.Client, inside / t.RateMinutes, t.RateMinutes) : null;
    }
}

/// <summary>The counters of the last 15 minutes per client, in memory only (nothing is stored per client; ARCHITECTURE.md, section 10). Bounded: beyond 10,000 clients new ones are not counted.</summary>
public sealed class ClientCounters(IReadOnlyList<string>? scannerExtra = null)
{
    public const int MaxClients = 10_000;
    private readonly Dictionary<string, Dictionary<long, int[]>> _clients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long Minute, string Address)> _last = new(StringComparer.Ordinal);
    public IReadOnlyList<string>? ScannerExtra { get; set; } = scannerExtra;
    /// <summary>How many clients were forgotten early because the table was full (the least recently seen go first).</summary>
    public int Overflow { get; private set; }

    private static long Minute(DateTimeOffset t) => t.ToUnixTimeSeconds() / 60;

    /// <summary>A client is counted by its IPv4 address or by the /64 of its IPv6 address (one subscriber holds a whole /64; a flood of fresh addresses inside it is one client).</summary>
    private static string KeyOf(string client) => System.Net.IPAddress.TryParse(client, out var ip) ? AddressRules.PrefixKey(ip) : client;

    public void Add(LogEvent e)
    {
        var key = KeyOf(e.Client);
        if (!_clients.TryGetValue(key, out var minutes))
        {
            if (_clients.Count >= MaxClients) EvictOldest();
            _clients[key] = minutes = [];
        }
        var m = Minute(e.At);
        _last[key] = (Math.Max(m, _last.TryGetValue(key, out var l) ? l.Minute : 0), e.Client);   // the exact address last seen in it (for a block)
        if (!minutes.TryGetValue(m, out var b)) minutes[m] = b = new int[4];
        b[0]++;
        if (e.Status is 404 or 401 or 403) b[1]++;
        if (ProtectionRules.IsScannerPath(e.Path, ScannerExtra)) b[2]++;
        if (ProtectionRules.IsBadAgent(e.UserAgent)) b[3]++;
    }

    /// <summary>Makes room by forgetting the tenth least recently seen: a flood of new addresses must not be able to hide what is already counted, nor be dropped itself.</summary>
    private void EvictOldest()
    {
        foreach (var key in _last.OrderBy(k => k.Value.Minute).Take(Math.Max(1, MaxClients / 10)).Select(k => k.Key).ToList()) { _clients.Remove(key); _last.Remove(key); Overflow++; }
    }

    /// <summary>The windows of all clients that did something in the last 15 minutes; older buckets and idle clients are forgotten.</summary>
    public IReadOnlyList<ClientWindow> Snapshot(DateTimeOffset now)
    {
        var from = Minute(now) - ProtectionRules.WindowMinutes + 1;
        var result = new List<ClientWindow>();
        foreach (var (client, minutes) in _clients.ToList())
        {
            foreach (var old in minutes.Keys.Where(k => k < from).ToList()) minutes.Remove(old);
            if (minutes.Count == 0) { _clients.Remove(client); _last.Remove(client); continue; }
            result.Add(new ClientWindow(client, [.. minutes.OrderBy(k => k.Key).Select(k => new MinuteBucket(k.Key, k.Value[0], k.Value[1], k.Value[2], k.Value[3]))], _last.TryGetValue(client, out var l) ? l.Address : client));
        }
        return result;
    }
}
