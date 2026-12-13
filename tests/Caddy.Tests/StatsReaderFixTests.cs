using Base.Data;
using Base.Core;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Statistics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The fixes of the review of 13 Dec 2026 to the reader of the access log (R1, R3).</summary>
public sealed class StatsReaderFixTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-srf-" + Guid.NewGuid().ToString("N"));
    public StatsReaderFixTests(TestDb t) { _t = t; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string Line(string ip, string path, int status) =>
        "{\"ts\":" + (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
        + ",\"request\":{\"remote_ip\":\"" + ip + "\",\"host\":\"h\",\"uri\":\"" + path + "\",\"headers\":{\"User-Agent\":[\"Firefox\"]}},\"status\":" + status + "}\n";

    [Fact]
    public async Task A_write_that_fails_does_not_stop_protection_or_the_live_ring_and_the_retry_counts_no_line_twice()   // R1
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate blocks, block_trusted, security_events, log_checkpoints, instance_settings, ddns_jobs, owner_addresses, fixed_addresses, seen_signins", default);
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var settings = new SettingsStore(_t.Db);
        var blocks = new BlockService(_t.Db, settings, clock, NullLogger<BlockService>.Instance) { FilePath = Path.Combine(_dir, "blocklist.txt") };
        var protection = new ProtectionService(_t.Db, blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        var dbFile = Path.Combine(_dir, "stats.duckdb"); var log = Path.Combine(_dir, "access.json");
        using var store = new StatsStore(_t.Db, clock, dbFile);
        var reader = new AccessLogReader(store, protection, settings, clock, NullLogger<AccessLogReader>.Instance) { File = log };

        await File.WriteAllTextAsync(log, Line("198.51.100.9", "/", 200), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // the file and its tables exist now
        Assert.Equal(1, reader.Meters.Lines);

        void Sql(string sql) { using var c = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + dbFile); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Sql("alter table requests rename to requests_away");                                   // the next write fails (not for memory)
        await File.AppendAllTextAsync(log, string.Concat(Enumerable.Range(0, 3).Select(_ => Line("198.51.100.50", "/.env", 404))), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // does not throw
        Assert.Equal(4, reader.Recent().Count);                                                // the ring got the lines anyway
        Assert.Equal(1, reader.Meters.Lines);                                                  // the file did not

        Sql("alter table requests_away rename to requests");
        await File.AppendAllTextAsync(log, string.Concat(Enumerable.Range(0, 2).Select(_ => Line("198.51.100.50", "/.env", 404))), TestContext.Current.CancellationToken);
        await reader.CycleAsync(TestContext.Current.CancellationToken);                       // the retry: the same 3 lines and 2 new ones
        Assert.Equal(6, reader.Recent().Count);                                                // once each
        Assert.Equal(6, reader.Meters.Lines);
        var hit = Assert.Single(await protection.EvaluateAsync(TestContext.Current.CancellationToken));
        Assert.Equal(5, hit.Hits.Single(h => h.Rule == "scanner").A);                          // five scanner requests, not eight
    }

    [Theory]
    [InlineData("""{"ts":"x","request":{"remote_ip":5,"host":"a"},"status":200}""")]
    [InlineData("""{"ts":1e300,"request":{"remote_ip":"198.51.100.1","host":"a"},"status":200}""")]
    public void A_line_with_a_field_of_the_wrong_kind_or_a_time_out_of_range_is_nothing_and_not_an_exception(string line) => Assert.Null(AccessLine.TryParse(line));

    [Fact]
    public void The_smallest_batch_holds_two_lines_of_the_limit_so_a_long_line_still_passes_after_halving()   // R3
    {
        Assert.True(AccessLogReader.MinBatch >= 2 * LogTail.MaxLine);
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "long.json");
        File.WriteAllText(file, Line("198.51.100.9", "/" + new string('a', 40 << 10), 200));   // a line of 40 KiB, under the limit of 64 KiB
        var r = LogTail.Read(file, null, null, AccessLogReader.MinBatch);
        Assert.Single(r.Lines); Assert.Equal(0, r.Skipped); Assert.True(r.Checkpoint.Offset > 40 << 10);
    }

    private static AccessEvent Ev(string host) => new(DateTimeOffset.UtcNow, "198.51.100.1", host, "GET", "/", "/", 200, 1, 1, "Mozilla/5.0", "text/html");

    [Fact]
    public async Task Made_up_hosts_deep_under_an_owned_domain_fold_into_other_and_only_real_route_hosts_are_rows()   // R2
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        var d = Guid.NewGuid();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, d);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port) values ($1, $2, 'app', '/', 'proxy', 'up', 80), ($3, $2, '*.os', '/', 'proxy', 'up', 80), ($4, $2, '', '/', 'proxy', 'up', 80)", default, Guid.NewGuid(), d, Guid.NewGuid(), Guid.NewGuid());
        using var store = new StatsStore(_t.Db, new ManualTime(DateTimeOffset.UtcNow), Path.Combine(_dir, "stats.duckdb"));
        var random = Enumerable.Range(0, 50).Select(i => Ev($"r{i}.deep{i}.example.com")).ToList();
        await store.WriteAsync([.. random, Ev("app.example.com"), Ev("example.com"), Ev("x.os.example.com"), Ev("y.os.example.com"), Ev("os.example.com"), Ev("a.b.os.example.com"), Ev("other.example.com")], new TailCheckpoint([1], 1, 10), true, default);
        var hosts = await store.ReadAsync(c => StatsStore.Query(c, "select distinct host from hourly order by 1", r => r.GetString(0)));
        Assert.Equal(["app.example.com", "example.com", "other", "x.os.example.com", "y.os.example.com"], hosts);
        Assert.Equal("app.example.com", store.HostFor("app.example.com")); Assert.Equal("other", store.HostFor("r1.deep1.example.com"));
    }

    [Fact]
    public void Loading_today_from_the_file_caps_the_hosts_like_adding_does()   // R2
    {
        var v = new long[StatsStore.SumColumns.Length]; v[0] = 1;
        var c = new TodayCounters(TimeProvider.System); var hour = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        c.Load(Enumerable.Range(0, TodayCounters.MaxHosts + 10).Select(i => (hour, $"h{i}.example.com", (long[])v.Clone())).ToList());
        Assert.Equal(TodayCounters.MaxHosts + 1, c.Hosts().Count);
        Assert.Equal(10, c.Snapshot(StatsStore.OtherHost).Requests);
    }

    [Fact]
    public async Task The_maintenance_makes_the_top_lists_before_it_deletes_old_requests()   // R6
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        await _t.Db.ExecAsync("truncate instance_settings", default);
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var d = Guid.NewGuid();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, d);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port) values ($1, $2, 'app', '/', 'proxy', 'up', 80)", default, Guid.NewGuid(), d);
        using var store = new StatsStore(_t.Db, clock, Path.Combine(_dir, "stats.duckdb"));
        var then = clock.GetUtcNow().AddDays(-5);
        await store.WriteAsync([Ev("app.example.com") with { At = then }, Ev("app.example.com") with { At = then }], new TailCheckpoint([1], 1, 10), true, default);
        Assert.Equal(0, await store.ReadAsync(c => StatsStore.Scalar<long>(c, "select count(*) from daily_top")));   // no list yet
        clock.Advance(TimeSpan.FromDays(3));                                                   // the day is now older than level 1 keeps
        await new StatsMaintenance(store, new SettingsStore(_t.Db), clock, NullLogger<StatsMaintenance>.Instance).RunAsync(default);
        Assert.Equal(0, await store.ReadAsync(c => StatsStore.Scalar<long>(c, "select count(*) from requests")));   // the requests are gone
        Assert.True(await store.ReadAsync(c => StatsStore.Scalar<long>(c, "select count(*) from daily_top where kind = 1")) > 0);   // the lists were made first
    }

    [Fact]
    public async Task On_a_long_period_with_a_host_the_service_gives_no_clients_because_the_daily_lists_are_not_per_host()   // R5
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var d = Guid.NewGuid();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, d);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port) values ($1, $2, '*', '/', 'proxy', 'up', 80)", default, Guid.NewGuid(), d);
        using var store = new StatsStore(_t.Db, clock, Path.Combine(_dir, "stats.duckdb"));
        var day = clock.GetUtcNow().AddDays(-2);
        await store.WriteAsync([Ev("a.example.com") with { At = day, Client = "198.51.100.1" }, Ev("b.example.com") with { At = day, Client = "198.51.100.2" }], new TailCheckpoint([1], 1, 10), true, default);
        await store.MakeTopListsAsync(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), default);
        var query = new StatsQuery(store, clock);
        var all = (await query.ViewAsync("30d", null, default))!;
        Assert.Equal("daily", all.TopSource); Assert.Equal(2, all.Clients.Count);
        var one = (await query.ViewAsync("30d", "a.example.com", default))!;
        Assert.Equal("daily", one.TopSource); Assert.Empty(one.Clients);                        // not the clients of every host
        Assert.Equal(1, one.Totals.Requests);
    }
}

internal static class StatsKit
{
    /// <summary>A domain with a route for the apex and one for every name of one label (what the statistics take as the hosts of the app).</summary>
    public static async Task<Guid> DomainWithRoutesAsync(this AppKit kit, string name)
    {
        var d = await kit.DomainAsync(name);
        await kit.RouteAsync(d, ""); await kit.RouteAsync(d, "*");
        return d;
    }
}
