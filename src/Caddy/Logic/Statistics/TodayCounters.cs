namespace Caddy.Statistics;

/// <summary>
/// Today's numbers (UTC day) per host, in memory: what the live streams send. Loaded once from the DuckDB file at the first cycle of the reader, then raised by the reader with every
/// cycle it has written, so a stream never asks the database. Hosts are capped (200, then they are counted as "other", like in the file).
/// </summary>
public sealed class TodayCounters(TimeProvider clock)
{
    public const int MaxHosts = 200;
    private sealed class One { public readonly long[] V = new long[StatsStore.SumColumns.Length]; public readonly long[] Hours = new long[24]; }   // V: requests, page views, bytes, s2..s5, l0..l11

    private readonly Dictionary<string, One> _hosts = []; private readonly object _gate = new();
    private DateOnly _day;
    private bool _loaded;
    public bool Loaded => _loaded;

    private void Roll()
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today != _day) { _hosts.Clear(); _day = today; }
    }

    public void Load(IEnumerable<(DateTimeOffset Hour, string Host, long[] Values)> hourly)
    {
        lock (_gate)
        {
            _hosts.Clear(); _day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            foreach (var (hour, host, v) in hourly)
            {
                if (DateOnly.FromDateTime(hour.UtcDateTime) != _day) continue;
                var one = Get(_hosts.ContainsKey(host) || _hosts.Count < MaxHosts ? host : StatsStore.OtherHost);
                for (var i = 0; i < v.Length; i++) one.V[i] += v[i];
                one.Hours[hour.UtcDateTime.Hour] += v[0];
            }
            _loaded = true;
        }
    }

    private One Get(string host)
    {
        if (!_hosts.TryGetValue(host, out var one)) _hosts[host] = one = new One();
        return one;
    }

    /// <summary>Adds what one cycle wrote (the hosts are the ones of the file: names of the app's data or "other").</summary>
    public void Add(IEnumerable<AccessEvent> events)
    {
        lock (_gate)
        {
            Roll();
            foreach (var e in events)
            {
                if (DateOnly.FromDateTime(e.At.UtcDateTime) != _day) continue;
                var host = _hosts.ContainsKey(e.Host) || _hosts.Count < MaxHosts ? e.Host : StatsStore.OtherHost;
                var one = Get(host); var v = one.V;
                v[0]++; if (e.IsPageView) v[1]++; v[2] += e.Bytes;
                if (e.Status is >= 200 and < 600) v[3 + e.Status / 100 - 2]++;
                v[7 + StatsStore.Bucket(e.DurationMs)]++;
                one.Hours[e.At.UtcDateTime.Hour]++;
            }
        }
    }

    /// <param name="ErrorRate">The share of server errors (5xx). What was turned away or not found (4xx: a scanner, a missing sign-in) is the visitor's, not a fault of an app.</param>
    public sealed record View(long Requests, long PageViews, long Bytes, long S2, long S3, long S4, long S5, double ErrorRate, int? P50Ms, int? P95Ms, long[] Hours);
    public sealed record HostCount(string Host, long Requests, long Errors);
    /// <summary>The requests of one host by the hour of the day (the layers of the overview's chart).</summary>
    public sealed record HostHours(string Host, long[] Hours);

    /// <summary>The numbers of the day for all hosts or for one.</summary>
    public View Snapshot(string? host = null)
    {
        lock (_gate)
        {
            Roll();
            var v = new long[StatsStore.SumColumns.Length]; var hours = new long[24];
            foreach (var (name, one) in _hosts)
            {
                if (host is not null && name != host) continue;
                for (var i = 0; i < v.Length; i++) v[i] += one.V[i];
                for (var i = 0; i < 24; i++) hours[i] += one.Hours[i];
            }
            var lat = v.Skip(7).ToArray();
            return new View(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[0] == 0 ? 0 : Math.Round(v[6] / (double)v[0], 4), StatsQuery.Percentile(lat, 0.5), StatsQuery.Percentile(lat, 0.95), hours);
        }
    }

    public IReadOnlyList<HostCount> TopHosts(int n)
    {
        lock (_gate)
        {
            Roll();
            return [.. _hosts.OrderByDescending(h => h.Value.V[0]).ThenBy(h => h.Key).Take(n).Select(h => new HostCount(h.Key, h.Value.V[0], h.Value.V[6]))];
        }
    }

    public IReadOnlyList<HostHours> HoursOf(IReadOnlyList<HostCount> hosts)
    {
        lock (_gate)
        {
            Roll();
            return [.. hosts.Where(h => _hosts.ContainsKey(h.Host)).Select(h => new HostHours(h.Host, [.. _hosts[h.Host].Hours]))];
        }
    }

    public IReadOnlyList<string> Hosts() { lock (_gate) return [.. _hosts.Keys.Order()]; }
}
