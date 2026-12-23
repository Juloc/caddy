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

/// <summary>The writer, the levels and the ceiling against a real DuckDB file (the host names of the app's data come from PostgreSQL): what is kept, what is summed, what goes when.</summary>
public sealed class StatsStoreTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-st-" + Guid.NewGuid().ToString("N"));
    private StatsStore _store = null!; private StatsQuery _query = null!;
    private static readonly TailCheckpoint Cp = new([1, 2, 3], 3, 100);

    public StatsStoreTests(TestDb t) { _t = t; }
    public void Dispose() { _store?.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate domains, dns_providers cascade", default);
        var domain = Guid.NewGuid();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, enabled) values ($1, 'example.com', 'single', true, 'http', true)", default, domain);
        // the hosts of the tests are the routes: the apex and every name of one label ("*"); a deeper made-up name is "other"
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, upstream_host, upstream_port) values ($1, $2, '', '/', 'proxy', 'up', 80), ($3, $2, '*', '/', 'proxy', 'up', 80)", default, Guid.NewGuid(), domain, Guid.NewGuid());
        Open();
    }

    private void Open() { _store?.Dispose(); _store = new StatsStore(_t.Db, _clock, Path.Combine(_dir, "stats.duckdb")); _query = new StatsQuery(_store, _clock); }

    private AccessEvent Ev(string host = "a.example.com", string path = "/p/*", int status = 200, int ms = 10, DateTimeOffset? at = null, string client = "198.51.100.1", long bytes = 1000, string type = "text/html", string method = "GET") =>
        new(at ?? _clock.GetUtcNow(), client, host, method, path, path, status, bytes, ms, "Mozilla/5.0", type);

    private Task<long> Count(string sql) => _store.ReadAsync(c => StatsStore.Scalar<long>(c, sql));

    [Fact]
    public async Task A_cycle_writes_single_requests_the_hour_sums_and_the_checkpoint_together()
    {
        await Setup();
        var rows = await _store.WriteAsync([Ev(), Ev(status: 404, ms: 600, type: "text/plain"), Ev(host: "b.example.com", status: 500, ms: 20000), Ev(path: "/api/x", type: "application/json")], Cp, true, default);
        Assert.Equal(4, rows);
        Assert.Equal(4, await Count("select count(*) from requests"));
        Assert.Equal(2, await Count("select count(*) from hourly"));                         // two hosts, one hour
        Assert.Equal(3, await Count("select requests from hourly where host = 'a.example.com'"));
        Assert.Equal(1, await Count("select page_views from hourly where host = 'a.example.com'"));
        Assert.Equal(2, await Count("select s2 from hourly where host = 'a.example.com'")); Assert.Equal(1, await Count("select s4 from hourly where host = 'a.example.com'")); Assert.Equal(1, await Count("select s5 from hourly where host = 'b.example.com'"));
        Assert.Equal(100, (await _store.CheckpointAsync())!.Offset);
        await _store.WriteAsync([Ev()], Cp with { Offset = 200 }, true, default);                  // the next cycle adds to the same hour
        Assert.Equal(4, await Count("select requests from hourly where host = 'a.example.com'"));
        Assert.Equal(200, (await _store.CheckpointAsync())!.Offset);
    }

    [Fact]
    public async Task A_cycle_that_fails_leaves_neither_rows_nor_a_moved_checkpoint_and_a_restart_finds_what_was_committed()
    {
        await Setup();
        await _store.WriteAsync([Ev(), Ev()], Cp, true, default);
        // a cycle that dies half way: the transaction is rolled back with its rows, its sums and its checkpoint
        var bad = Ev() with { Method = null! };                                                   // the appender refuses a null text
        await Assert.ThrowsAnyAsync<Exception>(() => _store.WriteAsync([Ev(), Ev(), bad], Cp with { Offset = 999 }, true, default));
        Assert.Equal(2, await Count("select count(*) from requests")); Assert.Equal(2, await Count("select sum(requests) from hourly"));
        Assert.Equal(100, (await _store.CheckpointAsync())!.Offset);
        // after a restart (the file opened again) the committed cycle is all there is, with its position and the hash in it
        Open();
        var cp = (await _store.CheckpointAsync())!;
        Assert.Equal((100L, 3), (cp.Offset, cp.HeadLen)); Assert.Equal(new byte[] { 1, 2, 3 }, cp.HeadHash);
        Assert.Equal(2, await Count("select count(*) from requests"));
    }

    [Fact]
    public async Task A_line_older_than_the_window_only_counts_in_the_sums()
    {
        await Setup();
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-10)), Ev(at: _clock.GetUtcNow().AddDays(-2)), Ev()], Cp, true, default);
        Assert.Equal(2, await Count("select count(*) from requests"));                         // the ten-day-old line is not a single request any more
        Assert.Equal(3, await Count("select sum(requests) from hourly"));                     // but it is counted
        Assert.Equal(2, (await _store.SizesAsync(default)).Level1Days);
    }

    [Fact]
    public async Task Level_one_is_off_when_asked_and_the_sums_go_on()
    {
        await Setup();
        await _store.WriteAsync([Ev(), Ev()], Cp, level1: false, default);
        Assert.Equal(0, await Count("select count(*) from requests")); Assert.Equal(2, await Count("select sum(requests) from hourly"));
    }

    [Fact]
    public async Task Old_days_are_dropped_whole_and_the_addresses_in_them_go_with_them()
    {
        await Setup();
        await _store.WriteAsync([Ev(client: "198.51.100.5")], Cp, true, default);
        _clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, await _store.DropOldDaysAsync(default));
        Assert.Equal(0, await Count("select count(*) from requests"));
        Assert.Equal(0, await Count("select count(*) from requests where client = '198.51.100.5'"));   // a client address must not outlive its rows
        Assert.Equal(1, await Count("select sum(requests) from hourly"));                     // the sums stay
        Assert.Equal(0, await _store.DropOldDaysAsync(default));
    }

    [Fact]
    public async Task Over_the_ceiling_the_oldest_days_of_level_one_go_first_and_never_today_and_the_sums_stay_exact()
    {
        await Setup();
        for (var d = 5; d >= 0; d--) await _store.WriteAsync(Enumerable.Range(0, 3000).Select(i => Ev(at: _clock.GetUtcNow().AddDays(-d).AddSeconds(i), path: "/p/" + (i % 500), client: "198.51.100." + (i % 200))).ToList(), Cp, true, default);
        var before = await _store.SizesAsync(default);
        Assert.Equal(6, before.Level1Days); Assert.True(before.Level1 > 0);
        var (dropped, _) = await _store.EnforceCeilingAsync(before.Level1 / 2, foldDue: false, default);       // level 1 alone is over 70 % of this ceiling
        Assert.True(dropped >= 1);
        var left = await _store.SizesAsync(default);
        Assert.True(left.Level1Days >= 1 && left.Level1Days < 6);
        Assert.True(await Count($"select count(*) from requests where ts >= '{_clock.GetUtcNow():yyyy-MM-dd} 00:00:00'") > 0);   // today's day is still there
        Assert.Equal(18000, await Count("select sum(requests) from hourly"));
        // the oldest day went first
        Assert.Equal(0, await Count($"select count(*) from requests where ts < '{_clock.GetUtcNow().AddDays(-5):yyyy-MM-dd} 23:59:59'"));   // the oldest day went
    }

    [Fact]
    public async Task Hour_sums_older_than_ninety_days_become_day_sums_exactly_and_top_lists_exist_for_finished_days()
    {
        await Setup();
        var old = _clock.GetUtcNow().AddDays(-100);
        await _store.WriteAsync([Ev(at: old, ms: 30), Ev(at: old.AddHours(1), status: 500, ms: 700), Ev(at: old.AddHours(2), host: "b.example.com")], Cp, true, default);   // level 2 only (too old for level 1)
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot", ms: 900), Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot", ms: 10), Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/cold")], Cp, true, default);
        var hours = await Count("select sum(requests) from hourly");
        var folded = await _store.FoldAsync(90, default);
        Assert.True(folded >= 1);
        Assert.Equal(hours, await Count("select coalesce(sum(requests),0) from hourly") + await Count("select sum(requests) from daily"));   // nothing lost, nothing counted twice
        Assert.Equal(0, await Count("select count(*) from hourly where hour < '2026-08-01'"));
        Assert.Equal(("/hot", 2L), (await _store.ReadAsync(c => StatsStore.Query(c, "select key, requests from daily_top where kind = 1 and rank = 1 and no_own = false and no_blocked = false", r => (r.GetString(0), r.GetInt64(1))))).Single());
        Assert.Equal("/hot", await _store.ReadAsync(c => StatsStore.Scalar<string>(c, "select key from daily_top where kind = 2 and rank = 1 and no_own = false and no_blocked = false")));   // the slowest
    }

    [Fact]
    public async Task The_view_gives_totals_a_series_the_hosts_the_top_lists_and_a_host_can_be_asked_alone()
    {
        await Setup();
        await _store.WriteAsync([Ev(ms: 20), Ev(ms: 20, status: 404, path: "/gone"), Ev(host: "b.example.com", status: 500, ms: 700, path: "/p/*"), Ev(path: "/a", type: "application/json")], Cp, true, default);
        var v = (await _query.ViewAsync("24h", null, default))!;
        Assert.Equal((4L, 1L, 1L, 1L), (v.Totals.Requests, v.Totals.PageViews, v.Totals.S4, v.Totals.S5));
        Assert.Equal(0.25, v.Totals.ErrorRate); Assert.Equal(25, v.Totals.P50Ms);
        Assert.Equal(["a.example.com", "b.example.com"], v.Hosts.Select(h => h.Host).Order().ToArray());
        Assert.Equal(4, v.Paths.Count); Assert.Contains(v.Paths, p => p is { Key: "/p/*", Host: "b.example.com", Requests: 1 });          // a path comes with its host: the same path of two hosts is two lines
        Assert.Equal(700, v.Slowest[0].Millis); Assert.Equal("requests", v.TopSource); Assert.Equal("hour", v.Granularity);
        Assert.Equal(4L, v.Series.Sum(p => p.Requests));                                         // the series holds all four
        Assert.Equal("198.51.100.1", v.Clients[0].Key); Assert.Equal(4, v.Clients[0].Requests);
        var one = (await _query.ViewAsync("24h", "b.example.com", default))!;
        Assert.Equal(1, one.Totals.Requests); Assert.Single(one.Hosts);
        Assert.Equal(0, (await _query.ViewAsync("24h", "nobody.example.com", default))!.Totals.Requests);
        Assert.Null(await _query.ViewAsync("2h", null, default));
        var month = (await _query.ViewAsync("30d", null, default))!;
        Assert.Equal(4, month.Totals.Requests); Assert.Equal("day", month.Granularity); Assert.Equal("daily", month.TopSource);
        Assert.Equal(["a.example.com", "b.example.com"], (await _query.HostsAsync(default)).ToArray());
    }

    [Fact]
    public async Task A_view_over_days_adds_the_hour_sums_and_the_day_sums_without_overlap_and_the_top_lists_of_the_days()
    {
        await Setup();
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-100), ms: 30), Ev(at: _clock.GetUtcNow().AddDays(-3), path: "/hot", ms: 900), Ev(at: _clock.GetUtcNow().AddDays(-2), path: "/hot")], Cp, true, default);
        await _store.FoldAsync(90, default);                                                         // the old one is a day sum, the other two stay hour sums; the top lists of the finished days exist
        var all = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(3, all.Totals.Requests); Assert.Null(all.Previous); Assert.Equal(3, all.Series.Count(p => p.Requests > 0));
        var d90 = (await _query.ViewAsync("90d", null, default))!;
        Assert.Equal(2, d90.Totals.Requests); Assert.Equal("/hot", d90.Paths[0].Key); Assert.Equal(900, d90.Slowest[0].Millis);
        var year = (await _query.ViewAsync("365d", null, default))!;
        Assert.Equal(3, year.Totals.Requests);
    }

    [Fact]
    public async Task The_write_connection_is_open_only_while_there_is_work_and_nothing_is_lost_by_closing_it()
    {
        await Setup();
        Assert.False(_store.IsOpen);                                                               // nothing was asked yet: DuckDB is not loaded
        await _store.WriteAsync([Ev(), Ev()], Cp, true, default);
        Assert.True(_store.IsOpen);
        await _store.CloseIfIdleAsync(); Assert.True(_store.IsOpen);                               // not idle long enough
        _clock.Advance(TimeSpan.FromSeconds(46));
        await _store.CloseIfIdleAsync(); Assert.False(_store.IsOpen);
        Assert.Equal(2, (await _query.ViewAsync("24h", null, default))!.Totals.Requests);          // a read opens its own connection and closes it
        Assert.False(_store.IsOpen);
        Assert.True((await _store.SizesForViewAsync(default)).Level1Days >= 1);                        // looking at the sizes (the reader line, polled by a page) does not open the writer
        Assert.False(_store.IsOpen);
        Assert.Equal(100, (await _store.CheckpointAsync())!.Offset);                               // the writer opens again, the file has all of it
        await _store.WriteAsync([Ev()], Cp with { Offset = 150 }, true, default);
        Assert.Equal(3, await Count("select count(*) from requests"));
    }

    [Fact]
    public async Task Queries_on_read_connections_run_while_the_one_writer_writes_and_see_whole_cycles_only()
    {
        await Setup();
        var writing = Task.Run(async () => { for (var i = 1; i <= 30; i++) await _store.WriteAsync(Enumerable.Range(0, 100).Select(_ => Ev()).ToList(), Cp with { Offset = i }, true, default); });
        var seen = new List<long>();
        while (!writing.IsCompleted) { seen.Add((await _query.ViewAsync("24h", null, default))!.Totals.Requests); await Task.Delay(5); }
        await writing;
        Assert.All(seen, n => Assert.Equal(0, n % 100));                                           // a cycle is seen whole or not at all
        Assert.Equal(3000, (await _query.ViewAsync("24h", null, default))!.Totals.Requests);
    }

    [Fact]
    public async Task A_host_that_is_not_in_the_data_of_the_app_is_one_other_bucket_and_creates_no_rows_of_its_own()
    {
        await Setup();
        await _store.WriteAsync([Ev(host: "a.example.com"), Ev(host: "example.com"), Ev(host: "evil1.attacker.test"), Ev(host: "evil2.attacker.test"), Ev(host: "203.0.113.5"), Ev(host: "notexample.com")], Cp, true, default);
        Assert.Equal(["a.example.com", "example.com", "other"], (await _query.HostsAsync(default)).ToArray());
        Assert.Equal(4, await Count("select requests from hourly where host = 'other'"));
    }

    [Fact]
    public async Task Requests_from_the_owners_addresses_are_told_apart_when_they_are_read_and_can_be_left_out_on_every_level()
    {
        await Setup();
        await _t.Db.ExecAsync("truncate owner_addresses, sessions, users cascade", default);
        var user = Ids.New();
        await _t.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values ($1, 'me', 'x', 'x', true, $2, 'active')", default, user, new[] { "admin" });
        await _t.Db.ExecAsync("insert into sessions (id, hash, user_id, created_at, last_seen, rotated_at, ip, form_token) values ($1, $2, $3, now(), now(), now(), '203.0.113.9', $4)", default, Ids.New(), Ids.Token(8), user, Ids.Token(32));
        await _t.Db.ExecAsync("insert into owner_addresses (key, last_seen) values ('192.0.2.7', now()), ('2001:db8:0:1::/64', now())", default);
        var events = await _store.ClassifyAsync([Ev(client: "192.0.2.7"), Ev(client: "203.0.113.9", path: "/mine"), Ev(client: "2001:db8:0:1:aaaa::5", path: "/v6"), Ev(client: "198.51.100.1", path: "/theirs"), Ev(client: "198.51.100.2", path: "/theirs")], default);
        Assert.Equal([true, true, true, false, false], events.Select(e => e.Own).ToArray());      // a protection address, a signed-in device, an IPv6 address inside a known /64, and two strangers
        await _store.WriteAsync(events, Cp, true, default);
        Assert.Equal(5, (await _query.ViewAsync("24h", null, default))!.Totals.Requests);                              // shown: everything
        var hidden = (await _query.ViewAsync("24h", null, default, hideOwn: true))!;
        Assert.Equal(2, hidden.Totals.Requests); Assert.Equal(2, hidden.Series.Sum(p => p.Requests)); Assert.Equal(2, hidden.Hosts.Sum(x => x.Requests));
        Assert.Equal(["/theirs"], hidden.Paths.Select(p => p.Key).ToArray()); Assert.DoesNotContain(hidden.Clients, c => c.Key is "192.0.2.7" or "203.0.113.9"); Assert.Equal(2, hidden.Clients.Count);
        Assert.Equal(4, (await _query.ViewAsync("24h", "a.example.com", default))!.Paths.Count);
        // after the fold the finished days have both lists, and the sums keep the two apart
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-100), client: "192.0.2.7") with { Own = true }, Ev(at: _clock.GetUtcNow().AddDays(-100))], Cp, true, default);
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot") with { Own = true }, Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/hot") with { Own = true }, Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/cold")], Cp, true, default);
        await _store.FoldAsync(90, default);
        var all = (await _query.ViewAsync("all", null, default))!; var noOwn = (await _query.ViewAsync("all", null, default, hideOwn: true))!;
        Assert.Equal(10, all.Totals.Requests); Assert.Equal(4, noOwn.Totals.Requests);
        var month = (await _query.ViewAsync("30d", null, default, hideOwn: true))!;
        Assert.Equal(["/cold"], month.Paths.Select(p => p.Key).ToArray());                                                    // yesterday's list without the owner's: the two own requests of /hot are not in it
        Assert.Contains((await _query.ViewAsync("30d", null, default))!.Paths, p => p.Key == "/hot" && p.Requests == 2);
    }

    [Fact]
    public async Task A_top_path_comes_with_its_host_on_every_level_and_a_host_can_be_asked_alone()
    {
        await Setup();
        await _store.WriteAsync([Ev(path: "/x"), Ev(path: "/x"), Ev(host: "b.example.com", path: "/x"), Ev(host: "b.example.com", path: "/y", ms: 900)], Cp, true, default);
        var v = (await _query.ViewAsync("24h", null, default))!;
        Assert.Equal([("a.example.com", "/x", 2L), ("b.example.com", "/x", 1L), ("b.example.com", "/y", 1L)], v.Paths.Select(p => (p.Host, p.Key, p.Requests)).ToArray());   // the same path of two hosts is two lines
        Assert.Equal(("b.example.com", "/y"), (v.Slowest[0].Host, v.Slowest[0].Key));
        Assert.Equal([("b.example.com", "/x"), ("b.example.com", "/y")], (await _query.ViewAsync("24h", "b.example.com", default))!.Paths.Select(p => (p.Host, p.Key)).Order().ToArray());
        await _store.WriteAsync([Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/old"), Ev(at: _clock.GetUtcNow().AddDays(-1), path: "/old"), Ev(at: _clock.GetUtcNow().AddDays(-1), host: "b.example.com", path: "/old")], Cp, true, default);
        await _store.FoldAsync(90, default);
        var month = (await _query.ViewAsync("30d", null, default))!;
        Assert.Equal(("a.example.com", "/old", 2L), (month.Paths[0].Host, month.Paths[0].Key, month.Paths[0].Requests));
        Assert.Equal(["b.example.com"], (await _query.ViewAsync("30d", "b.example.com", default))!.Paths.Select(p => p.Host).Distinct().ToArray());
    }

    [Fact]
    public async Task A_blocked_request_is_a_type_of_its_own_out_of_the_client_errors_and_can_be_hidden_in_the_numbers_and_the_lists_on_every_level()
    {
        await Setup();
        var now = _clock.GetUtcNow();
        AccessEvent Refused(string marker, string path, DateTimeOffset? at = null, bool own = false) => Ev(status: marker == "rate" ? 429 : 403, path: path, type: "text/plain", at: at, client: "203.0.113.7") with { Refused = marker, Own = own };
        // today: two answered, one 404 (a real client error), one 500, and four refusals of the proxy (rate, block, list, country)
        await _store.WriteAsync([Ev(path: "/ok"), Ev(path: "/ok"), Ev(status: 404, path: "/gone", type: "text/plain"), Ev(status: 500, path: "/boom", type: "text/plain"),
            Refused("rate", "/r"), Refused("block", "/b"), Refused("list", "/l"), Refused("country", "/c")], Cp, true, default);
        var v = (await _query.ViewAsync("24h", null, default))!;
        Assert.Equal(8, v.Totals.Requests); Assert.Equal(4, v.Totals.Blocked); Assert.Equal(1, v.Totals.S4); Assert.Equal(1, v.Totals.S5); Assert.Equal(2, v.Totals.S2);
        Assert.Equal(v.Totals.Requests, v.Totals.S2 + v.Totals.S3 + v.Totals.S4 + v.Totals.S5 + v.Totals.Blocked);          // the types add up
        Assert.Equal(4, v.Series.Sum(p => p.Blocked)); Assert.Equal(1, v.Series.Sum(p => p.S4)); Assert.Equal(1, v.Series.Sum(p => p.Errors)); Assert.Equal(0.125, v.Totals.ErrorRate);   // the blocked are not errors of the apps
        var hidden = (await _query.ViewAsync("24h", null, default, hideBlocked: true))!;
        Assert.Equal(4, hidden.Totals.Requests); Assert.Equal(0, hidden.Totals.Blocked); Assert.Equal(4, hidden.Series.Sum(p => p.Requests)); Assert.Equal(4, hidden.Hosts.Sum(h => h.Requests));
        Assert.DoesNotContain(hidden.Paths, p => p.Key is "/r" or "/b" or "/l" or "/c"); Assert.Equal(3, hidden.Paths.Count); Assert.DoesNotContain(hidden.Clients, c => c.Key == "203.0.113.7");
        Assert.Contains(v.Paths, p => p.Key == "/l"); Assert.Contains(v.Clients, c => c.Key == "203.0.113.7");
        // both switches together: the owner's refused request goes with either
        await _store.WriteAsync([Refused("list", "/own-refused", own: true)], Cp, true, default);
        Assert.Equal(4, (await _query.ViewAsync("24h", null, default, hideOwn: true, hideBlocked: true))!.Totals.Requests);
        Assert.Equal(8, (await _query.ViewAsync("24h", null, default, hideOwn: true))!.Totals.Requests);
        Assert.Equal(9, (await _query.ViewAsync("24h", null, default, hideBlocked: false))!.Totals.Requests);
        // the finished days: the fold keeps blocked apart, and a day's top lists exist without the blocked too
        await _store.WriteAsync([Ev(at: now.AddDays(-100), path: "/old"), Refused("list", "/old-refused", now.AddDays(-100))], Cp, true, default);
        await _store.WriteAsync([Ev(at: now.AddDays(-1), path: "/hot"), Ev(at: now.AddDays(-1), path: "/hot"), Refused("list", "/loud", now.AddDays(-1)), Refused("list", "/loud", now.AddDays(-1)), Refused("list", "/loud", now.AddDays(-1))], Cp, true, default);
        await _store.FoldAsync(90, default);
        var all = (await _query.ViewAsync("all", null, default))!; var noBlocked = (await _query.ViewAsync("all", null, default, hideBlocked: true))!;
        Assert.Equal(9 + 2 + 5, all.Totals.Requests); Assert.Equal(5 + 1 + 3, all.Totals.Blocked);                      // today (five refused, one of them the owner's), the old day, yesterday
        Assert.Equal(all.Totals.Requests - all.Totals.Blocked, noBlocked.Totals.Requests);
        var month = (await _query.ViewAsync("30d", null, default, hideBlocked: true))!; var monthAll = (await _query.ViewAsync("30d", null, default))!;
        Assert.Contains(monthAll.Paths, p => p.Key == "/loud" && p.Requests == 3); Assert.DoesNotContain(month.Paths, p => p.Key == "/loud"); Assert.Contains(month.Paths, p => p.Key == "/hot" && p.Requests == 2);
        Assert.Equal(1, await Count("select count(*) from requests where refused = 'country'"));
    }

    [Fact]
    public async Task A_file_of_the_shape_before_the_marker_changes_once_in_place_and_keeps_every_number_its_lists_and_its_requests()
    {
        await Setup();
        var file = Path.Combine(_dir, "own-shape.duckdb"); Directory.CreateDirectory(_dir);
        using (var c = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + file))
        {
            c.Open();
            var sums = string.Join(", ", StatsStore.SumColumns.Select(x => x + " bigint not null default 0"));
            // the shape of 0.x after milestone 8: own in the keys of the sums, no_own in the key of the top lists, no marker
            StatsStore.Exec(c, "create table requests (ts timestamp not null, host varchar not null, status smallint not null, method varchar not null, bytes bigint not null, dur integer not null, path varchar not null, client varchar not null, uaclass smallint not null, page boolean not null, own boolean default false)");
            StatsStore.Exec(c, $"create table hourly (hour timestamp not null, host varchar not null, own boolean not null default false, {sums}, primary key (hour, host, own))");
            StatsStore.Exec(c, $"create table daily (day date not null, host varchar not null, own boolean not null default false, {sums}, primary key (day, host, own))");
            StatsStore.Exec(c, "create table daily_top (day date not null, kind smallint not null, no_own boolean not null default false, rank smallint not null, key varchar not null, host varchar not null default '', requests bigint not null, bytes bigint not null, millis integer not null, primary key (day, kind, no_own, rank))");
            StatsStore.Exec(c, "create table meta (key varchar primary key, value varchar not null)");
            StatsStore.Exec(c, "create table checkpoint (source varchar primary key, head_hash varchar not null, head_len integer not null, byte_offset bigint not null)");
            StatsStore.Exec(c, "insert into requests values ('2026-11-24 10:00:00', 'a.example.com', 403, 'GET', 5, 5, '/p', '198.51.100.1', 1, false, false)");
            StatsStore.Exec(c, "insert into hourly (hour, host, own, requests, s4) values ('2026-11-25 11:00:00', 'a.example.com', false, 7, 2), ('2026-11-25 11:00:00', 'a.example.com', true, 3, 0)");
            StatsStore.Exec(c, "insert into daily (day, host, own, requests) values ('2026-01-01', 'a.example.com', false, 9)");
            StatsStore.Exec(c, "insert into daily_top values ('2026-01-01', 1, false, 1, '/old', '', 9, 90, 0), ('2026-01-01', 1, true, 1, '/old', '', 9, 90, 0)");
            StatsStore.Exec(c, "insert into meta values ('own_since', '2026-11-20T00:00:00.0000000Z')");
        }
        _store = new StatsStore(_t.Db, _clock, file); _query = new StatsQuery(_store, _clock);
        var v = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(19, v.Totals.Requests); Assert.Equal(0, v.Totals.Blocked); Assert.Equal(2, v.Totals.S4);               // nothing was marked before: all of it counts as not blocked, the client errors stay
        Assert.Equal(19, (await _query.ViewAsync("all", null, default, hideBlocked: true))!.Totals.Requests);
        Assert.Equal(16, (await _query.ViewAsync("all", null, default, hideOwn: true, hideBlocked: true))!.Totals.Requests);
        Assert.Equal("/old", v.Paths[0].Key); Assert.Equal("/old", (await _query.ViewAsync("all", null, default, hideOwn: true, hideBlocked: true))!.Paths[0].Key);   // an old list counts for all four views
        Assert.Equal("/old", (await _query.ViewAsync("all", null, default, hideBlocked: true))!.Paths[0].Key);
        Assert.NotNull(v.BlockedSince); Assert.Equal("2026-11-20T00:00:00.0000000Z", v.OwnSince);                         // the old marker is not overwritten
        Assert.Equal(1, await Count("select count(*) from requests")); Assert.Equal("", await _store.ReadAsync(c => StatsStore.Scalar<string>(c, "select refused from requests")));
        await _store.WriteAsync([Ev(status: 403, type: "text/plain") with { Refused = "list" }], Cp, true, default);        // the new shape takes a marked request; a second open leaves the file alone
        _store.Dispose(); _store = new StatsStore(_t.Db, _clock, file); _query = new StatsQuery(_store, _clock);
        var again = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(20, again.Totals.Requests); Assert.Equal(1, again.Totals.Blocked); Assert.Equal(2, again.Totals.S4); Assert.Equal(v.BlockedSince, again.BlockedSince);
    }

    [Fact]
    public async Task A_file_of_the_old_shape_is_changed_once_nothing_is_lost_and_the_old_lists_count_for_both_views()
    {
        await Setup();
        var file = Path.Combine(_dir, "old.duckdb"); Directory.CreateDirectory(_dir);
        using (var c = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + file))
        {
            c.Open();
            var sums = string.Join(", ", StatsStore.SumColumns.Select(x => x + " bigint not null default 0"));
            StatsStore.Exec(c, "create table requests (ts timestamp not null, host varchar not null, status smallint not null, method varchar not null, bytes bigint not null, dur integer not null, path varchar not null, client varchar not null, uaclass smallint not null, page boolean not null)");
            StatsStore.Exec(c, $"create table hourly (hour timestamp not null, host varchar not null, {sums}, primary key (hour, host))");
            StatsStore.Exec(c, $"create table daily (day date not null, host varchar not null, {sums}, primary key (day, host))");
            StatsStore.Exec(c, "create table daily_top (day date not null, kind smallint not null, rank smallint not null, key varchar not null, requests bigint not null, bytes bigint not null, millis integer not null, primary key (day, kind, rank))");
            StatsStore.Exec(c, "insert into requests values ('2026-11-24 10:00:00', 'a.example.com', 200, 'GET', 5, 5, '/p', '198.51.100.1', 1, true)");
            StatsStore.Exec(c, "insert into hourly (hour, host, requests) values ('2026-11-25 11:00:00', 'a.example.com', 7)");
            StatsStore.Exec(c, "insert into daily (day, host, requests) values ('2026-01-01', 'a.example.com', 9)");
            StatsStore.Exec(c, "insert into daily_top values ('2026-01-01', 1, 1, '/old', 9, 90, 0)");
        }
        _store = new StatsStore(_t.Db, _clock, file); _query = new StatsQuery(_store, _clock);
        var v = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(16, v.Totals.Requests); Assert.Equal(16, (await _query.ViewAsync("all", null, default, hideOwn: true))!.Totals.Requests);     // before the change nothing was told apart: all of it counts as not own
        Assert.Equal(("/old", ""), (v.Paths[0].Key, v.Paths[0].Host)); Assert.Equal("/old", (await _query.ViewAsync("all", null, default, hideOwn: true))!.Paths[0].Key);
        Assert.NotNull(v.OwnSince);
        Assert.Equal(1, await Count("select count(*) from requests")); Assert.False(await _store.ReadAsync(c => StatsStore.Scalar<bool>(c, "select own from requests")));
        await _store.WriteAsync([Ev() with { Own = true }], Cp, true, default);                    // the new shape takes writes; a second open leaves the file alone
        _store.Dispose(); _store = new StatsStore(_t.Db, _clock, file); _query = new StatsQuery(_store, _clock);
        Assert.Equal(17, (await _query.ViewAsync("all", null, default))!.Totals.Requests);
        Assert.Equal(16, (await _query.ViewAsync("all", null, default, hideOwn: true))!.Totals.Requests);
    }

    [Fact]
    public async Task The_statistics_of_the_old_tables_move_into_the_file_once_with_the_checkpoint_and_stay_the_same()
    {
        await Setup();
        // the shape of milestone 5 in PostgreSQL (migration 017 dropped it in this schema, so it is made here the way 012 made it)
        await _t.Db.ExecAsync("create table stat_dict (id serial primary key, kind smallint not null, value text not null, unique (kind, value))", default);
        await _t.Db.ExecAsync($"create table stat_request (at timestamptz not null, host int not null, status smallint not null, method smallint not null, bytes bigint not null, dur int not null, path int not null, client int not null, uaclass smallint not null, page boolean not null)", default);
        var sums = string.Join(", ", StatsStore.SumColumns.Select(c => c + " bigint not null default 0"));
        await _t.Db.ExecAsync($"create table stat_hourly (hour timestamptz not null, host int not null, {sums}, primary key (hour, host))", default);
        await _t.Db.ExecAsync($"create table stat_daily (day date not null, host int not null, {sums}, primary key (day, host))", default);
        await _t.Db.ExecAsync("create table stat_daily_top (day date not null, kind smallint not null, rank smallint not null, key int not null, requests int not null, bytes bigint not null, millis int not null, primary key (day, kind, rank))", default);
        await _t.Db.ExecAsync("create table stat_meta (key text primary key, value text not null)", default);
        await _t.Db.ExecAsync("insert into stat_dict (kind, value) values (1, 'a.example.com'), (2, '/p/*'), (3, '198.51.100.1'), (4, 'GET')", default);
        var at = _clock.GetUtcNow().AddHours(-1);
        await _t.Db.ExecAsync("insert into stat_request values ($1, 1, 200, 4, 500, 12, 2, 3, 1, true), ($1, 1, 404, 4, 100, 30, 2, 3, 0, false)", default, at);
        await _t.Db.ExecAsync("insert into stat_hourly (hour, host, requests, page_views, bytes, s2, s4, l2, l3) values ($1, 1, 2, 1, 600, 1, 1, 1, 1)", default, new DateTimeOffset(at.Year, at.Month, at.Day, at.Hour, 0, 0, TimeSpan.Zero));
        await _t.Db.ExecAsync("insert into stat_daily (day, host, requests, bytes) values ('2026-01-01', 1, 7, 70)", default);
        await _t.Db.ExecAsync("insert into stat_daily_top values ('2026-01-01', 1, 1, 2, 7, 70, 0)", default);
        await _t.Db.ExecAsync("insert into stat_meta values ('gap_at', 'x')", default);
        await _t.Db.ExecAsync("insert into log_checkpoints (source, head_hash, head_len, byte_offset, updated_at) values ('access', $1, 3, 4242, now())", default, new byte[] { 9, 8, 7 });

        var before = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(0, before.Totals.Requests);
        var n = await StatsMover.MoveAsync(_t.Db, _store, default);
        Assert.Equal(5, n);
        var v = (await _query.ViewAsync("all", null, default))!;
        Assert.Equal(9, v.Totals.Requests);                                                         // 2 hour sums + 7 in a day sum
        Assert.Equal("2026-01-01", v.Series.First().At.ToString("yyyy-MM-dd")); Assert.Equal("gap_at x", "gap_at " + v.GapAt);
        Assert.Equal(2, await Count("select count(*) from requests")); Assert.Equal("a.example.com", await _store.ReadAsync(c => StatsStore.Scalar<string>(c, "select host from requests limit 1")));
        var cp = (await _store.CheckpointAsync())!; Assert.Equal(4242, cp.Offset); Assert.Equal(new byte[] { 9, 8, 7 }, cp.HeadHash);
        Assert.Equal(0, await StatsMover.MoveAsync(_t.Db, _store, default));                       // the second time nothing happens: the marker is there
        Assert.Equal(2, await Count("select count(*) from requests"));
    }
}
