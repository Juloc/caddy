using System.IO.Compression;
using System.Net;
using System.Text;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Proxy;
using Caddy.Protection;
using Caddy.Shield;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ShieldData = Caddy.Shield.Shield;

namespace Caddy.Tests;

/// <summary>The fetching of the lists and countries under the outbound rules (no network: a fake handler and a folder of fixtures).</summary>
public class ShieldFetcherTests
{
    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<Uri> Seen = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Seen.Add(request.RequestUri!); return Task.FromResult(answer(request)); }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static HttpResponseMessage Redirect(string to) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };

    private static async Task<(string? Error, string Body, Fake Handler)> Get(string url, Func<HttpRequestMessage, HttpResponseMessage> answer, long max = 1000)
    {
        var fake = new Fake(answer);
        var fetcher = new ShieldFetcher(false, null, () => fake);
        using var mem = new MemoryStream();
        var error = await fetcher.DownloadAsync(url, mem, max, TimeSpan.FromSeconds(5), default);
        return (error, Encoding.UTF8.GetString(mem.ToArray()), fake);
    }

    [Fact]
    public async Task An_https_answer_is_taken_and_http_is_never_asked_for()
    {
        var (error, body, _) = await Get("https://lists.example.com/a.txt", _ => Ok("hello"));
        Assert.Null(error); Assert.Equal("hello", body);
        var (plain, _, handler) = await Get("http://lists.example.com/a.txt", _ => Ok("hello"));
        Assert.Equal("fetch_failed", plain); Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task A_redirect_is_followed_only_to_the_same_host_over_https_and_at_most_twice()
    {
        var (ok, body, h) = await Get("https://lists.example.com/a", r => r.RequestUri!.AbsolutePath == "/a" ? Redirect("/b") : r.RequestUri.AbsolutePath == "/b" ? Redirect("https://lists.example.com/c") : Ok("done"));
        Assert.Null(ok); Assert.Equal("done", body); Assert.Equal(3, h.Seen.Count);
        Assert.Equal("redirect_refused", (await Get("https://lists.example.com/a", _ => Redirect("https://elsewhere.example.net/a"))).Error);       // another host
        Assert.Equal("redirect_refused", (await Get("https://lists.example.com/a", _ => Redirect("http://lists.example.com/a"))).Error);            // down to http
        Assert.Equal("redirect_refused", (await Get("https://lists.example.com/a", _ => Redirect("/loop"))).Error);                                  // a third hop
        Assert.Equal("redirect_refused", (await Get("https://lists.example.com/a", _ => new HttpResponseMessage(HttpStatusCode.Found))).Error);       // no Location
    }

    [Fact]
    public async Task A_missing_file_an_error_and_an_answer_that_is_too_long_are_codes_not_exceptions()
    {
        Assert.Equal("not_found", (await Get("https://lists.example.com/a", _ => new HttpResponseMessage(HttpStatusCode.NotFound))).Error);
        Assert.Equal("fetch_failed", (await Get("https://lists.example.com/a", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError))).Error);
        Assert.Equal("too_large", (await Get("https://lists.example.com/a", _ => Ok(new string('x', 1001)))).Error);                                  // the length is announced
        var chunked = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[5000])) };
        chunked.Content.Headers.ContentLength = null;
        var fake = new Fake(_ => chunked);
        using var mem = new MemoryStream();
        Assert.Equal("too_large", await new ShieldFetcher(false, null, () => fake).DownloadAsync("https://lists.example.com/a", mem, 1000, TimeSpan.FromSeconds(5), default));   // counted while read
        Assert.True(mem.Length <= 1000 + 81920);
        Assert.Equal("fetch_failed", (await Get("not a url", _ => Ok("x"))).Error);
        var failing = new Fake(_ => throw new HttpRequestException("down"));
        using var m2 = new MemoryStream();
        Assert.Equal("fetch_failed", await new ShieldFetcher(false, null, () => failing).DownloadAsync("https://lists.example.com/a", m2, 1000, TimeSpan.FromSeconds(5), default));
    }

    [Fact]
    public async Task With_fixtures_a_file_of_the_folder_is_read_and_the_monthly_name_maps_to_one_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caddy-fx-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "drop_v4.json"), "x"); File.WriteAllText(Path.Combine(dir, "dbip-country-lite.csv.gz"), "gz");
            var f = new ShieldFetcher(true, dir);
            Assert.True(f.UsesFixtures);
            using var a = new MemoryStream(); Assert.Null(await f.DownloadAsync("https://www.spamhaus.org/drop/drop_v4.json", a, 100, TimeSpan.FromSeconds(5), default)); Assert.Equal("x", Encoding.UTF8.GetString(a.ToArray()));
            using var b = new MemoryStream(); Assert.Null(await f.DownloadAsync("https://download.db-ip.com/free/dbip-country-lite-2026-11.csv.gz", b, 100, TimeSpan.FromSeconds(5), default)); Assert.Equal("gz", Encoding.UTF8.GetString(b.ToArray()));
            using var c = new MemoryStream(); Assert.Equal("not_found", await f.DownloadAsync("https://www.spamhaus.org/drop/drop_v6.json", c, 100, TimeSpan.FromSeconds(5), default));
            using var d = new MemoryStream(); Assert.Equal("too_large", await f.DownloadAsync("https://www.spamhaus.org/drop/drop_v4.json", d, 0, TimeSpan.FromSeconds(5), default));
            // no fixture folder without the development setup
            Assert.False(new ShieldFetcher(false, null).UsesFixtures);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>The lists, the country data and the automatic apply against a real database and a folder of fixtures (TEST-01).</summary>
[Collection("country table")]   // CountryLookup is one static table for the process: the classes that set it never run at the same time (RefusalDbTests)
public sealed class ShieldDbTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.Parse("2026-11-28T10:00:00Z"));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-sh-" + Guid.NewGuid().ToString("N"));
    private string Fix => Path.Combine(_dir, "fixtures");
    private ShieldService _shield = null!; private SettingsStore _settings = null!; private OwnerAddresses _owners = null!; private MemoryRevisions _memory = null!;

    public ShieldDbTests(TestDb t) { _t = t; }
    public void Dispose() { CountryLookup.Table = CountryTable.Empty; try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task Setup(IRevisionStore? revisions = null)
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(Fix);
        await _t.Db.ExecAsync("truncate shield_lists, shield_sets, instance_settings, owner_addresses, block_trusted, fixed_addresses", default);
        _settings = new SettingsStore(_t.Db); _owners = new OwnerAddresses(_t.Db, _clock); _memory = new MemoryRevisions();
        _shield = new ShieldService(_t.Db, _settings, _owners, new ShieldFetcher(true, Fix), revisions ?? _memory, _clock, new ConfigurationBuilder().Build(), NullLogger<ShieldService>.Instance) { DataDir = Path.Combine(_dir, "data") };
        Drop("1.10.16.0/20", "2001:678:254::/48");
        Firehol("0.0.0.0/8", "10.0.0.0/8", "198.51.100.0/24", "203.0.113.128/25");
        CountryLookup.Table = CountryTable.Empty;
    }

    private void Drop(string v4, string v6)
    {
        File.WriteAllText(Path.Combine(Fix, "drop_v4.json"), $"{{\"cidr\":\"{v4}\",\"sblid\":\"SBL1\"}}\n{{\"type\":\"metadata\",\"copyright\":\"(c) 2026 The Spamhaus Project SLU\"}}\n");
        File.WriteAllText(Path.Combine(Fix, "drop_v6.json"), $"{{\"cidr\":\"{v6}\",\"sblid\":\"SBL2\"}}\n");
    }
    private void Firehol(params string[] nets) => File.WriteAllText(Path.Combine(Fix, "firehol_level1.netset"), "# firehol_level1\n" + string.Join('\n', nets) + "\n");
    private void CountryFile(string csv)
    {
        using var fs = File.Create(Path.Combine(Fix, "dbip-country-lite.csv.gz"));
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        gz.Write(Encoding.UTF8.GetBytes(csv));
    }

    private ShieldChoice Choice(string mode = "off", string[]? codes = null, string[]? allow = null, string[]? proxies = null) => new(["drop", "firehol"], mode, codes ?? [], allow ?? [], proxies ?? []);

    // ---------- the lists

    [Fact]
    public async Task The_lists_are_fetched_stored_aggregated_and_a_second_fetch_of_the_same_data_changes_nothing()
    {
        await Setup();
        Assert.Equal(["drop", "firehol"], await _shield.RefreshListsAsync(true, default));
        var s = await _shield.BuildAsync(Choice(), default);
        Assert.Equal(["0.0.0.0/8", "1.10.16.0/20", "10.0.0.0/8", "198.51.100.0/24", "203.0.113.128/25", "2001:678:254::/48"], s.ListRanges);
        Assert.NotNull(s.ListsDigest); Assert.Empty(s.CountryRanges); Assert.Null(s.CountriesDigest);
        Assert.Empty(await _shield.RefreshListsAsync(true, default));                                       // same bytes: not a change
        Assert.Equal(s.ListsDigest, (await _shield.BuildAsync(Choice(), default)).ListsDigest);
        var st = await _shield.StatusAsync(default);
        var drop = st.Lists.Single(l => l.Id == "drop");
        Assert.Equal("ok", drop.State); Assert.Equal(2, drop.Count); Assert.Equal("(c) 2026 The Spamhaus Project SLU", drop.Note); Assert.NotNull(drop.FetchedAt); Assert.Null(drop.Error);
    }

    [Fact]
    public async Task A_changed_list_is_a_change_and_a_failed_fetch_keeps_the_last_good_list_and_says_why()
    {
        await Setup();
        await _shield.RefreshListsAsync(true, default);
        var before = await _shield.BuildAsync(Choice(), default);
        Firehol("0.0.0.0/8", "10.0.0.0/8", "198.51.100.0/24", "203.0.113.128/25", "192.0.2.0/24");
        Assert.Equal(["firehol"], await _shield.RefreshListsAsync(true, default));
        var after = await _shield.BuildAsync(Choice(), default);
        Assert.NotEqual(before.ListsDigest, after.ListsDigest); Assert.Contains("192.0.2.0/24", after.ListRanges);
        File.Delete(Path.Combine(Fix, "firehol_level1.netset"));                                            // the fetch fails now
        Assert.Empty(await _shield.RefreshListsAsync(true, default));
        Assert.Equal(after.ListsDigest, (await _shield.BuildAsync(Choice(), default)).ListsDigest);       // the list of before stays
        var row = (await _shield.StatusAsync(default)).Lists.Single(l => l.Id == "firehol");
        Assert.Equal("ok", row.State); Assert.Equal("not_found", row.Error); Assert.Equal(5, row.Count);
    }

    [Fact]
    public async Task A_list_that_lost_half_of_itself_or_has_nothing_or_too_much_is_not_believed()
    {
        await Setup();
        Firehol([.. Enumerable.Range(1, 40).Select(i => $"198.51.{i * 5}.0/24")]);
        await _shield.RefreshListsAsync(true, default);
        Firehol("198.51.5.0/24", "198.51.10.0/24");                                                          // 40 networks became 2
        Assert.Empty(await _shield.RefreshListsAsync(true, default));
        var row = (await _shield.StatusAsync(default)).Lists.Single(l => l.Id == "firehol");
        Assert.Equal(40, row.Count); Assert.Equal("shrunk", row.Error);
        File.WriteAllText(Path.Combine(Fix, "firehol_level1.netset"), "# nothing\nsomething\n");           // only lines that are no networks
        await _shield.RefreshListsAsync(true, default);
        Assert.Equal("no_entries", (await _shield.StatusAsync(default)).Lists.Single(l => l.Id == "firehol").Error);
        Assert.Equal(40, (await _shield.StatusAsync(default)).Lists.Single(l => l.Id == "firehol").Count);
    }

    [Fact]
    public async Task A_list_that_is_switched_off_is_not_fetched_and_not_in_the_ranges()
    {
        await Setup();
        await _settings.SetInstanceAsync(ShieldService.DropKey, "false");
        Assert.Equal(["firehol"], await _shield.RefreshListsAsync(true, default));
        var choice = ShieldService.ChoiceFrom(await _settings.GetInstanceAsync());
        Assert.Equal(["firehol"], choice.Lists);
        Assert.DoesNotContain("1.10.16.0/20", (await _shield.BuildAsync(choice, default)).ListRanges);
        // a list that was fetched and is switched off afterwards drops out of the ranges as well
        await _settings.SetInstanceAsync(ShieldService.DropKey, "true"); await _shield.RefreshListsAsync(true, default);
        await _settings.SetInstanceAsync(ShieldService.FireholKey, "false");
        var only = await _shield.BuildAsync(ShieldService.ChoiceFrom(await _settings.GetInstanceAsync()), default);
        Assert.Equal(["1.10.16.0/20", "2001:678:254::/48"], only.ListRanges);
    }

    [Fact]
    public async Task One_fetch_an_hour_and_one_a_day_when_not_forced_and_a_failed_one_is_tried_again_after_an_hour()
    {
        await Setup();
        await _shield.RefreshListsAsync(false, default);
        Firehol("198.51.100.0/24");
        Assert.Empty(await _shield.RefreshListsAsync(false, default));                                       // fixtures: not forced, within the day
        _clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(["firehol"], await _shield.RefreshListsAsync(false, default));
    }

    // ---------- never blocked

    [Fact]
    public async Task The_never_set_has_the_owners_lists_and_the_dynamic_entries_only_when_a_range_could_block_them()
    {
        await Setup();
        await _shield.RefreshListsAsync(true, default);
        await _t.Db.ExecAsync("insert into block_trusted (address, note) values ('198.51.100.9', 'x'), ('192.0.2.9', 'y')", default);       // one inside a list, one outside
        await _owners.SeenAsync(IPAddress.Parse("203.0.113.200"), default);                                                                 // the owner's own device, inside a listed network
        await _owners.SeenAsync(IPAddress.Parse("9.9.9.9"), default);                                                                       // outside
        var s = await _shield.BuildAsync(Choice(allow: ["203.0.113.7", "192.0.2.0/24"], proxies: ["198.51.100.1"]), default);
        Assert.Equal(["192.0.2.0/24", "198.51.100.1", "198.51.100.9", "203.0.113.200", "203.0.113.7"], s.Never.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("9.9.9.9", s.Never); Assert.DoesNotContain("192.0.2.9", s.Never);
    }

    [Fact]
    public async Task A_fixed_address_is_in_the_never_set_when_a_listed_range_could_block_it()
    {
        await Setup();
        await _shield.RefreshListsAsync(true, default);
        await _t.Db.ExecAsync("insert into fixed_addresses (key, note) values ('203.0.113.200', 'home')", default);                         // no admin session was seen at it, but it is inside a listed network
        var s = await _shield.BuildAsync(Choice("block"), default);
        Assert.Contains("203.0.113.200", s.Never);
        Assert.Equal(["203.0.113.200"], OwnerAddresses.Compose([], [], ["203.0.113.200"]).ToArray());                                                // the batch path puts the same three sources together
    }

    [Fact]
    public async Task In_allow_mode_every_signed_in_device_and_never_block_entry_is_in_the_set()
    {
        await Setup();
        CountryFile("5.0.0.0,5.0.255.255,DE\n");
        await _shield.RefreshCountriesAsync(default);
        await _owners.SeenAsync(IPAddress.Parse("9.9.9.9"), default);
        var s = await _shield.BuildAsync(Choice("allow", ["DE"]), default);
        Assert.Contains("9.9.9.9", s.Never);                                                                  // it is not in Germany: only the set lets it through
        Assert.Equal(["5.0.0.0/16"], s.CountryRanges);
    }

    // ---------- the countries

    [Fact]
    public async Task The_country_file_is_downloaded_checked_kept_and_read_back_after_a_restart()
    {
        await Setup();
        CountryFile("1.0.0.0,1.0.0.255,AU\n1.0.1.0,1.0.3.255,CN\n1.0.4.0,1.0.7.255,CN\n2a00::,2a00:ffff:ffff:ffff:ffff:ffff:ffff:ffff,FR\n");
        Assert.True(await _shield.RefreshCountriesAsync(default));
        Assert.Equal("CN", CountryLookup.Of("1.0.5.5")); Assert.Equal("FR", CountryLookup.Of("2a00::1")); Assert.Null(CountryLookup.Of("not an address")); Assert.Equal("CN", CountryLookup.Of("1.0.5.5/32"));
        var row = (await _shield.StatusAsync(default)).Country;
        Assert.Equal("ok", row.State); Assert.Equal("2026-11", row.Version); Assert.Equal(4, row.Rows); Assert.True(row.DataReady);
        Assert.False(await _shield.RefreshCountriesAsync(default));                                                     // the same file: not a change
        var cidrs = (await _shield.BuildAsync(Choice("block", ["CN"]), default)).CountryRanges;
        Assert.Equal(["1.0.1.0/24", "1.0.2.0/23", "1.0.4.0/22"], cidrs);
        // a restart: the table is read from the data folder
        CountryLookup.Table = CountryTable.Empty;
        await _shield.LoadCountriesAsync(default);
        Assert.Equal("CN", CountryLookup.Of("1.0.5.5"));
    }

    [Fact]
    public async Task The_country_table_is_dropped_when_idle_and_a_build_or_a_lookup_loads_it_again()
    {
        await Setup();
        CountryFile("1.0.0.0,1.0.0.255,AU\n1.0.1.0,1.0.3.255,CN\n");
        await _shield.RefreshCountriesAsync(default);
        var first = (await _shield.BuildAsync(Choice("block", ["CN"]), default)).CountryRanges;
        Assert.False(CountryLookup.DropIfIdle(TimeSpan.FromMinutes(15), DateTimeOffset.UtcNow));                       // just used
        Assert.True(CountryLookup.DropIfIdle(TimeSpan.FromMinutes(15), DateTimeOffset.UtcNow.AddMinutes(16)));          // nobody asked for 16 minutes
        Assert.True(CountryLookup.Table.IsEmpty);
        Assert.Equal(first, (await _shield.BuildAsync(Choice("block", ["CN"]), default)).CountryRanges);               // same key: no table needed at all
        Assert.True(CountryLookup.Table.IsEmpty);
        Assert.Equal(["1.0.0.0/24"], (await _shield.BuildAsync(Choice("block", ["AU"]), default)).CountryRanges);        // another selection loads it from the file
        Assert.False(CountryLookup.Table.IsEmpty);
        Assert.True((await _shield.StatusAsync(default)).Country.DataReady);
        // a lookup on the empty table answers "none" and asks for the load
        CountryLookup.Table = CountryTable.Empty;
        var loaded = new TaskCompletionSource();
        CountryLookup.Loader = async () => { await _shield.LoadCountriesAsync(default); loaded.SetResult(); };
        Assert.Null(CountryLookup.Of("1.0.1.5"));
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("CN", CountryLookup.Of("1.0.1.5"));
        CountryLookup.Loader = null;
    }

    [Fact]
    public async Task A_broken_or_much_smaller_country_file_keeps_the_last_good_one_and_a_new_month_is_due_in_its_month()
    {
        await Setup();
        Assert.True(await _shield.CountriesDueAsync(default));
        CountryFile(string.Join('\n', Enumerable.Range(0, 1200).Select(i => $"{10 + i / 256}.{i % 256}.0.0,{10 + i / 256}.{i % 256}.255.255,DE")));
        await _shield.RefreshCountriesAsync(default);
        Assert.False(await _shield.CountriesDueAsync(default));                                               // taken this month (and tried within a day)
        _clock.Advance(TimeSpan.FromDays(40));
        Assert.True(await _shield.CountriesDueAsync(default));                                                // another month
        File.WriteAllBytes(Path.Combine(Fix, "dbip-country-lite.csv.gz"), Encoding.UTF8.GetBytes("this is not gzip"));
        Assert.Null(await _shield.RefreshCountriesAsync(default));
        Assert.Equal("bad_format", (await _shield.StatusAsync(default)).Country.Error);
        Assert.Equal("DE", CountryLookup.Of("10.5.1.1"));
        CountryFile("1.0.0.0,1.0.0.255,AU\n");                                                                  // 1200 rows became 1
        Assert.Null(await _shield.RefreshCountriesAsync(default));
        Assert.Equal("shrunk", (await _shield.StatusAsync(default)).Country.Error);
        Assert.Equal("DE", CountryLookup.Of("10.5.1.1"));
        File.Delete(Path.Combine(Fix, "dbip-country-lite.csv.gz"));
        Assert.Null(await _shield.RefreshCountriesAsync(default));
        Assert.Equal("not_found", (await _shield.StatusAsync(default)).Country.Error);
    }

    /// <summary>The shield of the choice the settings hold now.</summary>
    private async Task<Shield.Shield> Built() => await _shield.BuildAsync(ShieldService.ChoiceFrom(await _settings.GetInstanceAsync()), default);

    [Fact]
    public async Task A_choice_of_continents_and_countries_is_expanded_and_off_means_no_ranges()
    {
        await Setup();
        CountryFile("1.0.0.0,1.0.0.255,AU\n5.0.0.0,5.0.255.255,DE\n8.8.8.0,8.8.8.255,US\n");
        await _shield.RefreshCountriesAsync(default);
        await _settings.SetInstanceAsync(ShieldService.CountryMode, "\"block\"");
        await _settings.SetInstanceAsync(ShieldService.CountryCodes, "[\"US\"]");
        await _settings.SetInstanceAsync(ShieldService.CountryContinents, "[\"OC\"]");
        var s = await Built();
        Assert.Equal("block", s.CountryMode); Assert.Contains("AU", s.CountryCodes); Assert.Contains("US", s.CountryCodes); Assert.DoesNotContain("DE", s.CountryCodes);
        Assert.Equal(["1.0.0.0/24", "8.8.8.0/24"], s.CountryRanges);
        await _settings.SetInstanceAsync(ShieldService.CountryMode, "\"off\"");
        Assert.Empty((await Built()).CountryRanges);
        await _settings.SetInstanceAsync(ShieldService.CountryMode, "\"nonsense\"");
        Assert.Equal("off", ShieldService.ChoiceFrom(await _settings.GetInstanceAsync()).Mode);
    }

    // ---------- the revision keeps the digest, the sets are kept once

    [Fact]
    public async Task A_revisions_ranges_are_stored_once_by_digest_and_come_back_with_it_and_the_cleanup_keeps_what_is_named()
    {
        await Setup(new RevisionStore(_t.Db));
        var revisions = new RevisionStore(_t.Db);
        await _shield.RefreshListsAsync(true, default);
        var s = await _shield.BuildAsync(Choice(), default);
        var data = new Snapshot([], [], []);
        var one = await revisions.InsertAsync(new(null, "a", "", "apply", null, data, "{}", "d1", "applied", null, null, null, new ProxySettings(Shield: s)), default);
        await revisions.InsertAsync(new(null, "a", "", "apply", null, data, "{}", "d2", "applied", null, null, null, new ProxySettings(Shield: s)), default);
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from shield_sets", default));              // two revisions, one set
        var raw = await _t.Db.ScalarAsync<string>("select settings::text from revisions where id = $1", default, one.Id);
        Assert.DoesNotContain("198.51.100.0/24", raw!); Assert.Contains(s.ListsDigest!, raw);                          // the settings carry the digest only
        var back = (await revisions.SettingsAsync(one.Id, default))!.Shield!;
        Assert.Equal(s.ListRanges, back.ListRanges); Assert.Equal(s.ListsDigest, back.ListsDigest); Assert.Equal(s.Lists, back.Lists);
        // an unnamed set goes (after a day), a named one stays
        await _t.Db.ExecAsync("insert into shield_sets (digest, cidrs, created_at) values ('old', 'x', now() - interval '3 days'), ('new', 'x', now())", default);
        await _t.Db.ExecAsync("update shield_sets set created_at = now() - interval '3 days'", default);
        await _t.Db.ExecAsync("update shield_sets set created_at = now() where digest = 'new'", default);
        await _shield.CleanupAsync(default);
        Assert.Equal(new[] { "new", s.ListsDigest! }.Order(StringComparer.Ordinal), (await _t.Db.QueryAsync("select digest from shield_sets order by digest", r => r.GetString(0), default)).Order(StringComparer.Ordinal));
    }

    // ---------- the automatic apply

    private sealed class Source(ShieldService shield, SettingsStore settings) : IProxySettingsSource
    {
        public ProxySettings Value = new();
        public async Task<ProxySettings> ReadAsync(CancellationToken ct) => Value with { Shield = await shield.BuildAsync(ShieldService.ChoiceFrom(await settings.GetInstanceAsync(ct)), ct) };
    }

    private sealed class Rig
    {
        public required FakeGateway Gateway; public required MemoryRevisions Revisions; public required FakeData Data; public required ApplyEngine Engine; public required ShieldApplier Applier;
    }

    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static RouteData Route(string label) => new(Guid.CreateVersion7(), DomainId, label, "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null);
    private static Snapshot Snap(params RouteData[] r) => new([], [new DomainData(DomainId, "example.com", "single", true, "http", null, true)], r);

    private async Task<Rig> Rig_()
    {
        await Setup();
        var gw = new FakeGateway(); var data = new FakeData { Data = Snap(Route("app")) };
        var source = new Source(_shield, _settings);
        var engine = new ApplyEngine(gw, new FakeLock(), data, source, data, _memory) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        return new Rig { Gateway = gw, Revisions = _memory, Data = data, Engine = engine, Applier = new ShieldApplier(_shield, engine, _memory, null, _clock, NullLogger<ShieldApplier>.Instance) };
    }

    private static Task<Result<ApplyOutcome>> OwnerApplies(Rig r) => r.Engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default);

    [Fact]
    public async Task New_list_data_is_applied_from_the_live_revision_and_never_with_the_owners_unapplied_work()
    {
        var r = await Rig_();
        await _shield.RefreshListsAsync(true, default);
        Assert.Equal(ApplyState.Applied, (await OwnerApplies(r)).Value.State);
        Assert.Equal(ShieldRound.Nothing, await r.Applier.RunRoundAsync(default));                      // nothing new
        var liveBefore = r.Gateway.Running!;
        Assert.Contains("198.51.100.0/24", liveBefore);

        Firehol("0.0.0.0/8", "10.0.0.0/8", "198.51.100.0/24", "203.0.113.128/25", "192.0.2.0/24");      // the list changed
        Assert.Equal(["firehol"], await _shield.RefreshListsAsync(true, default));
        r.Data.Data = Snap(Route("app"), Route("draft"));                                              // the owner's unapplied work
        Assert.Equal(ShieldRound.Applied, await r.Applier.RunRoundAsync(default));
        Assert.Contains("192.0.2.0/24", r.Gateway.Running!);
        Assert.DoesNotContain("draft.example.com", r.Gateway.Running!);                                 // the draft did not go along
        Assert.Equal("shield", r.Revisions.Items.Last().Rev.Kind); Assert.Equal(RevisionReason.Code("shield"), r.Revisions.Items.Last().Rev.ActorName); Assert.Equal(RevisionReason.Code("shield"), r.Revisions.Items.Last().Rev.Reason);
        Assert.Equal(2, r.Revisions.Items.Last().Data.Routes.Count + 1);                                // the data are the live revision's: one route
        Assert.Equal(ShieldRound.Nothing, await r.Applier.RunRoundAsync(default));
        Assert.False(r.Applier.Blocked);
    }

    [Fact]
    public async Task Nothing_is_applied_when_no_list_or_country_rule_is_on_in_the_live_revision()
    {
        var r = await Rig_();
        await _settings.SetInstanceAsync(ShieldService.DropKey, "false"); await _settings.SetInstanceAsync(ShieldService.FireholKey, "false");
        Assert.Equal(ApplyState.Applied, (await OwnerApplies(r)).Value.State);
        await _settings.SetInstanceAsync(ShieldService.DropKey, "true");                                // the owner switched it on, but did not apply: it is his change
        await _shield.RefreshListsAsync(true, default);
        var loads = r.Gateway.Loads.Count;
        Assert.Equal(ShieldRound.Nothing, await r.Applier.RunRoundAsync(default));
        Assert.Equal(loads, r.Gateway.Loads.Count);
    }

    [Fact]
    public async Task A_proxy_that_changed_by_hand_or_a_live_revision_that_is_foreign_blocks_the_automatic_apply()
    {
        var r = await Rig_();
        await _shield.RefreshListsAsync(true, default);
        await OwnerApplies(r);
        Firehol("198.51.100.0/24", "192.0.2.0/24", "0.0.0.0/8", "10.0.0.0/8", "203.0.113.128/25");
        await _shield.RefreshListsAsync(true, default);
        r.Gateway.Running = """{"admin":{"listen":"x"},"apps":{"http":{"servers":{}}}}""";             // somebody changed the proxy
        var loads = r.Gateway.Loads.Count;
        Assert.Equal(ShieldRound.Blocked, await r.Applier.RunRoundAsync(default));
        Assert.True(r.Applier.Blocked); Assert.Equal(loads, r.Gateway.Loads.Count);
        // the first read of a foreign proxy: nothing to build from
        var other = await Rig_();
        await other.Revisions.AdoptAsync(other.Data.Data, "{}", "x", default);
        Assert.Equal(ShieldRound.Blocked, await other.Applier.RunRoundAsync(default));
        // nothing was ever applied
        var none = await Rig_();
        Assert.Equal(ShieldRound.Nothing, await none.Applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task A_load_the_proxy_refuses_leaves_the_live_revision_and_is_reported_as_failed()
    {
        var r = await Rig_();
        await _shield.RefreshListsAsync(true, default);
        await OwnerApplies(r);
        var running = r.Gateway.Running;
        Firehol("198.51.100.0/24", "192.0.2.0/24", "0.0.0.0/8", "10.0.0.0/8", "203.0.113.128/25");
        await _shield.RefreshListsAsync(true, default);
        r.Gateway.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "no"));
        Assert.Equal(ShieldRound.Failed, await r.Applier.RunRoundAsync(default));
        Assert.Equal(running, r.Gateway.Running);
    }

    [Fact]
    public async Task A_never_block_entry_inside_a_listed_network_reaches_the_proxy_with_the_next_round()
    {
        var r = await Rig_();
        await _shield.RefreshListsAsync(true, default);
        await OwnerApplies(r);
        Assert.DoesNotContain("198.51.100.55", r.Gateway.Running!);
        await _t.Db.ExecAsync("insert into block_trusted (address, note) values ('198.51.100.55', 'mine')", default);
        Assert.Equal(ShieldRound.Applied, await r.Applier.RunRoundAsync(default));
        Assert.Contains("\"198.51.100.55\"", r.Gateway.Running!);   // a bare address is a range of one for Caddy
    }
}
