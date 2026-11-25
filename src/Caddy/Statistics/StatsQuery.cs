using Base.Data;
using Npgsql;

namespace Caddy.Statistics;

public sealed record Totals(long Requests, long PageViews, long Bytes, long S2, long S3, long S4, long S5, double ErrorRate, int? P50Ms, int? P95Ms);
public sealed record Point(DateTimeOffset At, long Requests, long PageViews, long Bytes, long Errors, long S3 = 0, long S4 = 0, long S5 = 0);
public sealed record HostRow(string Host, long Requests, long PageViews, long Bytes, long Errors);
public sealed record TopRow(string Key, long Requests, long Bytes, int Millis);
public sealed record StatsView(string Period, string? Host, string Granularity, Totals Totals, Totals? Previous, IReadOnlyList<Point> Series, IReadOnlyList<HostRow> Hosts, IReadOnlyList<TopRow> Paths, IReadOnlyList<TopRow> Clients, IReadOnlyList<TopRow> Slowest,
    string TopSource, bool CondensedEarly, string? GapAt);

/// <summary>What the page shows: totals, a series, the hosts and the top lists for a period, read from level 2 and 3 (exact sums) and, for the top lists of a short period, from level 1.</summary>
public sealed class StatsQuery(NpgsqlDataSource db, StatsStore store, TimeProvider clock)
{
    public static readonly string[] Periods = ["24h", "7d", "30d", "90d", "365d", "all"];
    private static readonly int[] Bounds = [5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000];
    private const string Sums = "requests, page_views, bytes, s2, s3, s4, s5, l0, l1, l2, l3, l4, l5, l6, l7, l8, l9, l10, l11";

    private static DateTimeOffset From(string period, DateTimeOffset now) => period switch
    {
        "24h" => now.AddHours(-24), "7d" => now.AddDays(-7), "30d" => now.AddDays(-30), "90d" => now.AddDays(-90), "365d" => now.AddDays(-365), _ => DateTimeOffset.UnixEpoch,
    };

    /// <summary>Level 2 where it still exists and level 3 for the rest (the fold moves rows, so the two never overlap).</summary>
    private static string Source(bool byDay) => byDay
        ? $"(select (hour at time zone 'UTC')::date as d, host, {Sums} from stat_hourly where hour >= $1 and ($3::timestamptz is null or hour < $3) and ($2::int is null or host = $2) union all select day, host, {Sums} from stat_daily where day >= $1::date and ($3::timestamptz is null or day < $3::date) and ($2::int is null or host = $2)) u"
        : $"(select hour as d, host, {Sums} from stat_hourly where hour >= $1 and ($3::timestamptz is null or hour < $3) and ($2::int is null or host = $2)) u";

    public async Task<StatsView?> ViewAsync(string period, string? host, CancellationToken ct)
    {
        if (!Periods.Contains(period)) return null;
        var now = clock.GetUtcNow(); var from = From(period, now);
        int? hostId = null;
        if (!string.IsNullOrEmpty(host))
        {
            hostId = await db.ScalarAsync<int?>("select id from stat_dict where kind = 1 and value = $1", ct, host.ToLowerInvariant());
            if (hostId is null) hostId = -1;   // an unknown host: nothing matches
        }
        var byDay = period is not ("24h" or "7d");
        var src = Source(byDay);
        var series = await db.QueryAsync($"select d::timestamptz, sum(requests)::bigint, sum(page_views)::bigint, sum(bytes)::bigint, sum(s5 + s4)::bigint, sum(s3)::bigint, sum(s4)::bigint, sum(s5)::bigint from {src} group by d order by d",
            r => new Point(r.Time(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7)), ct, from, hostId, (DateTimeOffset?)null);
        var totals = async (DateTimeOffset f, DateTimeOffset? to) =>
        {
            var x = await db.FirstAsync($"select coalesce(sum(requests),0)::bigint, coalesce(sum(page_views),0)::bigint, coalesce(sum(bytes),0)::bigint, coalesce(sum(s2),0)::bigint, coalesce(sum(s3),0)::bigint, coalesce(sum(s4),0)::bigint, coalesce(sum(s5),0)::bigint, " +
                string.Join(", ", Enumerable.Range(0, 12).Select(i => $"coalesce(sum(l{i}),0)::bigint")) + $" from {src}",
                r => Enumerable.Range(0, 19).Select(i => r.GetInt64(i)).ToArray(), ct, f, hostId, to) ?? new long[19];
            var lat = x.Skip(7).ToArray();
            return new Totals(x[0], x[1], x[2], x[3], x[4], x[5], x[6], x[0] == 0 ? 0 : (x[5] + x[6]) / (double)x[0], Percentile(lat, 0.5), Percentile(lat, 0.95));
        };
        var total = await totals(from, null);
        Totals? previous = period == "all" ? null : await totals(from - (now - from), from);
        var hosts = await db.QueryAsync($"select d.value, sum(u.requests)::bigint, sum(u.page_views)::bigint, sum(u.bytes)::bigint, sum(u.s4 + u.s5)::bigint from {src} join stat_dict d on d.id = u.host group by d.value order by 2 desc limit 50",
            r => new HostRow(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)), ct, from, hostId, (DateTimeOffset?)null);

        List<TopRow> paths, clients, slow; string topSource;
        if (period is "24h" or "7d")
        {
            topSource = "requests";   // level 1 still holds these days: exact for the period (and for one host)
            paths = await db.QueryAsync("select p.value, count(*)::bigint, sum(r.bytes)::bigint, 0 from stat_request r join stat_dict p on p.id = r.path where r.at >= $1 and ($2::int is null or r.host = $2) group by p.value order by 2 desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), ct, from, hostId);
            clients = await db.QueryAsync("select c.value, count(*)::bigint, sum(r.bytes)::bigint, 0 from stat_request r join stat_dict c on c.id = r.client where r.at >= $1 and ($2::int is null or r.host = $2) group by c.value order by 2 desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), ct, from, hostId);
            slow = await db.QueryAsync("select p.value, 1::bigint, r.bytes, r.dur from stat_request r join stat_dict p on p.id = r.path where r.at >= $1 and ($2::int is null or r.host = $2) order by r.dur desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), x.GetInt32(3)), ct, from, hostId);
        }
        else
        {
            topSource = "daily";      // the top lists of each day, summed: not per host
            paths = await db.QueryAsync("select p.value, sum(t.requests)::bigint, sum(t.bytes)::bigint, 0 from stat_daily_top t join stat_dict p on p.id = t.key where t.kind = 1 and t.day >= $1::date group by p.value order by 2 desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), ct, from);
            clients = await db.QueryAsync("select c.value, sum(t.requests)::bigint, sum(t.bytes)::bigint, 0 from stat_daily_top t join stat_dict c on c.id = t.key where t.kind = 3 and t.day >= $1::date group by c.value order by 2 desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), 0), ct, from);
            slow = await db.QueryAsync("select p.value, 1::bigint, t.bytes, t.millis from stat_daily_top t join stat_dict p on p.id = t.key where t.kind = 2 and t.day >= $1::date order by t.millis desc limit 10",
                x => new TopRow(x.GetString(0), x.GetInt64(1), x.GetInt64(2), x.GetInt32(3)), ct, from);
        }
        var early = await store.MetaAsync("condensed_early", ct) == "1";
        return new StatsView(period, host, byDay ? "day" : "hour", total, previous, series, hosts, paths, clients, slow, topSource, early, await store.MetaAsync("gap_at", ct));
    }

    /// <summary>The upper bound of the bucket in which the share is reached; null when it is in the last bucket ("more than 10 s") or there is nothing.</summary>
    public static int? Percentile(IReadOnlyList<long> buckets, double share)
    {
        var total = buckets.Sum(); if (total == 0) return null;
        long run = 0;
        for (var i = 0; i < buckets.Count; i++) { run += buckets[i]; if (run >= total * share) return i < Bounds.Length ? Bounds[i] : null; }
        return null;
    }

    public async Task<IReadOnlyList<string>> HostsAsync(CancellationToken ct) =>
        await db.QueryAsync("select d.value from stat_dict d where d.kind = 1 order by 1 limit 500", r => r.GetString(0), ct);
}
