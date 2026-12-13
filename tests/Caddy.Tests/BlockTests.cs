using System.Net;
using System.Security.Cryptography;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Protection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>Blocks against a real database and a temp folder: what can be blocked, what never can, the file the module reads, the automatic switch, the two logs.</summary>
public sealed class BlockTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.UtcNow);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-bt-" + Guid.NewGuid().ToString("N"));
    private BlockService _blocks = null!; private ProtectionService _protection = null!; private SettingsStore _settings = null!;
    private static readonly IPAddress Me = IPAddress.Parse("203.0.113.77");
    private string BlockFile => Path.Combine(_dir, "blocklist.txt");

    public BlockTests(TestDb t) { _t = t; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        Directory.CreateDirectory(_dir);
        await _t.Db.ExecAsync("truncate blocks, block_trusted, security_events, log_checkpoints, instance_settings, ddns_jobs, owner_addresses, fixed_addresses, seen_signins", default);
        _settings = new SettingsStore(_t.Db);
        _blocks = new BlockService(_t.Db, _settings, _clock, NullLogger<BlockService>.Instance) { FilePath = BlockFile };
        _protection = new ProtectionService(_t.Db, _blocks, _clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
    }

    private Task<Result<BlockView>> Block(string address, int? minutes = 60, string reason = "noisy", IPAddress? caller = null) => _blocks.CreateManualAsync(address, reason, minutes, caller ?? Me, null, "owner", default);
    private string FileText() => File.Exists(BlockFile) ? File.ReadAllText(BlockFile) : "";

    [Fact]
    public async Task A_block_by_hand_has_a_reason_an_end_and_is_written_to_the_modules_file()
    {
        await Setup();
        var b = await Block("198.51.100.9", 30, "scanner at night");
        Assert.True(b.Ok); Assert.True(b.Value.Active); Assert.Equal("manual", b.Value.Source);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(30).ToUnixTimeSeconds(), b.Value.ExpiresAt.ToUnixTimeSeconds());
        Assert.Contains("198.51.100.9|", FileText()); Assert.Contains("|scanner at night", FileText());
        Assert.Null(_blocks.FileError);
    }

    [Theory]
    [InlineData(null)] [InlineData(0)] [InlineData(-5)] [InlineData(525601)]
    public async Task A_block_with_a_duration_needs_one_between_a_minute_and_a_year(int? minutes)
    {
        await Setup();
        var r = await Block("198.51.100.9", minutes);
        Assert.False(r.Ok); Assert.Contains("minutes", r.Error!.Fields!.Keys);
        Assert.Equal("", FileText());
    }

    [Fact]
    public async Task A_block_for_ever_stays_until_it_is_released()   // the owner, 2026-11-29
    {
        await Setup();
        var b = await _blocks.CreateManualAsync("198.51.100.9", "scanner for good", null, Me, null, "owner", default, forever: true);
        Assert.True(b.Ok); Assert.Equal(BlockService.Forever, b.Value.ExpiresAt);
        Assert.Contains("198.51.100.9|9999-12-31", FileText());
        _clock.Advance(TimeSpan.FromDays(3650));
        await _blocks.SyncFileAsync(default);
        Assert.Contains("198.51.100.9|", FileText());                                   // ten years later still in force
        Assert.True(await _blocks.ReleaseAsync(b.Value.Id, default));
        Assert.DoesNotContain("198.51.100.9|", FileText());
    }

    [Theory]
    [InlineData("not-an-address")] [InlineData("")] [InlineData("0.0.0.0")] [InlineData("255.255.255.255")] [InlineData("224.0.0.1")] [InlineData("198.51.100.0/24")] [InlineData("1.2")]
    public async Task Only_a_single_address_that_can_be_blocked_is_accepted(string address)
    {
        await Setup();
        Assert.Contains("address", (await Block(address)).Error!.Fields!.Keys);
    }

    [Fact]
    public async Task A_reason_is_required()
    {
        await Setup();
        Assert.Contains("reason", (await Block("198.51.100.9", 60, "  ")).Error!.Fields!.Keys);
    }

    [Fact]
    public async Task The_address_the_person_is_using_cannot_be_blocked_with_a_clear_code_also_in_another_spelling()
    {
        await Setup();
        Assert.Equal("block.yourself", (await Block("203.0.113.77")).Error!.Code);
        Assert.Equal("block.yourself", (await Block("::ffff:203.0.113.77")).Error!.Code);         // the same address as IPv6-mapped
        Assert.Equal("block.yourself", (await Block("2001:db8::5", caller: IPAddress.Parse("2001:db8:0:0:0:0:0:5"))).Error!.Code);
        Assert.True((await Block("203.0.113.78")).Ok);                                            // anybody else can
        Assert.DoesNotContain("203.0.113.77", FileText());
    }

    [Fact]
    public async Task The_owners_own_addresses_and_networks_can_never_be_blocked_and_never_reach_the_file()
    {
        await Setup();
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, """["198.51.100.0/24","203.0.113.200"]""");
        Assert.Equal("block.allowlisted", (await Block("198.51.100.55")).Error!.Code);
        Assert.Equal("block.allowlisted", (await Block("203.0.113.200")).Error!.Code);
        Assert.True((await Block("203.0.113.201")).Ok);
        // a block that was made before the address was put on the list is not written any more
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, """["203.0.113.201"]""");
        await _blocks.SyncFileAsync(default);
        Assert.DoesNotContain("203.0.113.201", FileText());
    }

    [Fact]
    public async Task Two_writers_of_the_same_address_at_once_give_one_block()
    {
        await Setup();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Block("198.51.100.44"))));
        Assert.Single(results, r => r.Ok);
        Assert.All(results.Where(r => !r.Ok), r => Assert.Equal("block.exists", r.Error!.Code));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from blocks where address = '198.51.100.44'", default));
    }

    [Fact]
    public async Task Two_addresses_of_one_IPv6_64_share_one_block_written_as_its_key()
    {
        await Setup();
        var first = await Block("2001:db8:0:7::1");
        Assert.True(first.Ok);
        Assert.Equal("block.exists", (await Block("2001:db8:0:7:aaaa::2")).Error!.Code);                       // another address of the same /64
        Assert.True((await Block("2001:db8:0:8::1")).Ok);                                                     // another /64
        Assert.Equal(["2001:db8:0:7::/64", "2001:db8:0:8::/64"], (await _blocks.ActiveKeysAsync(default)).Order(StringComparer.Ordinal));
        Assert.Contains("2001:db8:0:7::/64|", FileText());
        Assert.DoesNotContain("2001:db8:0:7::1|", FileText());
        Assert.Null(_blocks.FileError);                                                                       // the file reads back as meant
        var parsed = BlockList.Parse("2001:db8:0:7::/64|2999-01-01T00:00:00Z|x\n2001:db8:0:7::9|2999-01-01T00:00:00Z|y\n", _clock.GetUtcNow());
        Assert.Equal(["2001:db8:0:7::/64"], parsed.Keys.ToArray());                                                     // an address and its /64 are one entry
    }

    [Fact]
    public async Task Release_all_by_the_command_keeps_the_always_and_nolimit_lines()
    {
        await Setup();
        Assert.True((await Block("198.51.100.9")).Ok);
        await _blocks.AddTrustedAsync("198.51.100.20", "mine", default);                                    // an "always" line
        await _t.Db.ExecAsync("insert into fixed_addresses (key, note) values ('203.0.113.5', '')", default);   // another one
        await new OwnerAddresses(_t.Db, _clock).SeenAsync(IPAddress.Parse("203.0.113.6"), default);          // a "nolimit" line
        var (released, error) = await BlockCommands.ReleaseAllAsync(_t.Db, BlockFile, _clock);
        Assert.Null(error); Assert.Equal(1, released);
        var text = FileText();
        Assert.DoesNotContain("198.51.100.9|", text);
        Assert.Equal(["198.51.100.20", "203.0.113.5"], BlockList.ParseAlways(text).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["203.0.113.6"], BlockList.ParseNoLimit(text).ToArray());
        Assert.Equal(0, await _blocks.ActiveTotalAsync(default));
    }

    [Fact]
    public async Task A_front_proxy_is_dropped_from_the_file_when_the_sync_runs_after_it_was_named()
    {
        await Setup();
        Assert.True((await Block("198.51.100.50")).Ok);
        Assert.Contains("198.51.100.50|", FileText());
        await _settings.SetInstanceAsync(ProtectionSettings.GuardTrusted, """["198.51.100.50"]""");           // the proxies' save
        await _blocks.SyncFileAsync(default);
        Assert.DoesNotContain("198.51.100.50", FileText());
    }

    [Fact]
    public async Task Sign_ins_stay_under_the_cap_for_new_addresses_but_a_known_one_still_updates()
    {
        await Setup();
        var signIns = new SignIns(_t.Db, _clock);
        await _t.Db.ExecAsync("insert into seen_signins (host, key, address, first_seen, last_seen) select 'app.example.com', '10.1.' || (i / 256) || '.' || (i % 256), '10.1.' || (i / 256) || '.' || (i % 256), now(), now() - interval '1 hour' from generate_series(1, $1) i", default, SignIns.MaxRows);
        await signIns.NoteAsync(IPAddress.Parse("198.51.100.5"), "app.example.com", default);                  // a new key: over the cap, not written
        Assert.Equal(SignIns.MaxRows, await _t.Db.ScalarAsync<long>("select count(*) from seen_signins", default));
        await signIns.NoteAsync(IPAddress.Parse("10.1.0.1"), "app.example.com", default);                      // a known key: updated, not added
        Assert.Equal(SignIns.MaxRows, await _t.Db.ScalarAsync<long>("select count(*) from seen_signins", default));
        Assert.Equal(2, await _t.Db.ScalarAsync<int>("select count from seen_signins where key = '10.1.0.1'", default));
    }

    [Fact]
    public async Task Taking_a_release_back_runs_the_same_checks_as_a_new_block_and_works_for_ten_minutes()
    {
        await Setup();
        var b = (await Block("198.51.100.9")).Value;
        await _blocks.ReleaseAsync(b.Id, default);
        Assert.True((await _blocks.ReopenAsync(b.Id, default)).Ok);                                             // the block runs again
        Assert.Contains("198.51.100.9|", FileText());
        await _blocks.ReleaseAsync(b.Id, default);
        // an active block of the address exists meanwhile
        var again = (await Block("198.51.100.9")).Value;
        Assert.Equal("block.exists", (await _blocks.ReopenAsync(b.Id, default)).Error!.Code);
        await _blocks.ReleaseAsync(again.Id, default);
        // the address is protected now (allow list, never block)
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, """["198.51.100.0/24"]""");
        Assert.Equal("block.allowlisted", (await _blocks.ReopenAsync(b.Id, default)).Error!.Code);
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, "[]");
        await _blocks.AddTrustedAsync("198.51.100.9", "mine", default);
        Assert.Equal("block.trusted", (await _blocks.ReopenAsync(b.Id, default)).Error!.Code);
        await _blocks.RemoveTrustedAsync("198.51.100.9", default);
        // older than ten minutes
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal("block.reopen_old", (await _blocks.ReopenAsync(b.Id, default)).Error!.Code);
    }

    [Fact]
    public async Task A_second_block_for_an_address_that_is_blocked_is_refused_and_release_frees_it()
    {
        await Setup();
        var b = (await Block("198.51.100.9")).Value;
        Assert.Equal("block.exists", (await Block("198.51.100.9")).Error!.Code);
        Assert.True(await _blocks.ReleaseAsync(b.Id, default));
        Assert.DoesNotContain("198.51.100.9", FileText());
        Assert.False(await _blocks.ReleaseAsync(b.Id, default));
        Assert.True((await Block("198.51.100.9")).Ok);
        var (active, history) = await _blocks.ListAsync(new PageRequest(50, null), default);
        Assert.Single(active); Assert.Single(history.Items); Assert.NotNull(history.Items[0].ReleasedAt);
    }

    [Fact]
    public async Task A_block_that_ran_out_is_no_block_and_leaves_the_file_at_the_next_tick()
    {
        await Setup();
        await Block("198.51.100.9", 10);
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Empty((await _blocks.ListAsync(new PageRequest(50, null), default)).Active);
        await _blocks.TickAsync(default);
        Assert.Equal("", FileText().Trim());
    }

    [Fact]
    public async Task Never_block_this_address_again_releases_it_and_keeps_it_out_of_manual_automatic_and_file()
    {
        await Setup();
        var b = (await Block("198.51.100.9")).Value;
        Assert.True(await _blocks.TrustAsync(b.Id, "mine", default));
        Assert.Equal("198.51.100.9|always\n", FileText());   // no block line, only the line that lets it through the limiter too
        Assert.Equal("block.trusted", (await Block("198.51.100.9")).Error!.Code);
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("scanner", "198.51.100.9", 9, 0), 15, default));
        Assert.Equal(["198.51.100.9"], (await _blocks.TrustedAsync(default)).Select(x => x.Address).ToArray());
        Assert.True(await _blocks.RemoveTrustedAsync("198.51.100.9", default));
        Assert.True((await Block("198.51.100.9")).Ok);
    }

    [Fact]
    public async Task An_automatic_block_is_short_names_its_rule_and_never_hits_the_lists_or_a_blocked_address()
    {
        await Setup();
        var b = await _blocks.AutoBlockAsync(new RuleHit("errors", "198.51.100.20", 130, 84), 15, default);
        Assert.Equal(("auto", "errors"), (b!.Source, b.Rule)); Assert.Equal([130, 84], b.RuleNumbers);
        Assert.Contains("84 % of 130 requests", b.Reason);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15).ToUnixTimeSeconds(), b.ExpiresAt.ToUnixTimeSeconds());
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("errors", "198.51.100.20", 130, 84), 15, default));     // already blocked
        var capped = await _blocks.AutoBlockAsync(new RuleHit("rate", "198.51.100.21", 500, 3), 99999, default);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(1440).ToUnixTimeSeconds(), capped!.ExpiresAt.ToUnixTimeSeconds());   // never longer than 24 hours
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, """["198.51.100.30"]""");
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("scanner", "198.51.100.30", 9, 0), 15, default));
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("scanner", "not-an-ip", 9, 0), 15, default));
    }

    [Fact]
    public async Task What_the_guard_logged_is_stored_as_events_and_read_only_once()
    {
        await Setup();
        File.WriteAllText(Path.Combine(_dir, "events.json"),
            """{"ts":"2026-11-25T12:00:00.123456789Z","kind":"rate_limit","severity":"info","client_ip":"198.51.100.9","host":"app.example.com","endpoint":"/x","reason":"request rate exceeded","retry_after":3}""" + "\n" +
            """{"ts":"2026-11-25T12:00:05Z","kind":"blocked","client_ip":"198.51.100.9","host":"app.example.com","endpoint":"/y","reason":"temporarily blocked after repeated rate-limit violations"}""" + "\nnot json\n");
        Assert.Equal(2, await _protection.IngestEventsAsync(default));
        Assert.Equal(0, await _protection.IngestEventsAsync(default));                            // read once
        File.AppendAllText(Path.Combine(_dir, "events.json"), """{"ts":"2026-11-25T12:01:00Z","kind":"rate_limit","client_ip":"198.51.100.10","host":"h","endpoint":"/","reason":"r"}""" + "\n" + """{"ts":"2026-11-25T12:02:00Z","kind":"blocked","client_ip":"198.51.100.11","host":"h","endpoint":"/","reason":"noisy"}""" + "\n");
        Assert.Equal(2, await _protection.IngestEventsAsync(default));
        Assert.Equal(4, await _t.Db.ScalarAsync<long>("select count(*) from security_events", default));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from security_events where kind = 'blocked'", default));   // the limiter's own escalation
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from security_events where kind = 'list_block'", default));
    }

    private static string Line(string ip, string path, int status, string ua = "Firefox") =>
        "{\"ts\":" + (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
        + ",\"request\":{\"remote_ip\":\"" + ip + "\",\"host\":\"h\",\"uri\":\"" + path + "\",\"headers\":{\"User-Agent\":[\"" + ua + "\"]}},\"status\":" + status + "}\n";

    [Fact]
    public async Task With_the_switch_off_the_rating_only_suggests_and_with_it_on_it_blocks_short_and_never_blocks_an_ordinary_client()
    {
        await Setup();
        _clock.Advance(TimeSpan.Zero);
        var now = DateTimeOffset.UtcNow;
        var clock = new ManualTime(now); _blocks = new BlockService(_t.Db, _settings, clock, NullLogger<BlockService>.Instance) { FilePath = BlockFile };
        _protection = new ProtectionService(_t.Db, _blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        var log = string.Concat(Enumerable.Range(0, 6).Select(i => Line("198.51.100.50", "/.env", 404))) + string.Concat(Enumerable.Range(0, 30).Select(i => Line("198.51.100.51", "/page" + i, 200)));
        File.WriteAllText(Path.Combine(_dir, "access.json"), log);
        var reader = new Caddy.Statistics.AccessLogReader(new Caddy.Statistics.StatsStore(_t.Db, clock, Path.Combine(_dir, "stats-" + Guid.NewGuid().ToString("N") + ".duckdb")), _protection, _settings, clock, NullLogger<Caddy.Statistics.AccessLogReader>.Instance) { File = Path.Combine(_dir, "access.json") };
        await reader.CycleAsync(default);
        Assert.Equal(36, reader.Meters.Lines);

        var suggestions = await _protection.EvaluateAsync(default);                              // the switch is off
        Assert.Equal(["198.51.100.50"], suggestions.Select(s => s.Address).ToArray());
        Assert.Contains(suggestions[0].Hits, h => h.Rule == "scanner");
        Assert.Empty((await _blocks.ListAsync(new PageRequest(50, null), default)).Active);        // nothing was blocked

        await AllRulesBlock();
        await _protection.EvaluateAsync(default);
        var active = (await _blocks.ListAsync(new PageRequest(50, null), default)).Active;
        Assert.Equal(["198.51.100.50"], active.Select(b => b.Address).ToArray());                // the scanner, not the ordinary client
        Assert.Equal(("auto", "scanner"), (active[0].Source, active[0].Rule));
        Assert.True(active[0].ExpiresAt - clock.GetUtcNow() <= TimeSpan.FromMinutes(15.1));
        Assert.Contains("198.51.100.50|", FileText()); Assert.DoesNotContain("198.51.100.51", FileText());

        await _settings.SetInstanceAsync(ProtectionSettings.RateOn, "false");   // a rule that is switched off is never evaluated
        var st = await _protection.StatusAsync(default);
        Assert.All(st.RuleActions, a => Assert.Equal("block", a.Action)); Assert.Equal(1, st.ActiveBlocks);
    }

    private async Task AllRulesBlock(int minutes = 15) { foreach (var r in ProtectionSettings.RuleNames) { await _settings.SetInstanceAsync(ProtectionSettings.ActionKey(r), "\"block\""); await _settings.SetInstanceAsync(ProtectionSettings.MinutesKey(r), minutes.ToString()); } }

    [Fact]
    public async Task Each_rule_chooses_its_own_action_and_length()
    {
        await Setup();
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        _blocks = new BlockService(_t.Db, _settings, clock, NullLogger<BlockService>.Instance) { FilePath = BlockFile };
        _protection = new ProtectionService(_t.Db, _blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        await _settings.SetInstanceAsync(ProtectionSettings.ActionKey("scanner"), "\"block\"");
        await _settings.SetInstanceAsync(ProtectionSettings.MinutesKey("scanner"), "120");
        // the scanner blocks; the rate rule only suggests
        File.WriteAllText(Path.Combine(_dir, "access.json"), string.Concat(Enumerable.Range(0, 6).Select(i => Line("198.51.100.70", "/.env", 404))) + string.Concat(Enumerable.Range(0, 1300).Select(i => Line("198.51.100.71", "/p" + i, 200))));
        await new Caddy.Statistics.AccessLogReader(new Caddy.Statistics.StatsStore(_t.Db, clock, Path.Combine(_dir, "stats-" + Guid.NewGuid().ToString("N") + ".duckdb")), _protection, _settings, clock, NullLogger<Caddy.Statistics.AccessLogReader>.Instance) { File = Path.Combine(_dir, "access.json") }.CycleAsync(default);
        var s = await _protection.EvaluateAsync(default);
        var active = (await _blocks.ListAsync(new PageRequest(50, null), default)).Active;
        Assert.Equal(["198.51.100.70"], active.Select(b => b.Address).ToArray());
        Assert.InRange((active[0].ExpiresAt - clock.GetUtcNow()).TotalMinutes, 119, 120.1);
        Assert.DoesNotContain(s, x => x.Address == "198.51.100.70");                       // blocked, not suggested
        var st = await _protection.StatusAsync(default);
        Assert.Equal(("block", 120), (st.RuleActions.Single(a => a.Rule == "scanner").Action, st.RuleActions.Single(a => a.Rule == "scanner").BlockMinutes));
        Assert.Equal("suggest", st.RuleActions.Single(a => a.Rule == "rate").Action);
    }

    [Fact]
    public async Task The_old_switch_and_length_move_into_every_rule_by_the_migration()
    {
        await Setup();
        var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Caddy/Migrations/015_rule_actions.sql"));
        await _t.Db.ExecAsync("insert into instance_settings (key, value) values ('protection.auto.enabled', 'true'::jsonb), ('protection.auto.minutes', '45'::jsonb) on conflict (key) do update set value = excluded.value", default);
        await _t.Db.ExecAsync(sql, default);
        var s = ProtectionSettings.Read(await _settings.GetInstanceAsync(default));
        Assert.All(ProtectionSettings.RuleNames, r => Assert.Equal(new RuleAction(true, 45), s.ActionOf(r)));
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from instance_settings where key like 'protection.auto.%'", default));
        await _t.Db.ExecAsync("insert into instance_settings (key, value) values ('protection.auto.enabled', 'false'::jsonb)", default);   // switch off: every rule suggests (nothing is written)
        await _t.Db.ExecAsync("delete from instance_settings where key like 'protection.%.action'", default);
        await _t.Db.ExecAsync(sql, default);
        Assert.All(ProtectionSettings.RuleNames, r => Assert.False(ProtectionSettings.Read(_settings.GetInstanceAsync(default).Result).ActionOf(r).Block));
    }

    [Fact]
    public async Task A_client_on_the_allow_list_or_the_trusted_list_is_never_suggested_or_blocked()
    {
        await Setup();
        var now = DateTimeOffset.UtcNow; var clock = new ManualTime(now);
        _blocks = new BlockService(_t.Db, _settings, clock, NullLogger<BlockService>.Instance) { FilePath = BlockFile };
        _protection = new ProtectionService(_t.Db, _blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        await AllRulesBlock();
        await _settings.SetInstanceAsync(ProtectionSettings.Allow, """["198.51.100.60"]""");
        await _blocks.AddTrustedAsync("198.51.100.61", "mine", default);
        File.WriteAllText(Path.Combine(_dir, "access.json"), string.Concat(new[] { "198.51.100.60", "198.51.100.61", "198.51.100.62" }.SelectMany(ip => Enumerable.Range(0, 8).Select(i => Line(ip, "/wp-login.php", 404)))));
        await new Caddy.Statistics.AccessLogReader(new Caddy.Statistics.StatsStore(_t.Db, clock, Path.Combine(_dir, "stats-" + Guid.NewGuid().ToString("N") + ".duckdb")), _protection, _settings, clock, NullLogger<Caddy.Statistics.AccessLogReader>.Instance) { File = Path.Combine(_dir, "access.json") }.CycleAsync(default);
        await _protection.EvaluateAsync(default);
        Assert.Equal(["198.51.100.62"], (await _blocks.ListAsync(new PageRequest(50, null), default)).Active.Select(b => b.Address).ToArray());
    }

    [Fact]
    public async Task Old_blocks_and_events_are_deleted_after_ninety_days()
    {
        await Setup();
        var b = (await Block("198.51.100.9", 10)).Value;
        await _t.Db.ExecAsync("insert into security_events (at, kind, address) values ($1, 'rate_limit', '198.51.100.9'), ($2, 'rate_limit', '198.51.100.9')", default, _clock.GetUtcNow().AddDays(-91), _clock.GetUtcNow().AddDays(91));
        _clock.Advance(TimeSpan.FromDays(91));
        await _blocks.CleanupAsync(default);
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from blocks where id = $1", default, b.Id));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from security_events", default));
    }

    [Fact]
    public async Task An_exception_is_written_as_always_so_the_limiter_lets_it_through_and_goes_when_it_is_removed()
    {
        await Setup();
        await Block("198.51.100.9", 60);
        Assert.True((await _blocks.AddTrustedAsync("198.51.100.9", "office", default)).Ok);
        Assert.Equal("198.51.100.9|always\n", FileText());                     // the block is not written, the exception is, at once
        Assert.True(await _blocks.RemoveTrustedAsync("198.51.100.9", default));
        Assert.StartsWith("198.51.100.9|", FileText()); Assert.DoesNotContain("always", FileText());   // the running block is in force again
    }

    [Fact]
    public async Task The_owners_learned_addresses_are_nolimit_lines_and_a_new_one_is_written_within_a_minute()
    {
        await Setup();
        var owners = new OwnerAddresses(_t.Db, _clock);
        await _t.Db.ExecAsync("truncate owner_addresses", default);
        _blocks = new BlockService(_t.Db, _settings, _clock, NullLogger<BlockService>.Instance, owners) { FilePath = BlockFile };
        await _blocks.SyncFileAsync(default);
        Assert.Equal("", FileText());
        await owners.SeenAsync(IPAddress.Parse("2001:db8:0:1:aaaa::7"), default);
        await _blocks.TickAsync(default);                                         // the minute's tick sees the new address
        Assert.Equal("2001:db8:0:1::/64|nolimit\n", FileText());
    }

    [Fact]
    public async Task The_refused_requests_of_a_span_are_counted_per_day_like_todays_numbers()
    {
        await Setup();
        var now = _clock.GetUtcNow();
        await _t.Db.ExecAsync("insert into security_events (at, kind, address) values ($1, 'rate_limit', '198.51.100.9'), ($1, 'list_block', '198.51.100.9'), ($2, 'blocked', '198.51.100.9'), ($2, 'rate_limit', '198.51.100.9'), ($3, 'rate_limit', '198.51.100.9'), ($1, 'other', '198.51.100.9')",
            default, now, now.AddDays(-6), now.AddDays(-7));
        var s = (await _protection.SpanAsync("7d", default))!;
        Assert.Equal(7, s.Days.Count); Assert.Equal(DateOnly.FromDateTime(now.UtcDateTime), s.Days[^1].Day);
        Assert.Equal((1, 1), (s.Days[^1].Blocked, s.Days[^1].Rate));   // today: the list block and the limit; the unknown kind is not counted
        Assert.Equal((1, 1), (s.Days[0].Blocked, s.Days[0].Rate));     // six days ago is the first day; seven days ago is outside
        Assert.Equal((2, 2), (s.Blocked, s.Limited));
        var month = (await _protection.SpanAsync("30d", default))!;
        Assert.Equal((30, 2, 3), (month.Days.Count, month.Blocked, month.Limited));   // seven days ago is inside 30 days
        Assert.Null(await _protection.SpanAsync("365d", default));     // the events are kept 90 days only
    }

    [Fact]
    public async Task A_poisoned_event_line_is_cleaned_or_skipped_and_never_stops_the_others_or_the_checkpoint()
    {
        await Setup();
        var nul = "{\"ts\":\"2026-11-25T12:00:00Z\",\"kind\":\"rate_limit\",\"client_ip\":\"198.51.100.9\",\"host\":\"h\",\"endpoint\":\"/\\u0000x\\u0007\",\"reason\":\"r\"}";   // the decoded path /%00 as the module writes it
        var odd = "{\"ts\":12345,\"kind\":[1],\"client_ip\":{},\"host\":null,\"endpoint\":7,\"reason\":\"\\ud800\"}";                   // wrong types and an unpaired surrogate
        File.WriteAllText(Path.Combine(_dir, "events.json"), nul + "\n" + odd + "\n" + "{\"ts\":\"2026-11-25T12:00:01Z\",\"kind\":\"rate_limit\",\"client_ip\":\"198.51.100.10\",\"host\":\"h\",\"endpoint\":\"/ok\",\"reason\":\"r\"}\n");
        Assert.True(await _protection.IngestEventsAsync(default) >= 2);
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from security_events where endpoint = '/ok'", default));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from security_events where endpoint = '/x'", default));          // the NUL and the bell are gone, the line is kept
        var before = await _t.Db.ScalarAsync<long>("select count(*) from security_events", default);
        await _protection.IngestEventsAsync(default);                                                                                      // nothing is read twice
        Assert.Equal(before, await _t.Db.ScalarAsync<long>("select count(*) from security_events", default));
    }

    private async Task<BlockService> WithOwners(DateTimeOffset? now = null)
    {
        var clock = now is null ? _clock : new ManualTime(now.Value);
        var owners = new OwnerAddresses(_t.Db, clock);
        _blocks = new BlockService(_t.Db, _settings, clock, NullLogger<BlockService>.Instance, owners, new SignIns(_t.Db, clock)) { FilePath = BlockFile };
        await owners.SeenAsync(IPAddress.Parse("203.0.113.90"), default);
        await owners.SeenAsync(IPAddress.Parse("2001:db8:0:5:1234::7"), default);
        return _blocks;
    }

    [Fact]
    public async Task An_address_an_administrator_was_seen_at_can_be_blocked_but_stays_unlimited()   // the owner, 2026-12-04: only the fixed list is never blocked
    {
        await Setup(); var b = await WithOwners();
        Assert.True((await b.CreateManualAsync("203.0.113.90", "x", 60, IPAddress.Parse("203.0.113.1"), null, "owner", default)).Ok);
        Assert.True((await b.CreateManualAsync("2001:db8:0:6::1", "x", 60, IPAddress.Parse("203.0.113.1"), null, "owner", default)).Ok);
        Assert.Contains("203.0.113.90|20", FileText());                         // the block line is written (an address, then its end) ...
        Assert.Contains("203.0.113.90|nolimit\n", FileText());                   // ... and the limiter still lets it through
        Assert.DoesNotContain("203.0.113.90|always", FileText());
        // the address a DDNS job keeps is learned too
        await _t.Db.ExecAsync("truncate ddns_jobs, domains, dns_providers cascade", default);
        var provider = Guid.NewGuid(); var domain = Guid.NewGuid();
        await _t.Db.ExecAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, 'netcup', 'p', '1', '', $2)", default, provider, Array.Empty<byte>());
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled) values ($1, 'example.com', 'single', true, 'dns', $2, true)", default, domain, provider);
        await _t.Db.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, last_value) values ($1, $2, $3, 'home', 'A', 300, '198.51.100.77')", default, Guid.NewGuid(), domain, provider);
        Assert.True((await b.CreateManualAsync("198.51.100.77", "x", 60, null, null, "owner", default)).Ok);
    }

    [Fact]
    public async Task An_address_on_the_fixed_list_is_never_blocked_nor_written_as_a_block_and_is_an_always_line()
    {
        await Setup(); var b = await WithOwners();
        var r = await b.AddFixedAsync("203.0.113.90", "home", default);
        Assert.True(r.Ok);
        Assert.Equal("block.fixed", (await b.CreateManualAsync("203.0.113.90", "x", 60, IPAddress.Parse("203.0.113.1"), null, "owner", default)).Error!.Code);
        Assert.Null(await b.AutoBlockAsync(new RuleHit("scanner", "203.0.113.90", 9, 0), 15, default));
        Assert.True((await b.AddFixedAsync("2001:db8:0:5:aaaa::1", "", default)).Ok);                                                                          // a /64
        Assert.Equal("block.fixed", (await b.CreateManualAsync("2001:db8:0:5:ffff::1", "x", 60, IPAddress.Parse("203.0.113.1"), null, "owner", default)).Error!.Code);
        // a block made before it was listed is not written, and the learned line gives way to the always line
        await _t.Db.ExecAsync("insert into blocks (id, address, reason, source, created_at, expires_at, actor_name) values ($1, '203.0.113.90', 'old', 'manual', now(), now() + interval '1 day', 'x')", default, Guid.NewGuid());
        await b.SyncFileAsync(default);
        Assert.DoesNotContain("203.0.113.90", BlockList.Parse(FileText(), _clock.GetUtcNow()).Keys);
        Assert.Contains("203.0.113.90|always\n", FileText()); Assert.DoesNotContain("203.0.113.90|nolimit", FileText());
        // taken off the list, it can be blocked again and the always line goes
        Assert.True(await b.RemoveFixedAsync("203.0.113.90", default));
        Assert.DoesNotContain("203.0.113.90|always", FileText());
        await _t.Db.ExecAsync("delete from blocks", default);
        Assert.True((await b.CreateManualAsync("203.0.113.90", "x", 60, IPAddress.Parse("203.0.113.1"), null, "owner", default)).Ok);
        Assert.False((await b.AddFixedAsync("not an address", "", default)).Ok);
    }

    [Fact]
    public async Task A_sign_in_is_noted_once_per_window_not_for_the_fixed_list_and_can_be_marked_as_mine_or_blocked()
    {
        await Setup();
        await _t.Db.ExecAsync("truncate seen_signins, fixed_addresses", default);
        var signIns = new SignIns(_t.Db, _clock);
        _blocks = new BlockService(_t.Db, _settings, _clock, NullLogger<BlockService>.Instance, null, signIns) { FilePath = BlockFile };
        Assert.True((await _blocks.AddFixedAsync("198.51.100.5", "home", default)).Ok);
        await signIns.NoteAsync(IPAddress.Parse("198.51.100.5"), "caddy", default);                  // on the list: nothing
        await signIns.NoteAsync(IPAddress.Parse("198.51.100.9"), "caddy", default);
        await signIns.NoteAsync(IPAddress.Parse("198.51.100.9"), "caddy", default);                  // within ten minutes: the same row, no second count
        await signIns.NoteAsync(IPAddress.Parse("203.0.113.40"), "app.example.com", default);
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from seen_signins", default));
        Assert.Equal(1, await _t.Db.ScalarAsync<int>("select count from seen_signins where key = '198.51.100.9'", default));
        var mine = await _blocks.AddFixedAsync("203.0.113.40", "marked", default);                   // "Meins": the row has no more to say
        Assert.True(mine.Ok);
        Assert.Contains("203.0.113.40|always\n", FileText());
        var blocked = await _blocks.BlockSignInAsync("caddy", "198.51.100.9", 60, null, "owner", default);   // "Sperren": a normal manual block, the row is dismissed
        Assert.True(blocked.Ok); Assert.Equal("manual", blocked.Value.Source);
        Assert.Contains("198.51.100.9|", FileText());
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from seen_signins s where not dismissed and not exists (select 1 from fixed_addresses f where f.key = s.key)", default));
        Assert.False((await _blocks.BlockSignInAsync("caddy", "192.0.2.1", 60, null, "owner", default)).Ok);   // no such row
    }

    [Theory]
    [InlineData("198.51.100.200", true)] [InlineData("198.51.101.5", false)] [InlineData("2001:db8:1:ffff::1", true)] [InlineData("2001:db8:2::1", false)] [InlineData("203.0.113.1", false)]
    public void An_address_that_shares_a_prefix_with_a_listed_one_looks_like_the_owners_network(string address, bool expected) =>
        Assert.Equal(expected, SignIns.LooksLikeYours(IPAddress.Parse(address), ["198.51.100.7", "2001:db8:1:5::/64"]));

    [Fact]
    public void The_lines_for_the_guard_are_always_for_the_exceptions_and_the_fixed_list_and_nolimit_for_the_learned_ones()
    {
        var (always, noLimit) = BlockService.ChooseLines(["198.51.100.9"], ["203.0.113.5", "198.51.100.9"], ["203.0.113.5", "203.0.113.6", "2001:db8:0:1::/64"]);
        Assert.Equal(["198.51.100.9", "203.0.113.5"], always);
        Assert.Equal(["2001:db8:0:1::/64", "203.0.113.6"], noLimit);                          // a learned address that is also on the list is only always
        Assert.Equal("198.51.100.9|always\n203.0.113.5|always\n2001:db8:0:1::/64|nolimit\n203.0.113.6|nolimit\n", BlockList.Format([], always, noLimit));
        Assert.Equal(["2001:db8:0:1::/64", "203.0.113.6"], BlockList.ParseNoLimit(BlockList.Format([], always, noLimit)).Order().ToArray());
    }

    [Fact]
    public async Task An_address_not_seen_for_thirty_days_may_be_blocked_again()
    {
        await Setup(); var b = await WithOwners();
        var later31 = new ManualTime(_clock.GetUtcNow().AddDays(31));
        var later = new BlockService(_t.Db, _settings, later31, NullLogger<BlockService>.Instance, new OwnerAddresses(_t.Db, later31)) { FilePath = BlockFile };
        Assert.True((await later.CreateManualAsync("203.0.113.90", "x", 60, null, null, "owner", default)).Ok);
    }

    [Fact]
    public async Task The_addresses_the_limiter_blocks_now_are_listed_from_its_own_events_and_end_when_its_time_does()
    {
        await Setup();
        var t = _clock.GetUtcNow().UtcDateTime.ToString("o");
        File.WriteAllText(Path.Combine(_dir, "events.json"),
            "{\"ts\":\"" + t + "\",\"kind\":\"blocked\",\"client_ip\":\"198.51.100.9\",\"host\":\"h\",\"endpoint\":\"/\",\"reason\":\"temporarily blocked after repeated rate-limit violations\",\"retry_after\":900}\n" +
            "{\"ts\":\"" + t + "\",\"kind\":\"blocked\",\"client_ip\":\"198.51.100.10\",\"host\":\"h\",\"endpoint\":\"/\",\"reason\":\"temporarily blocked after repeated rate-limit violations\",\"retry_after\":30}\n");
        await _protection.IngestEventsAsync(default);
        Assert.Equal(["198.51.100.10", "198.51.100.9"], (await _protection.StatusAsync(default)).LimiterBlocks.Select(b => b.Address).Order().ToArray());
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(["198.51.100.9"], (await _protection.StatusAsync(default)).LimiterBlocks.Select(b => b.Address).ToArray());
    }

    [Theory]
    [InlineData("203.0.113.5", true)] [InlineData("198.51.100.0/24", true)] [InlineData("10.0.0.0/8", true)] [InlineData("10.0.0.0/7", false)] [InlineData("0.0.0.0/0", false)] [InlineData("2001:db8::/32", true)] [InlineData("2001:db8::/31", false)] [InlineData("::/0", false)] [InlineData("2001:db8::1", true)]
    public void A_network_of_the_owner_is_never_wider_than_a_slash_eight_or_a_slash_thirty_two(string text, bool ok) => Assert.Equal(ok, AddressRules.IsAddressOrNetwork(text));

    [Fact]
    public async Task A_front_proxy_named_in_the_settings_is_never_blocked_suggested_or_rated()
    {
        await Setup();
        await _settings.SetInstanceAsync(ProtectionSettings.GuardTrusted, """["172.22.0.0/16"]""");
        Assert.Equal("block.allowlisted", (await Block("172.22.0.1")).Error!.Code);
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("scanner", "172.22.0.1", 9, 0), 15, default));
        Assert.True((await Block("172.23.0.1")).Ok);
    }

    [Fact]
    public async Task Automatic_blocks_are_capped_per_run_and_in_total_and_the_file_is_written_once_per_run()
    {
        await Setup();
        var now = DateTimeOffset.UtcNow; var clock = new ManualTime(now);
        _blocks = new BlockService(_t.Db, _settings, clock, NullLogger<BlockService>.Instance) { FilePath = BlockFile };
        _protection = new ProtectionService(_t.Db, _blocks, clock, NullLogger<ProtectionService>.Instance) { EventFile = Path.Combine(_dir, "events.json") };
        await AllRulesBlock();
        var log = string.Concat(Enumerable.Range(0, 40).SelectMany(c => Enumerable.Range(0, 6).Select(i => Line("198.51.100." + (100 + c), "/.env", 404))));
        File.WriteAllText(Path.Combine(_dir, "access.json"), log);
        await new Caddy.Statistics.AccessLogReader(new Caddy.Statistics.StatsStore(_t.Db, clock, Path.Combine(_dir, "stats-" + Guid.NewGuid().ToString("N") + ".duckdb")), _protection, _settings, clock, NullLogger<Caddy.Statistics.AccessLogReader>.Instance) { File = Path.Combine(_dir, "access.json") }.CycleAsync(default);
        await _protection.EvaluateAsync(default);
        Assert.Equal(ProtectionService.MaxNewPerRun, await _t.Db.ScalarAsync<long>("select count(*) from blocks where source = 'auto'", default));      // 40 clients broke the rule, 20 were blocked
        Assert.Equal(ProtectionService.MaxNewPerRun, FileText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        await _protection.EvaluateAsync(default);
        Assert.Equal(40, await _t.Db.ScalarAsync<long>("select count(*) from blocks where source = 'auto'", default));                                  // the rest at the next run
        // the total cap
        await _t.Db.ExecAsync("insert into blocks (id, address, reason, source, created_at, expires_at, actor_name) select gen_random_uuid(), ('10.' || (g / 250) || '.' || (g % 250) || '.1')::inet, 'x', 'auto', now(), now() + interval '1 hour', 'auto' from generate_series(1, 470) g", default);
        Assert.Null(await _blocks.AutoBlockAsync(new RuleHit("scanner", "198.51.100.250", 9, 0), 15, default));
        Assert.Equal(100, (await _blocks.ListAsync(new PageRequest(50, null), default, activeLimit: 100)).Active.Count);
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")] [InlineData("::ffff:203.0.113.5", "203.0.113.5")] [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("203.0.113.05", null)] [InlineData("fe80::1%eth0", null)] [InlineData("2001:DB8::1", null)] [InlineData("2001:db8:0:0:0:0:0:1", null)] [InlineData("1.2", null)] [InlineData(" 203.0.113.5 x", null)]
    public void An_address_is_read_only_in_its_canonical_text(string text, string? ip) => Assert.Equal(ip, AddressRules.Normalize(text)?.ToString());

    [Theory]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")] [InlineData("198.51.100.77/24", "198.51.100.0/24")] [InlineData("2001:db8:0:1:5::/32", "2001:db8::/32")] [InlineData("198.51.100.0/7", null)]
    public void The_lists_of_the_owner_are_stored_canonical_and_masked(string text, string? canonical) => Assert.Equal(canonical, AddressRules.Canonical(text));

    [Fact]
    public async Task A_released_block_is_kept_ninety_days_after_the_release_not_after_its_planned_end()
    {
        await Setup();
        await _t.Db.ExecAsync("insert into blocks (id, address, reason, source, created_at, expires_at, released_at, actor_name) values ($1, '198.51.100.1', 'a', 'manual', $2, $3, $4, 'x'), ($5, '198.51.100.2', 'b', 'manual', $2, $6, $7, 'x')", default,
            Guid.NewGuid(), _clock.GetUtcNow().AddDays(-200), _clock.GetUtcNow().AddDays(50), _clock.GetUtcNow().AddDays(-91),      // released 91 days ago, planned end still ahead: gone
            Guid.NewGuid(), _clock.GetUtcNow().AddDays(-100), _clock.GetUtcNow().AddDays(-10));                                      // (placeholder, replaced below)
        await _t.Db.ExecAsync("update blocks set released_at = $1 where address = '198.51.100.2'", default, _clock.GetUtcNow().AddDays(-20));   // released 20 days ago, ended long before: kept
        await _blocks.CleanupAsync(default);
        Assert.Equal(["198.51.100.2"], (await _t.Db.QueryAsync("select address::text from blocks order by 1", r => r.GetString(0), default)).Select(x => x.Split('/')[0]).ToArray());
    }
}
