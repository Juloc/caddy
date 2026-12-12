namespace Caddy.Statistics;

/// <summary>What the access log says about one host over the last quarter of an hour: the requests, the upstream errors (502, 503, 504) and when the last answer of the upstream itself was seen.</summary>
public readonly record struct HostSignal(int Requests, int UpstreamErrors, DateTimeOffset? LastGood)
{
    public static HostSignal None => default;
}

/// <summary>One answer of the access log as the target check needs it: the host, when, the status, the path of its Location (redirects) and whether a rule of the proxy refused it.</summary>
public readonly record struct ActivityEvent(string Host, DateTimeOffset At, int Status, string? Location = null, bool Refused = false);

/// <summary>
/// The passive signal of the target check (decision of 2026-12-11): per host, in memory, minute by minute for the last 15 minutes. The reader hands it every event it read; nothing is stored. A host that is not seen for 15 minutes is forgotten, and at most
/// <see cref="MaxHosts"/> hosts are kept (a scanner that sends made-up host names cannot make it grow).
/// </summary>
public sealed class HostActivity(TimeProvider clock)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public const int MaxHosts = 2000;

    private sealed class Entry
    {
        public readonly long[] Minute = new long[16];
        public readonly int[] Requests = new int[16], Errors = new int[16];
        public DateTimeOffset? LastGood;
        public DateTimeOffset LastSeen;
    }

    private readonly Dictionary<string, Entry> _hosts = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>The name as the routes write it: lower case, without a port.</summary>
    public static string Key(string host)
    {
        var h = host.Trim().ToLowerInvariant();
        var colon = h.LastIndexOf(':');
        return colon > 0 && h.IndexOf(']') < colon && h.IndexOf(':') == colon ? h[..colon] : h;
    }

    public static bool IsUpstreamError(int status) => status is 502 or 503 or 504;

    /// <summary>
    /// Did the UPSTREAM answer this request (and not the proxy, the gate, the home-only rule or the guard)? 2xx; 3xx unless it leads to the gate's sign-in (<c>/gate/...</c>, <c>/__gate/...</c>, <c>/gate-denied/...</c>); 4xx except 401, 403 and 429, which those make themselves. A refusal
    /// marker says the proxy refused. Only such an answer proves a target works.
    /// </summary>
    public static bool IsUpstreamAnswer(int status, string? location = null, bool refused = false)
    {
        if (refused) return false;
        if (status is >= 200 and < 300) return true;
        if (status is >= 300 and < 400) return !LeadsToGate(location);
        return status is >= 400 and < 500 && status is not (401 or 403 or 429);
    }

    private static bool LeadsToGate(string? location) =>
        location is not null && (location.Contains("/gate/", StringComparison.OrdinalIgnoreCase) || location.Contains("/__gate/", StringComparison.OrdinalIgnoreCase) || location.Contains("/gate-denied/", StringComparison.OrdinalIgnoreCase));

    public void Add(IEnumerable<ActivityEvent> events)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
            foreach (var ev in events)
            {
                var (host, at, status) = (ev.Host, ev.At, ev.Status);
                if (now - at > Window || host.Length == 0) continue;   // an old backlog line says nothing about now
                var key = Key(host);
                if (!_hosts.TryGetValue(key, out var e))
                {
                    if (_hosts.Count >= MaxHosts) { Prune(now); if (_hosts.Count >= MaxHosts) continue; }
                    _hosts[key] = e = new Entry();
                }
                var minute = at.ToUnixTimeSeconds() / 60;
                var slot = (int)(minute % 16);
                if (e.Minute[slot] != minute) { e.Minute[slot] = minute; e.Requests[slot] = 0; e.Errors[slot] = 0; }
                e.Requests[slot]++;
                if (IsUpstreamError(status)) e.Errors[slot]++;
                else if (IsUpstreamAnswer(status, ev.Location, ev.Refused) && (e.LastGood is null || at > e.LastGood)) e.LastGood = at;
                if (at > e.LastSeen) e.LastSeen = at;
            }
    }

    public HostSignal Get(string host)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (!_hosts.TryGetValue(Key(host), out var e)) return HostSignal.None;
            var from = (now - Window).ToUnixTimeSeconds() / 60;
            int requests = 0, errors = 0;
            for (var i = 0; i < 16; i++) if (e.Minute[i] > from && e.Minute[i] <= now.ToUnixTimeSeconds() / 60 + 1) { requests += e.Requests[i]; errors += e.Errors[i]; }
            return new HostSignal(requests, errors, e.LastGood is { } good && now - good <= Window ? good : null);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var k in _hosts.Where(p => now - p.Value.LastSeen > Window).Select(p => p.Key).ToList()) _hosts.Remove(k);
    }
}
