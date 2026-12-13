using System.IO.Compression;
using System.Net;
using System.Text;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Shield;
using Caddy.Statistics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>What was refused, and by which rule (the owner's decision of 2026-11-30): the marker in the access log and the per-list lookup, pure.</summary>
public class RefusalPureTests
{
    private static string Line(string? marker, string client = "198.51.100.9", int status = 403, string extra = "") =>
        "{\"level\":\"info\",\"ts\":1764072000.5,\"request\":{\"remote_ip\":\"" + client + "\",\"client_ip\":\"" + client + "\",\"method\":\"GET\",\"host\":\"app.example.com\",\"uri\":\"/\",\"headers\":{\"User-Agent\":[\"x\"]}}," +
        "\"duration\":0.001,\"size\":20,\"status\":" + status + ",\"resp_headers\":{" + (marker is null ? "" : "\"X-Caddy-Refused\":[\"" + marker + "\"],") + extra + "\"Content-Type\":[\"text/plain\"]}}";

    [Theory]
    [InlineData("rate", "rate")] [InlineData("block", "block")] [InlineData("list", "list")] [InlineData("country", "country")]
    [InlineData("LIST", null)] [InlineData("other", null)] [InlineData("", null)] [InlineData(null, null)]
    public void The_marker_of_a_refusal_is_one_of_four_words_and_anything_else_is_none(string? header, string? expected) =>
        Assert.Equal(expected, AccessLine.TryParse(Line(header))!.Refused);

    [Fact]
    public void The_marker_is_read_from_a_line_that_was_cut_too_and_a_line_without_one_has_none()
    {
        var pad = string.Concat(Enumerable.Repeat("\"X-Pad\":[\"" + new string('a', 1000) + "\"],", 100));
        var line = "{\"level\":\"info\",\"ts\":1764072000.5,\"request\":{\"remote_ip\":\"198.51.100.9\",\"method\":\"GET\",\"host\":\"app.example.com:443\",\"uri\":\"/x\",\"headers\":{" + pad + "\"User-Agent\":[\"x\"]}},\"duration\":0.5,\"size\":77,\"status\":403,\"resp_headers\":{\"X-Caddy-Refused\":[\"country\"],\"Content-Type\":[\"text/plain\"]}}";
        var dir = Path.Combine(Path.GetTempPath(), "caddy-rf-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.json"), line + "\n");
            var read = LogTail.Read(Path.Combine(dir, "a.json"), null);
            Assert.Equal(1, read.Skipped);
            Assert.Equal("country", AccessLine.TryParse(read.Lines[0])!.Refused);
        }
        finally { Directory.Delete(dir, true); }
        Assert.Null(AccessLine.TryParse(Line(null))!.Refused);
    }

    [Fact]
    public void Refusal_Known_takes_only_the_four_words()
    {
        foreach (var w in Refusal.All) Assert.Equal(w, Refusal.Known(w));
        Assert.Null(Refusal.Known("Rate")); Assert.Null(Refusal.Known(" list")); Assert.Null(Refusal.Known(null));
    }

    private static IpRange R(string cidr) => Nets.ParseNetwork(cidr)!.Value;
    private static ListLookup Lookup(bool dropOn = true, bool fireholOn = true) => new([
        ("drop", dropOn, [R("198.51.100.0/24"), R("2001:db8:1::/48")]),
        ("firehol", fireholOn, [R("198.51.100.128/25"), R("203.0.113.0/24"), R("198.51.100.0/25")]),     // unsorted on purpose
    ]);

    [Fact]
    public void An_address_is_found_in_the_list_that_holds_it_and_in_both_when_both_do()
    {
        var l = Lookup();
        Assert.Equal(["drop"], l.Which(IPAddress.Parse("2001:db8:1::77")));
        Assert.Equal(["firehol"], l.Which(IPAddress.Parse("203.0.113.9")));
        Assert.Equal(["drop", "firehol"], l.Which(IPAddress.Parse("198.51.100.200")));     // in the DROP /24 and in a FireHOL /25: counted for each
        Assert.Equal(["drop", "firehol"], l.Which(IPAddress.Parse("198.51.100.1")));
        Assert.Empty(l.Which(IPAddress.Parse("192.0.2.1"))); Assert.Empty(l.Which(IPAddress.Parse("2001:db8:2::1")));
    }

    [Fact]
    public void A_list_that_is_off_counts_only_when_no_list_that_is_on_holds_the_address()
    {
        var l = Lookup(dropOn: false);
        Assert.Equal(["firehol"], l.Which(IPAddress.Parse("198.51.100.1")));                // FireHOL is on and holds it: DROP (off) is not counted
        Assert.Equal(["drop"], l.Which(IPAddress.Parse("2001:db8:1::5")));                  // only a list that is off holds it (the lists changed since the proxy got them): not lost
        Assert.Empty(Lookup().Which(IPAddress.Parse("192.0.2.1")));
    }

    [Fact]
    public void The_memory_of_the_lookup_is_bounded_a_list_over_the_cap_is_not_kept()
    {
        var huge = Enumerable.Range(0, ListLookup.MaxRanges + 1).Select(i => new IpRange(false, (UInt128)(i * 2), (UInt128)(i * 2))).ToList();
        var l = new ListLookup([("drop", true, huge), ("firehol", true, [R("203.0.113.0/24")])]);
        Assert.Equal(1, l.Ranges); Assert.Empty(l.Which(IPAddress.Parse("0.0.0.2")));
    }

    private static AccessEvent Ev(string client, string? refused, DateTimeOffset? at = null) =>
        new(at ?? DateTimeOffset.Parse("2026-12-01T10:15:00Z"), client, "app.example.com", "GET", "/", "/", 403, 10, 1, "x", "text/plain") { Refused = refused };

    [Fact]
    public void The_tally_counts_per_hour_rule_and_key_and_only_what_lists_and_countries_refused()
    {
        var events = new[]
        {
            Ev("198.51.100.200", "list"), Ev("198.51.100.200", "list", DateTimeOffset.Parse("2026-12-01T10:59:59Z")), Ev("203.0.113.9", "list", DateTimeOffset.Parse("2026-12-01T11:00:00Z")),
            Ev("1.0.1.9", "country"), Ev("1.0.1.10", "country"), Ev("9.9.9.9", "country"), Ev("9.9.9.9", "country"), Ev("not-an-address", "list"),
            Ev("198.51.100.200", "rate"), Ev("198.51.100.200", "block"), Ev("198.51.100.200", null),
        };
        var tally = RefusalCounter.Tally(events, Lookup(), c => c.StartsWith("1.0.1.", StringComparison.Ordinal) ? "CN" : null);
        var h10 = DateTimeOffset.Parse("2026-12-01T10:00:00Z"); var h11 = DateTimeOffset.Parse("2026-12-01T11:00:00Z");
        Assert.Equivalent(new[]
        {
            new RefusalTally(h10, "list", "drop", 2), new RefusalTally(h10, "list", "firehol", 2), new RefusalTally(h11, "list", "firehol", 1),
            new RefusalTally(h10, "country", "CN", 2), new RefusalTally(h10, "country", "??", 2),
        }, tally);
        Assert.Empty(RefusalCounter.Tally([Ev("198.51.100.200", "rate"), Ev("198.51.100.200", "block"), Ev("198.51.100.200", null)], Lookup(), _ => null));
    }

    [Fact]
    public void A_country_that_is_no_code_is_counted_as_unknown()
    {
        var tally = RefusalCounter.Tally([Ev("1.0.1.9", "country")], Lookup(), _ => "cn!");
        Assert.Equal("??", Assert.Single(tally).Key);
    }
}

/// <summary>The counting and the clean-up against a real database, with the lists fetched from fixtures.</summary>
[Collection("country table")]   // CountryLookup is one static table for the process: the classes that set it never run at the same time (ShieldDbTests)
public sealed class RefusalDbTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.Parse("2026-12-01T10:30:00Z"));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-rd-" + Guid.NewGuid().ToString("N"));
    private ShieldService _shield = null!; private SettingsStore _settings = null!; private RefusalCounter _counter = null!;

    public RefusalDbTests(TestDb t) { _t = t; }
    public void Dispose() { CountryLookup.Table = CountryTable.Empty; try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        var fix = Path.Combine(_dir, "fixtures"); Directory.CreateDirectory(fix);
        await _t.Db.ExecAsync("truncate shield_lists, shield_sets, instance_settings, owner_addresses, block_trusted, refused_counts, security_events", default);
        File.WriteAllText(Path.Combine(fix, "drop_v4.json"), "{\"cidr\":\"198.51.100.0/24\",\"sblid\":\"SBL1\"}\n");
        File.WriteAllText(Path.Combine(fix, "drop_v6.json"), "{\"cidr\":\"2001:db8:1::/48\",\"sblid\":\"SBL2\"}\n");
        File.WriteAllText(Path.Combine(fix, "firehol_level1.netset"), "# firehol_level1\n198.51.100.128/25\n203.0.113.0/24\n");
        _settings = new SettingsStore(_t.Db);
        _shield = new ShieldService(_t.Db, _settings, new OwnerAddresses(_t.Db, _clock), new ShieldFetcher(true, fix), new MemoryRevisions(), _clock, new ConfigurationBuilder().Build(), NullLogger<ShieldService>.Instance) { DataDir = Path.Combine(_dir, "data") };
        _counter = new RefusalCounter(_t.Db, _settings, _shield, NullLogger<RefusalCounter>.Instance);
        CountryLookup.Table = CountryTable.Empty;
        await _shield.RefreshListsAsync(true, default);
    }

    private static AccessEvent Ev(string client, string? refused, string at = "2026-12-01T10:15:00Z") =>
        new(DateTimeOffset.Parse(at), client, "app.example.com", "GET", "/", "/", 403, 10, 1, "x", "text/plain") { Refused = refused };

    private async Task<Dictionary<string, int>> Rows() =>
        (await _t.Db.QueryAsync("select to_char(hour at time zone 'UTC', 'HH24') || '/' || rule || '/' || key, requests from refused_counts", r => (r.GetString(0), r.GetInt32(1)), default)).ToDictionary(x => x.Item1, x => x.Item2);

    [Fact]
    public async Task Refusals_of_lists_and_countries_are_added_per_hour_and_a_second_cycle_adds_to_them()
    {
        await Setup();
        CountryLookup.Table = CountryTable.Parse(new StringReader("1.0.1.0,1.0.1.255,CN\n"));
        await _counter.CountAsync([Ev("198.51.100.200", "list"), Ev("203.0.113.5", "list"), Ev("1.0.1.1", "country"), Ev("9.9.9.9", "country"), Ev("198.51.100.200", "rate"), Ev("198.51.100.200", null)], default);
        Assert.Equal(new Dictionary<string, int> { ["10/list/drop"] = 1, ["10/list/firehol"] = 2, ["10/country/CN"] = 1, ["10/country/??"] = 1 }, await Rows());
        await _counter.CountAsync([Ev("198.51.100.1", "list", "2026-12-01T10:40:00Z"), Ev("198.51.100.1", "list", "2026-12-01T11:00:01Z")], default);
        Assert.Equal(new Dictionary<string, int> { ["10/list/drop"] = 2, ["10/list/firehol"] = 2, ["10/country/CN"] = 1, ["10/country/??"] = 1, ["11/list/drop"] = 1 }, await Rows());
    }

    [Fact]
    public async Task A_change_of_the_lists_is_seen_without_a_restart_and_a_list_switched_off_is_not_counted_while_another_holds_the_address()
    {
        await Setup();
        await _counter.CountAsync([Ev("2001:db8:1::9", "list")], default);
        Assert.Equal(1, (await Rows())["10/list/drop"]);
        await _t.Db.ExecAsync("update shield_lists set networks = '192.0.2.0/24', digest = 'changed' where source = 'drop'", default);        // the list was fetched again with other networks
        await _counter.CountAsync([Ev("192.0.2.7", "list")], default);
        Assert.Equal(2, (await Rows())["10/list/drop"]);
        await _t.Db.ExecAsync("update shield_lists set networks = '198.51.100.0/24', digest = 'again' where source = 'drop'", default);        // DROP holds the address again, but is switched off: FireHOL, which is on, is the one that refused
        await _settings.SetInstanceAsync("shield.drop.enabled", "false", default);
        await _counter.CountAsync([Ev("198.51.100.200", "list")], default);
        var rows = await Rows();
        Assert.Equal(2, rows["10/list/drop"]); Assert.Equal(1, rows["10/list/firehol"]);
    }

    [Fact]
    public async Task Nothing_is_written_for_a_cycle_without_a_refusal_and_a_failure_never_reaches_the_reader()
    {
        await Setup();
        await _counter.CountAsync([Ev("198.51.100.200", "rate"), Ev("198.51.100.200", null)], default);
        Assert.Empty(await Rows());
        await _t.Db.ExecAsync("drop table refused_counts", default);
        await _counter.CountAsync([Ev("198.51.100.200", "list")], default);                    // the statement fails: logged, not thrown
        await _t.Db.ExecAsync("create table refused_counts (hour timestamptz not null, rule text not null check (rule in ('list', 'country')), key text not null, requests integer not null check (requests > 0), primary key (hour, rule, key))", default);
    }

    [Fact]
    public async Task The_daily_clean_up_deletes_counts_older_than_90_days_and_keeps_the_rest()
    {
        await Setup();
        var blocks = new BlockService(_t.Db, _settings, _clock, NullLogger<BlockService>.Instance) { FilePath = Path.Combine(_dir, "blocklist.txt") };
        await _t.Db.ExecAsync("insert into refused_counts (hour, rule, key, requests) values ($1, 'list', 'drop', 4), ($2, 'list', 'drop', 5), ($3, 'country', 'CN', 6)", default,
            _clock.GetUtcNow().AddDays(-91), _clock.GetUtcNow().AddDays(-89), _clock.GetUtcNow().AddHours(-1));
        await blocks.CleanupAsync(default);
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from refused_counts", default));
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from refused_counts where requests = 4", default));
    }
}
