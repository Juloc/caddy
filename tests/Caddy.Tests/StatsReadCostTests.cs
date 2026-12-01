using System.Diagnostics;
using Base.Data;
using Caddy.Protection;
using Caddy.Statistics;
using Xunit.Sdk;

namespace Caddy.Tests;

/// <summary>
/// What a read of the statistics costs (the page of the statistics must be honest about it): a DuckDB file with a busy proxy's worth of rows (set CADDY_MEASURE to its size in thousands of requests, 300 by default) and the time of every period's read, warm,
/// median of five. It asserts nothing about milliseconds (a count is the same on every machine, a time is not, PERF-01): it writes the table to the test's output and to the file named by CADDY_MEASURE_OUT, and is skipped without CADDY_MEASURE.
/// </summary>
public sealed class StatsReadCostTests(TestDb t) : IClassFixture<TestDb>, IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-cost-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task Every_period_of_the_statistics_is_read_in_the_time_the_measure_says()
    {
        if (Environment.GetEnvironmentVariable("CADDY_MEASURE") is not { Length: > 0 } size) { Assert.Skip("set CADDY_MEASURE (thousands of requests) to measure"); return; }
        t.SkipIfMissing();
        await t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        await t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, Guid.NewGuid());
        var clock = TimeProvider.System;
        // CADDY_MEASURE_KEEP names a folder that keeps the file (to look at the statistics page with a busy proxy's numbers in it); else it is thrown away
        using var store = new StatsStore(t.Db, clock, Path.Combine(Environment.GetEnvironmentVariable("CADDY_MEASURE_KEEP") is { Length: > 0 } keep ? keep : _dir, "stats.duckdb"));
        var query = new StatsQuery(store, clock);
        var thousands = int.Parse(size, System.Globalization.CultureInfo.InvariantCulture);
        string[] hosts = [.. Enumerable.Range(0, 30).Select(i => $"h{i}.example.com")];
        // the file is filled by SQL in DuckDB itself (a proxy's reader writes about five hundred lines a second, so a week of a busy proxy would take hours to write line by line): the last week as single requests
        // (level 1) with their hour sums, the weeks and months before as hour sums only (level 2), and a year of them as day sums (level 3), the same shape the writer makes
        await store.ReadAsync<int>(c =>
        {
            void Run(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            var sums = "requests, page_views, bytes, s2, s3, s4, s5, " + string.Join(", ", Enumerable.Range(0, 12).Select(i => "l" + i));
            string[] bounds = ["5", "10", "25", "50", "100", "250", "500", "1000", "2500", "5000", "10000"];
            string Buckets(string dur) => string.Join(", ", Enumerable.Range(0, 12).Select(i => i == 0 ? $"count(*) filter (where {dur} <= {bounds[0]})" : i < 11 ? $"count(*) filter (where {dur} > {bounds[i - 1]} and {dur} <= {bounds[i]})" : $"count(*) filter (where {dur} > {bounds[10]})"));
            Run($"insert into requests select ts, host, status, 'GET', bytes, dur, path, client, 1::smallint, page, false from (select (current_timestamp at time zone 'UTC')::timestamp - to_seconds(cast(random() * 7 * 86400 as bigint)) as ts, 'h' || cast(floor(pow(random(), 2.2) * 30) as int) || '.example.com' as host, case when random() < 0.025 then 500 when random() < 0.07 then 404 when random() < 0.05 then 301 else 200 end::smallint as status, cast(random() * 90000 as bigint) as bytes, cast(pow(random(), 3) * 900 as integer) + 1 as dur, '/p/' || cast(random() * 400 as int) as path, '198.51.100.' || (cast(random() * 250 as int) + 1) || '.' || cast(random() * 200 as int) as client, random() < 0.33 as page from range({thousands * 1000}))");
            Run($"insert into hourly (hour, host, own, {sums}) select date_trunc('hour', ts), host, false, count(*), count(*) filter (where page), sum(bytes), count(*) filter (where status < 300), count(*) filter (where status >= 300 and status < 400), count(*) filter (where status >= 400 and status < 500), count(*) filter (where status >= 500), {Buckets("dur")} from requests group by 1, 2");
            // the weeks and months before: hour sums of about a tenth of the traffic, no single requests
            Run($"insert into hourly (hour, host, own, {sums}) select date_trunc('hour', (current_timestamp at time zone 'UTC')::timestamp) - to_hours(h) as hour, 'h' || n || '.example.com', false, r, r / 3, r * 40000, r - r / 30 - r / 14 - r / 20, r / 20, r / 14, r / 30, r / 3, r / 3, r / 6, r / 12, r / 24, r / 48, 0, 0, 0, 0, 0, r - r / 3 * 2 - r / 6 - r / 12 - r / 24 - r / 48 from (select h, n, cast({Math.Max(1, thousands / 40)} * (30 - n) / 3 + 1 as bigint) as r from range(8 * 24, 220 * 24) a(h), range(30) b(n)) where h % 1 = 0");
            return 0;
        });
        var rngTotal = await store.ReadAsync(c => StatsStore.Scalar<long>(c, "select count(*) from requests"));
        var total = (int)rngTotal;
        await store.FoldAsync(90, default);
        var rows = new List<string>();
        foreach (var period in StatsQuery.Periods)
            foreach (var own in new[] { false })
            {
                var times = new List<double>();
                for (var i = 0; i < 6; i++)
                {
                    var sw = Stopwatch.StartNew();
                    var view = await query.ViewAsync(period, null, default, own);
                    sw.Stop();
                    if (i > 0) times.Add(sw.Elapsed.TotalMilliseconds);
                    Assert.NotNull(view);
                }
                times.Sort();
                rows.Add($"{period,-5} all hosts: {times[times.Count / 2],7:F1} ms");
                var one = new List<double>();
                for (var i = 0; i < 6; i++) { var sw = Stopwatch.StartNew(); await query.ViewAsync(period, hosts[0], default, own); sw.Stop(); if (i > 0) one.Add(sw.Elapsed.TotalMilliseconds); }
                one.Sort();
                rows.Add($"{period,-5} one host:  {one[one.Count / 2],7:F1} ms");
            }
        var hostTimes = new List<double>();
        for (var i = 0; i < 6; i++) { var sw = Stopwatch.StartNew(); await query.HostsAsync(default); sw.Stop(); if (i > 0) hostTimes.Add(sw.Elapsed.TotalMilliseconds); }
        hostTimes.Sort();
        rows.Add($"hosts for the picker: {hostTimes[hostTimes.Count / 2],7:F1} ms");
        var sizes = await store.SizesForViewAsync(default);
        var text = $"{total} single requests written, level 1 {sizes.Level1 / 1024} kB, level 2 {sizes.Level2 / 1024} kB, level 3 {sizes.Level3 / 1024} kB\n" + string.Join('\n', rows);
        if (Environment.GetEnvironmentVariable("CADDY_MEASURE_OUT") is { Length: > 0 } file) await File.WriteAllTextAsync(file, text);
        Console.WriteLine(text);
    }
}
