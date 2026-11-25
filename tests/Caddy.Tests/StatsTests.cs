using System.Globalization;
using Base.Core;
using Base.Data;
using Caddy.Protection;
using Caddy.Statistics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The pure parts of statistics (TEST-01): the log line, the shortened path, the buckets, the percentile.</summary>
public class StatsPureTests
{
    [Theory]
    [InlineData("", "/")] [InlineData("/", "/")] [InlineData("/a", "/a")] [InlineData("/a/b?x=1", "/a/b")] [InlineData("/a/b/c/d", "/a/b")] [InlineData("/assets/app.js", "/assets/app.js")]
    [InlineData("/item/8f3a9c1e22b4/edit", "/item/*")] [InlineData("/x/12345", "/x/*")] [InlineData("/login?next=/secret", "/login")] [InlineData("/a/", "/a")]
    public void A_path_is_shortened_to_two_segments_without_query_and_identifiers(string uri, string shortened) => Assert.Equal(shortened, AccessLine.Shorten(uri));

    private static string Line(string ts = "1764072000.123", string method = "GET", string host = "App.Example.com:443", string uri = "/p/1?token=secret", int status = 200, string type = "text/html; charset=utf-8", long size = 1234, double dur = 0.0123, string ua = "Mozilla/5.0") =>
        "{\"ts\":" + ts + ",\"request\":{\"remote_ip\":\"198.51.100.1\",\"method\":\"" + method + "\",\"host\":\"" + host + "\",\"uri\":\"" + uri + "\",\"headers\":{\"User-Agent\":[\"" + ua + "\"]}},\"resp_headers\":{\"Content-Type\":[\"" + type + "\"]},\"status\":" + status + ",\"size\":" + size + ",\"duration\":" + dur.ToString(CultureInfo.InvariantCulture) + "}";

    [Fact]
    public void A_line_gives_what_statistics_need_and_keeps_no_query_in_the_short_path()
    {
        var e = AccessLine.TryParse(Line())!;
        Assert.Equal(("app.example.com", "GET", "/p/1", 200, 1234L, 12), (e.Host, e.Method, e.Path, e.Status, e.Bytes, e.DurationMs));
        Assert.DoesNotContain("secret", e.Path); Assert.True(e.IsPageView);
        Assert.Equal("198.51.100.1", e.Client); Assert.Equal(1764072000123, e.At.ToUnixTimeMilliseconds());
    }

    [Theory]
    [InlineData("GET", 200, "text/html", true)] [InlineData("GET", 304, "text/html", true)] [InlineData("GET", 200, "application/json", false)] [InlineData("POST", 200, "text/html", false)]
    [InlineData("GET", 404, "text/html", false)] [InlineData("GET", 200, "text/html; charset=utf-8", true)] [InlineData("GET", 200, "", false)]
    public void A_page_view_is_a_get_answered_ok_with_html(string method, int status, string type, bool view) => Assert.Equal(view, AccessLine.TryParse(Line(method: method, status: status, type: type))!.IsPageView);

    [Fact]
    public void A_line_padded_with_headers_is_counted_from_its_beginning_and_its_end_and_never_hidden()
    {
        var pad = string.Concat(Enumerable.Repeat("\"X-Pad\":[\"" + new string('a', 1000) + "\"],", 100));          // 100 kB of header
        var line = "{\"level\":\"info\",\"ts\":1764072000.5,\"request\":{\"remote_ip\":\"198.51.100.9\",\"method\":\"GET\",\"host\":\"app.example.com:443\",\"uri\":\"/.env\",\"headers\":{" + pad + "\"User-Agent\":[\"x\"]}},\"duration\":0.5,\"size\":77,\"status\":404,\"resp_headers\":{\"Server\":[\"Caddy\"]}}";
        var dir = Path.Combine(Path.GetTempPath(), "caddy-lt-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.json"), line + "\n");
            var r = LogTail.Read(Path.Combine(dir, "a.json"), null);
            Assert.Equal(1, r.Skipped); Assert.Single(r.Lines);
            var e = AccessLine.TryParse(r.Lines[0])!;
            Assert.Equal(("198.51.100.9", "app.example.com", "/.env", 404, 77L, 500), (e.Client, e.Host, e.RawPath, e.Status, e.Bytes, e.DurationMs));
            Assert.Equal("(long line)", e.UserAgent);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("get", "GET")] [InlineData("POST", "POST")] [InlineData("PURGE", "other")] [InlineData("A" , "other")] [InlineData("", "other")]
    public void A_method_is_one_of_a_fixed_list_or_other(string method, string expected) => Assert.Equal(expected, AccessLine.Method(method));

    [Theory]
    [InlineData("not json")] [InlineData("{}")] [InlineData("""{"request":{},"status":200}""")] [InlineData("""{"request":{"remote_ip":"203.0.113.4"}}""")]
    public void A_line_that_is_not_an_access_line_is_nothing(string line) => Assert.Null(AccessLine.TryParse(line));

    [Fact]
    public void Latency_goes_into_twelve_buckets_and_the_percentile_is_the_bound_of_its_bucket()
    {
        Assert.Equal(0, StatsStore.Bucket(5)); Assert.Equal(1, StatsStore.Bucket(6)); Assert.Equal(10, StatsStore.Bucket(10000)); Assert.Equal(11, StatsStore.Bucket(10001));
        var buckets = new long[12]; buckets[2] = 50; buckets[4] = 40; buckets[11] = 10;           // 50 % up to 25 ms, 90 % up to 100 ms, the last 10 % slower than 10 s
        Assert.Equal(25, StatsQuery.Percentile(buckets, 0.5)); Assert.Equal(100, StatsQuery.Percentile(buckets, 0.9)); Assert.Null(StatsQuery.Percentile(buckets, 0.95));
        Assert.Null(StatsQuery.Percentile(new long[12], 0.5));
    }

    [Theory]
    [InlineData("", 0)] [InlineData("Mozilla/5.0 (X11) Firefox", 1)] [InlineData("Googlebot/2.1", 2)] [InlineData("Mozilla/5.0 (compatible; bingbot)", 2)] [InlineData("curl/8.5", 3)] [InlineData("python-requests/2", 3)] [InlineData("weird", 0)]
    public void A_user_agent_is_one_of_four_classes(string ua, int cls) => Assert.Equal((short)cls, StatsStore.UaClass(ua));
}

/// <summary>The writer, the levels and the ceiling against a real database: what is kept, what is summed, what goes when.</summary>
public sealed class StatsStoreTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private StatsStore _store = null!; private StatsQuery _query = null!;
    private static readonly TailCheckpoint Cp = new([1, 2, 3], 3, 100);

    public StatsStoreTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        foreach (var p in await _t.Db.QueryAsync("select inhrelid::regclass::text from pg_inherits where inhparent = 'stat_request'::regclass", r => r.GetString(0), default)) await _t.Db.ExecAsync($"drop table {p}", default);
        await _t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, Guid.NewGuid());
        await _t.Db.ExecAsync("truncate stat_dict, stat_hourly, stat_daily, stat_daily_top, stat_meta, log_checkpoints", default);
        _store = new StatsStore(_t.Db, _clock); _query = new StatsQuery(_t.Db, _store, _clock);
    }

    private AccessEvent Ev(string host = "a.example.com", string path = "/p/*", int status = 200, int ms = 10, DateTimeOffset? at = null, string client = "198.51.100.1", long bytes = 1000, string type = "text/html", string method = "GET") =>
        new(at ?? _clock.GetUtcNow(), client, host, method, path, path, status, bytes, ms, "Mozilla/5.0", type);

    private async Task<long> Count(string sql) => Convert.ToInt64(await _t.Db.ScalarAsync<object>(sql, default));

    [Fact]
    public async Task A_cycle_writes_single_requests_the_hour_sums_and_the_checkpoint_together()
    {
        await Setup();
        var rows = await _store.WriteAsync([Ev(), Ev(status: 404, ms: 600, type: "text/plain"), Ev(host: "b.example.com", status: 500, ms: 20000), Ev(path: "/api/x", type: "application/json")], Cp, true, default);
        Assert.Equal(4, rows);
        Assert.Equal(4, await Count("select count(*) from stat_request"));
        Assert.Equal(2, await Count("select count(*) from stat_hourly"));                         // two hosts, one hour
        Assert.Equal((3L, 1L, 2L, 1L, 0L), await _t.Db.FirstAsync("select sum(requests), sum(page_views), sum(s2), sum(s4), sum(s5) from stat_hourly where host = (select id from stat_dict where value = 'a.example.com')", r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)).ToTuple(), default) is { } t ? (t.Item1, t.Item2, t.Item3, t.Item4, t.Item5) : default);
        Assert.Equal(100, await Count("select byte_offset from log_checkpoints where source = 'access'"));
        await _store.WriteAsync([Ev()], Cp with { Offset = 200 }, true, default);                  // the next cycle adds to the same hour
        Assert.Equal(4, await Count("select requests from stat_hourly where host = (select id from stat_dict where value = 'a.example.com')"));
        Assert.Equal(200, await Count("select byte_offset from log_checkpoints where source = 'access'"));
    }

    [Fact]
    public async Task A_line_older_than_the_window_only_counts_in_the_sums_and_a_day_is_one_partition()
    {
        await Setup();
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-10)), Ev(at: _clock.GetUtcNow().AddDays(-2)), Ev()], Cp, true, default);
        Assert.Equal(2, await Count("select count(*) from stat_request"));                         // the ten-day-old line is not a single request any more
        Assert.Equal(3, await Count("select sum(requests) from stat_hourly"));                     // but it is counted
        Assert.Equal(2, await Count("select count(*) from pg_inherits where inhparent = 'stat_request'::regclass"));
    }

    [Fact]
    public async Task Level_one_is_off_when_asked_and_the_sums_go_on()
    {
        await Setup();
        await _store.WriteAsync([Ev(), Ev()], Cp, level1: false, default);
        Assert.Equal(0, await Count("select count(*) from stat_request")); Assert.Equal(2, await Count("select sum(requests) from stat_hourly"));
    }

    [Fact]
    public async Task Old_days_are_dropped_as_partitions_and_the_addresses_in_them_go_with_them()
    {
        await Setup();
        await _store.WriteAsync([Ev(client: "198.51.100.5")], Cp, true, default);
        _clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, await _store.PartitionsMaintainAsync(default));
        Assert.Equal(0, await Count("select count(*) from stat_request"));
        Assert.Equal(0, await Count("select count(*) from stat_dict where kind = 3"));             // a client address must not outlive its rows
        Assert.Equal(1, await Count("select sum(requests) from stat_hourly"));                     // the sums stay
    }

    [Fact]
    public async Task Over_the_ceiling_the_oldest_days_of_level_one_go_first_and_never_today_and_the_sums_stay_exact()
    {
        await Setup();
        for (var d = 5; d >= 0; d--) await _store.WriteAsync(Enumerable.Range(0, 300).Select(i => Ev(at: _clock.GetUtcNow().AddDays(-d).AddSeconds(i), path: "/p/*", client: "198.51.100." + (i % 200))).ToList(), Cp, true, default);
        var before = await _store.SizesAsync(default);
        Assert.Equal(6, before.Level1Days);
        var (dropped, early) = await _store.EnforceCeilingAsync(before.Level1 / 2, foldDue: false, default);       // level 1 alone is over 70 % of this ceiling
        Assert.True(dropped >= 1);
        var left = await _store.SizesAsync(default);
        Assert.True(left.Level1Days >= 1);
        Assert.True(await Count($"select count(*) from stat_request where at >= '{_clock.GetUtcNow():yyyy-MM-dd} 00:00:00+00'") > 0);   // today's day is still there
        Assert.Equal(1800, await Count("select sum(requests) from stat_hourly"));
    }

    [Fact]
    public async Task Hour_sums_older_than_ninety_days_become_day_sums_exactly_and_top_lists_exist_for_finished_days()
    {
        await Setup();
        var old = _clock.GetUtcNow().AddDays(-100);
        await _store.WriteAsync([Ev(at: old, ms: 30), Ev(at: old.AddHours(1), status: 500, ms: 700), Ev(at: old.AddHours(2), host: "b.example.com")], Cp, true, default);   // level 2 only (too old for level 1)
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot", ms: 900), Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot", ms: 10), Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/cold")], Cp, true, default);
        var hours = await Count("select sum(requests) from stat_hourly");
        var folded = await _store.FoldAsync(90, default);
        Assert.True(folded >= 1);
        Assert.Equal(hours, await Count("select coalesce(sum(requests),0) from stat_hourly") + await Count("select sum(requests) from stat_daily"));   // nothing lost, nothing counted twice
        Assert.Equal(0, await Count("select count(*) from stat_hourly where hour < '2026-08-01'"));
        Assert.Equal(("/hot", 2L), await _t.Db.FirstAsync("select p.value, t.requests from stat_daily_top t join stat_dict p on p.id = t.key where t.kind = 1 and t.rank = 1", r => (r.GetString(0), (long)r.GetInt32(1)).ToTuple(), default) is { } b ? (b.Item1, b.Item2) : default);
        Assert.Equal("/hot", await _t.Db.ScalarAsync<string>("select p.value from stat_daily_top t join stat_dict p on p.id = t.key where t.kind = 2 and t.rank = 1", default));   // the slowest
    }

    [Fact]
    public async Task The_view_gives_totals_a_series_the_hosts_the_top_lists_and_a_host_can_be_asked_alone()
    {
        await Setup();
        await _store.WriteAsync([Ev(ms: 20), Ev(ms: 20, status: 404, path: "/gone"), Ev(host: "b.example.com", status: 500, ms: 700, path: "/p/*"), Ev(path: "/a", type: "application/json")], Cp, true, default);
        var v = (await _query.ViewAsync("24h", null, default))!;
        Assert.Equal((4L, 1L, 1L, 1L), (v.Totals.Requests, v.Totals.PageViews, v.Totals.S4, v.Totals.S5));
        Assert.Equal(0.5, v.Totals.ErrorRate); Assert.Equal(25, v.Totals.P50Ms);
        Assert.Equal(["a.example.com", "b.example.com"], v.Hosts.Select(h => h.Host).Order().ToArray());
        Assert.Equal("/p/*", v.Paths[0].Key); Assert.Equal(2, v.Paths[0].Requests);
        Assert.Equal(700, v.Slowest[0].Millis); Assert.Equal("requests", v.TopSource); Assert.Equal("hour", v.Granularity);
        var one = (await _query.ViewAsync("24h", "b.example.com", default))!;
        Assert.Equal(1, one.Totals.Requests); Assert.Single(one.Hosts);
        Assert.Equal(0, (await _query.ViewAsync("24h", "nobody.example.com", default))!.Totals.Requests);
        Assert.Null(await _query.ViewAsync("2h", null, default));
        var month = (await _query.ViewAsync("30d", null, default))!;
        Assert.Equal(4, month.Totals.Requests); Assert.Equal("day", month.Granularity); Assert.Equal("daily", month.TopSource);
    }

    [Fact]
    public async Task A_host_that_is_not_in_the_data_of_the_app_is_one_other_bucket_and_creates_no_rows_of_its_own()
    {
        await Setup();
        await _store.WriteAsync([Ev(host: "a.example.com"), Ev(host: "example.com"), Ev(host: "evil1.attacker.test"), Ev(host: "evil2.attacker.test"), Ev(host: "203.0.113.5"), Ev(host: "notexample.com")], Cp, true, default);
        Assert.Equal(["a.example.com", "example.com", "other"], (await _t.Db.QueryAsync("select value from stat_dict where kind = 1 order by 1", r => r.GetString(0), default)).ToArray());
        Assert.Equal(4, await Count("select requests from stat_hourly where host = (select id from stat_dict where value = 'other')"));
    }
}
