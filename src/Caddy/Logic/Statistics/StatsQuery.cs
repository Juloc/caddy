using DuckDB.NET.Data;

namespace Caddy.Statistics;

/// <summary>S4 is the client errors without the blocked requests (those are their own type, <paramref name="Blocked"/>), so the types still add up. An error is a server error (5xx) everywhere: what was turned away or not found is no fault of an app.</summary>
public sealed record Totals(long Requests, long PageViews, long Bytes, long S2, long S3, long S4, long S5, double ErrorRate, int? P50Ms, int? P95Ms, long Blocked = 0);
public sealed record Point(DateTimeOffset At, long Requests, long PageViews, long Bytes, long Errors, long S3 = 0, long S4 = 0, long S5 = 0, long Blocked = 0);
public sealed record HostRow(string Host, long Requests, long PageViews, long Bytes, long Errors);
/// <summary>One line of a top list: the path (or client address) in Key, its host in Host (empty for clients and for lists made before the host was kept).</summary>
public sealed record TopRow(string Key, long Requests, long Bytes, int Millis, string Host = "", string? Country = null);
public sealed record StatsView(string Period, string? Host, string Granularity, Totals Totals, Totals? Previous, IReadOnlyList<Point> Series, IReadOnlyList<HostRow> Hosts, IReadOnlyList<TopRow> Paths, IReadOnlyList<TopRow> Clients, IReadOnlyList<TopRow> Slowest,
    string TopSource, bool CondensedEarly, string? GapAt, bool HideOwn, string? OwnSince, bool HideBlocked = false, string? BlockedSince = null);

/// <summary>The requests of one host and how many of them ended in a server error; <c>Hours</c>: the requests of each of the last 24 hours, the oldest first (the list of routes draws them).</summary>
public readonly record struct HostCount(long Requests, long Errors, long[]? Hours = null);

/// <summary>What the page shows: totals, a series, the hosts and the top lists for a period, read from level 2 and 3 (exact sums) and, for the top lists of a short period, from level 1. All of it from the DuckDB file.</summary>
public sealed class StatsQuery(StatsStore store, TimeProvider clock)
{
    public static readonly string[] Periods = ["24h", "7d", "30d", "90d", "365d", "all"];
    private static readonly int[] Bounds = [5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000];
    /// <summary>
    /// The columns every read takes from the sum tables: the sums as they are, except that a row of blocked requests (<c>blocked</c>) has its client errors moved out of s4 into <c>sb</c>, so a blocked request is of its own type
    /// and the types (answered, redirects, client errors, server errors, blocked) add up to the requests.
    /// </summary>
    private static readonly string Sums = string.Join(", ", StatsStore.SumColumns.Select(c => c == "s4" ? "case when blocked then 0 else s4 end as s4" : c)) + ", case when blocked then requests else 0 end as sb";

    private static DateTimeOffset From(string period, DateTimeOffset now) => period switch
    {
        "24h" => now.AddHours(-24), "7d" => now.AddDays(-7), "30d" => now.AddDays(-30), "90d" => now.AddDays(-90), "365d" => now.AddDays(-365), _ => DateTimeOffset.UnixEpoch,
    };

    /// <summary>Level 2 where it still exists and level 3 for the rest (the fold moves rows, so the two never overlap). Returns the SQL and its parameters.</summary>
    private static (string Sql, List<object> Args) Source(bool byDay, DateTimeOffset from, DateTimeOffset? to, string? host, bool hideOwn, bool hideBlocked)
    {
        var args = new List<object>();
        string Hourly()
        {
            var w = "hour >= ?"; args.Add(StatsStore.Ts(from));
            if (to is { } t) { w += " and hour < ?"; args.Add(StatsStore.Ts(t)); }
            if (host is not null) { w += " and host = ?"; args.Add(host); }
            if (hideOwn) w += " and not own";
            if (hideBlocked) w += " and not blocked";
            return w;
        }
        if (!byDay) return ($"(select hour as d, host, {Sums} from hourly where {Hourly()}) u", args);
        var h = Hourly();
        var dw = "day >= cast(? as date)"; args.Add(StatsStore.Ts(from));
        if (to is { } t2) { dw += " and day < cast(? as date)"; args.Add(StatsStore.Ts(t2)); }
        if (host is not null) { dw += " and host = ?"; args.Add(host); }
        if (hideOwn) dw += " and not own";
        if (hideBlocked) dw += " and not blocked";
        return ($"(select cast(date_trunc('day', hour) as date) as d, host, {Sums} from hourly where {h} union all select day, host, {Sums} from daily where {dw}) u", args);
    }

    /// <summary>hideOwn leaves out the requests that came from the owner's addresses (see ARCHITECTURE.md, section 6): exactly on every level for what is read from now on, and for older data as far as it was told apart.</summary>
    public Task<StatsView?> ViewAsync(string period, string? host, CancellationToken ct, bool hideOwn = false, bool hideBlocked = false)
    {
        if (!Periods.Contains(period)) return Task.FromResult<StatsView?>(null);
        var now = clock.GetUtcNow(); var from = From(period, now);
        var h = string.IsNullOrEmpty(host) ? null : host.ToLowerInvariant();
        return store.ReadAsync<StatsView?>(c => View(c, period, host, h, now, from, hideOwn, hideBlocked));
    }

    private static StatsView View(DuckDBConnection c, string period, string? host, string? h, DateTimeOffset now, DateTimeOffset from, bool hideOwn, bool hideBlocked)
    {
        var byDay = period is not ("24h" or "7d");
        var (src, args) = Source(byDay, from, null, h, hideOwn, hideBlocked);
        var series = StatsStore.Query(c, $"select d, sum(requests)::bigint, sum(page_views)::bigint, sum(bytes)::bigint, sum(s5)::bigint, sum(s3)::bigint, sum(s4)::bigint, sum(s5)::bigint, sum(sb)::bigint from {src} group by d order by d",
            r => new Point(StatsStore.At(r.GetValue(0)), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8)), [.. args]);
        Totals Totals(DateTimeOffset f, DateTimeOffset? to)
        {
            var (s, a) = Source(byDay, f, to, h, hideOwn, hideBlocked);
            var x = StatsStore.Query(c, "select " + string.Join(", ", new[] { "requests", "page_views", "bytes", "s2", "s3", "s4", "s5" }.Concat(Enumerable.Range(0, 12).Select(i => "l" + i)).Append("sb").Select(col => $"coalesce(sum({col}),0)::bigint")) + $" from {s}",
                r => Enumerable.Range(0, 20).Select(i => r.GetInt64(i)).ToArray(), [.. a]).FirstOrDefault() ?? new long[20];
            var lat = x.Skip(7).Take(12).ToArray();
            return new Totals(x[0], x[1], x[2], x[3], x[4], x[5], x[6], x[0] == 0 ? 0 : x[6] / (double)x[0], Percentile(lat, 0.5), Percentile(lat, 0.95), x[19]);
        }
        var total = Totals(from, null);
        Totals? previous = period == "all" ? null : Totals(from - (now - from), from);
        var (hs, ha) = Source(byDay, from, null, h, hideOwn, hideBlocked);
        var hosts = StatsStore.Query(c, $"select host, sum(requests)::bigint, sum(page_views)::bigint, sum(bytes)::bigint, sum(s5)::bigint from {hs} group by host order by 2 desc, 1 limit 50",
            r => new HostRow(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)), [.. ha]);

        List<TopRow> paths, clients, slow; string topSource;
        if (period is "24h" or "7d")
        {
            topSource = "requests";   // level 1 still holds these days: exact for the period (and for one host)
            var w = "where ts >= ?" + (h is null ? "" : " and host = ?") + (hideOwn ? " and not coalesce(own, false)" : "") + (hideBlocked ? " and coalesce(refused, '') = ''" : "");
            object[] a = h is null ? [StatsStore.Ts(from)] : [StatsStore.Ts(from), h];
            paths = StatsStore.Query(c, $"select path, count(*)::bigint, sum(bytes)::bigint, host from requests {w} group by host, path order by 2 desc, 4, 1 limit 10", x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0, x.GetString(3)), a);
            clients = StatsStore.Query(c, $"select client, count(*)::bigint, sum(bytes)::bigint from requests {w} group by client order by 2 desc, 1 limit 10", x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), a);
            slow = StatsStore.Query(c, $"select path, bytes, dur, host from requests {w} order by dur desc, host, path limit 10", x => new TopRow(x.GetString(0), 1, x.GetInt64(1), x.GetInt32(2), x.GetString(3)), a);
        }
        else
        {
            topSource = "daily";      // the top lists of each day, summed: of the 20 busiest paths of each day, not of every one, so with a host asked it is only what was among them
            var hostPart = h is null ? "" : " and host = ?";
            object[] a = h is null ? [StatsStore.Ts(from), hideOwn, hideBlocked] : [StatsStore.Ts(from), hideOwn, hideBlocked, h];
            paths = StatsStore.Query(c, $"select key, sum(requests)::bigint, sum(bytes)::bigint, host from daily_top where kind = 1 and day >= cast(? as date) and no_own = ? and no_blocked = ?{hostPart} group by host, key order by 2 desc, 4, 1 limit 10", x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0, x.GetString(3)), a);
            // the client lists of a day are not kept per host: with a host asked they would be the clients of all hosts, so there is no list
            clients = h is not null ? [] : StatsStore.Query(c, "select key, sum(requests)::bigint, sum(bytes)::bigint from daily_top where kind = 3 and day >= cast(? as date) and no_own = ? and no_blocked = ? group by key order by 2 desc, 1 limit 10", x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), [StatsStore.Ts(from), hideOwn, hideBlocked]);
            slow = StatsStore.Query(c, $"select key, bytes, millis, host from daily_top where kind = 2 and day >= cast(? as date) and no_own = ? and no_blocked = ?{hostPart} order by millis desc, host, key limit 10", x => new TopRow(x.GetString(0), 1, x.GetInt64(1), x.GetInt32(2), x.GetString(3)), a);
        }
        var early = StatsStore.Scalar<string>(c, "select value from meta where key = 'condensed_early'") == "1";
        clients = [.. clients.Select(x => x with { Country = Caddy.Shield.CountryLookup.Of(x.Key) })];   // the country of each client (flag in the interface)
        return new StatsView(period, host, byDay ? "day" : "hour", total, previous, series, hosts, paths, clients, slow, topSource, early, StatsStore.Scalar<string>(c, "select value from meta where key = 'gap_at'"), hideOwn, StatsStore.Scalar<string>(c, "select value from meta where key = 'own_since'"), hideBlocked, StatsStore.Scalar<string>(c, "select value from meta where key = 'blocked_since'"));
    }

    /// <summary>The upper bound of the bucket in which the share is reached; null when it is in the last bucket ("more than 10 s") or there is nothing.</summary>
    public static int? Percentile(IReadOnlyList<long> buckets, double share)
    {
        var total = buckets.Sum(); if (total == 0) return null;
        long run = 0;
        for (var i = 0; i < buckets.Count; i++) { run += buckets[i]; if (run >= total * share) return i < Bounds.Length ? Bounds[i] : null; }
        return null;
    }

    /// <summary>The requests of the last 24 hours per host, by the hour, and how many of them ended in a server error: one read for the list of routes.</summary>
    public Task<IReadOnlyDictionary<string, HostCount>> HostRequestsAsync(CancellationToken ct)
    {
        var from = From("24h", clock.GetUtcNow());
        var (src, args) = Source(false, from, null, null, hideOwn: false, hideBlocked: false);
        // the hours of the sum table that are counted start with the first full one; the running hour is the last
        var first = new DateTimeOffset(from.UtcDateTime.Date.AddHours(from.UtcDateTime.Hour + 1), TimeSpan.Zero);
        return store.ReadAsync<IReadOnlyDictionary<string, HostCount>>(c => StatsStore.Query(c, $"select host, d, sum(requests)::bigint, sum(s5)::bigint from {src} group by host, d", r => (Host: r.GetString(0), At: StatsStore.At(r.GetValue(1)), Requests: r.GetInt64(2), Errors: r.GetInt64(3)), [.. args])
            .GroupBy(x => x.Host, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g =>
            {
                var hours = new long[24];
                foreach (var x in g) hours[Math.Clamp((int)(x.At - first).TotalHours, 0, 23)] += x.Requests;
                return new HostCount(g.Sum(x => x.Requests), g.Sum(x => x.Errors), hours);
            }, StringComparer.OrdinalIgnoreCase));
    }

    public Task<IReadOnlyList<string>> HostsAsync(CancellationToken ct) =>
        store.ReadAsync<IReadOnlyList<string>>(c => StatsStore.Query(c, "select host from (select host from hourly union select host from daily) order by 1 limit 500", r => r.GetString(0)));
}
