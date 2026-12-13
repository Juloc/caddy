using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The pure rules of a DDNS job (TEST-01): which address is believed, when it is written, when a job stops, how long it waits after an error.</summary>
public class DdnsLogicTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static DdnsDecision D(string? a, string? b, string? last = "203.0.114.1", string? seen = null, DateTimeOffset? seenAt = null, DateTimeOffset[]? changes = null, DateTimeOffset? now = null, bool v6 = false) =>
        DdnsLogic.Decide(a, b, v6, last, seen, seenAt, changes ?? [], now ?? T0, allowDocumentation: true);

    [Theory]
    [InlineData("203.0.113.8", true)] [InlineData("198.51.100.34", true)] [InlineData("203.0.113.11", true)]
    [InlineData("10.1.2.3", false)] [InlineData("172.16.0.1", false)] [InlineData("172.31.255.255", false)] [InlineData("192.168.1.1", false)] [InlineData("127.0.0.1", false)]
    [InlineData("169.254.1.1", false)] [InlineData("100.64.0.1", false)] [InlineData("100.127.255.255", false)] [InlineData("0.0.0.0", false)] [InlineData("224.0.0.1", false)] [InlineData("255.255.255.255", false)]
    [InlineData("198.18.0.1", false)] [InlineData("198.19.255.254", false)] [InlineData("192.0.0.9", false)] [InlineData("192.88.99.1", false)] 
    [InlineData("", false)] [InlineData("nope", false)] [InlineData("8.8.8", false)] [InlineData("8.8.8.8.8", false)] [InlineData("8.8.8.256", false)] [InlineData("2001:db8:4860::8888", false)] [InlineData("<html>", false)]
    public void An_ipv4_address_is_believed_only_when_it_is_global(string text, bool ok) => Assert.Equal(ok, DdnsLogic.IsPlausible(text, v6: false, allowDocumentation: true));   // documentation addresses stand for public ones here

    [Theory]
    [InlineData("2001:db8:4860::8888", true)] [InlineData("2001:db8:4700::1111", true)]
    [InlineData("::1", false)] [InlineData("::", false)] [InlineData("fe80::1", false)] [InlineData("fc00::1", false)] [InlineData("fd12:3456::1", false)] [InlineData("ff02::1", false)]
    [InlineData("2002:cb00:7109::1", false)] [InlineData("2001:0:4136:e378::1", false)] [InlineData("2001:2::1", false)] [InlineData("2001:10::1", false)] [InlineData("2001:1f::1", false)] [InlineData("2001:20::1", false)] [InlineData("2001:2f::1", false)]
    [InlineData("3fff::1", false)] [InlineData("3fff:fff::1", false)] 
    [InlineData("::ffff:203.0.113.8", false)] [InlineData("203.0.113.8", false)] [InlineData("nope", false)]
    public void An_ipv6_address_is_believed_only_when_it_is_global(string text, bool ok) => Assert.Equal(ok, DdnsLogic.IsPlausible(text, v6: true, allowDocumentation: true));

    [Fact]
    public void Documentation_addresses_are_believed_only_in_the_development_setup()
    {
        foreach (var doc in new[] { "192.0.2.1", "198.51.100.7", "203.0.113.9" }) Assert.False(DdnsLogic.IsPlausible(doc, false), doc);
        Assert.False(DdnsLogic.IsPlausible("2001:db8::1", true));
        Assert.True(DdnsLogic.IsPlausible("198.51.100.7", false, allowDocumentation: true));
        Assert.True(DdnsLogic.IsPlausible("2001:db8::1", true, allowDocumentation: true));
        Assert.False(DdnsLogic.IsPlausible("10.0.0.1", false, allowDocumentation: true));
    }

    [Fact]
    public void Two_services_must_agree_and_anything_else_is_uncertain_and_changes_nothing()
    {
        Assert.Equal(DdnsStep.Uncertain, D("203.0.113.8", "203.0.113.4").Step);       // they disagree
        Assert.Equal(DdnsStep.Uncertain, D("203.0.113.8", null).Step);            // one is silent
        Assert.Equal(DdnsStep.Uncertain, D(null, null).Step);
        Assert.Equal(DdnsStep.Uncertain, D("203.0.113.8", "garbage").Step);
        Assert.Equal(DdnsStep.Uncertain, D("10.0.0.1", "10.0.0.1").Step);      // they agree, but it is a private address
        Assert.Contains("203.0.113.8", D("203.0.113.8", "203.0.113.4").Detail);            // the answers are said
    }

    [Fact]
    public void The_first_value_of_a_job_is_written_at_once()
    {
        var d = D("203.0.113.8", "203.0.113.8", last: null);
        Assert.Equal((DdnsStep.Write, "203.0.113.8"), (d.Step, d.Address));
    }

    [Fact]
    public void A_steady_address_needs_nothing_and_forgets_a_sighting_of_another()
    {
        var d = D("203.0.113.8", "203.0.113.8", last: "203.0.113.8", seen: "203.0.113.99", seenAt: T0.AddSeconds(-30));
        Assert.Equal(DdnsStep.Nothing, d.Step); Assert.Null(d.SeenValue);
    }

    [Fact]
    public void A_new_address_is_written_only_when_seen_twice_at_least_sixty_seconds_apart()
    {
        var first = D("203.0.113.8", "203.0.113.8", last: "203.0.113.99");
        Assert.Equal((DdnsStep.Wait, "203.0.113.8", T0), (first.Step, first.SeenValue, first.SeenAt));
        var tooSoon = D("203.0.113.8", "203.0.113.8", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0, now: T0.AddSeconds(59));
        Assert.Equal((DdnsStep.Wait, T0), (tooSoon.Step, tooSoon.SeenAt));       // the first sight stays the first sight
        Assert.Equal(DdnsStep.Write, D("203.0.113.8", "203.0.113.8", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0, now: T0.AddSeconds(60)).Step);
        var other = D("203.0.113.11", "203.0.113.11", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0, now: T0.AddMinutes(5));   // another address: the sighting starts again
        Assert.Equal((DdnsStep.Wait, "203.0.113.11", T0.AddMinutes(5)), (other.Step, other.SeenValue, other.SeenAt));
    }

    [Fact]
    public void More_than_six_writes_in_an_hour_is_flapping_and_older_ones_do_not_count()
    {
        var six = Enumerable.Range(1, 6).Select(i => T0.AddMinutes(-i * 5)).ToArray();
        Assert.Equal(DdnsStep.Flapping, D("203.0.113.8", "203.0.113.8", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0.AddMinutes(-2), changes: six).Step);
        var five = six.Take(5).ToArray();
        Assert.Equal(DdnsStep.Write, D("203.0.113.8", "203.0.113.8", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0.AddMinutes(-2), changes: five).Step);
        var old = Enumerable.Range(1, 6).Select(i => T0.AddMinutes(-60 - i)).ToArray();
        Assert.Equal(DdnsStep.Write, D("203.0.113.8", "203.0.113.8", last: "203.0.113.99", seen: "203.0.113.8", seenAt: T0.AddMinutes(-2), changes: old).Step);
    }

    [Theory]
    [InlineData("198.51.100.7\n")] [InlineData("198.51.100.07")] [InlineData("fe80::1%eth0")] [InlineData("2001:db8::1%1")]
    public void Odd_spellings_and_zone_ids_are_not_plausible(string text) => Assert.False(DdnsLogic.IsPlausible(text, text.Contains(':'), allowDocumentation: true));

    [Fact]
    public void The_same_rules_hold_for_ipv6()
    {
        Assert.Equal(DdnsStep.Write, D("2001:db8:4860::8888", "2001:db8:4860:0:0:0:0:8888", last: null, v6: true).Step);   // the spellings of one address agree
        Assert.Equal(DdnsStep.Uncertain, D("2001:db8:4860::8888", "2001:db8:4700::1111", v6: true).Step);
    }

    [Fact]
    public void After_an_error_the_wait_doubles_up_to_an_hour_and_the_interval_gets_a_little_jitter()
    {
        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 60], Enumerable.Range(1, 9).Select(i => (int)DdnsLogic.Backoff(i).TotalMinutes).ToArray());
        Assert.Equal(1, DdnsLogic.Backoff(0).TotalMinutes);
        Assert.Equal(300, DdnsLogic.Next(300, 0).TotalSeconds);
        Assert.Equal(330, DdnsLogic.Next(300, 1).TotalSeconds, 3);
        Assert.Equal(330, DdnsLogic.Next(300, 7).TotalSeconds, 3);   // never more than 10 %
    }
}

/// <summary>The job against a real database with a fake provider client and fake address services: what it may touch, what it writes, which state it ends in.</summary>
public sealed class DdnsRunnerTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.UtcNow);
    private readonly FakeDns _dns = new(); private readonly FakeFinder _finder = new();
    private DdnsRunner _runner = null!; private ProviderChecks _checks = null!; private Guid _domain, _provider;

    public DdnsRunnerTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate ddns_jobs, dns_changes, routes, domains, dns_providers cascade", default);
        var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var store = new ProxyStore(_t.Db, box);
        _provider = (await store.CreateProviderAsync("main", "12345", "", "key", "pass")).Value.Id;
        _domain = (await store.CreateDomainAsync(new DomainData(Guid.Empty, "example.com", "single", true, "dns", _provider, true))).Value.Id;
        _runner = new DdnsRunner(new DdnsStore(_t.Db), store, _dns, _finder, _clock, NullLogger<DdnsRunner>.Instance);
        _checks = new ProviderChecks(_t.Db, store, _dns);
    }

    private async Task<DdnsJob> Job(string name = "app", string type = "A", bool keep = false)
    {
        var made = await _runner.CreateAsync(_domain, name, type, 60, keep, default);
        Assert.True(made.Ok, made.Error?.Code); return made.Value;
    }
    private async Task<DdnsJob> Run(DdnsJob j) { await _runner.RunAsync((await _runner.FindAsync(j.Id, default))!, default); return (await _runner.FindAsync(j.Id, default))!; }
    private async Task<long> Changes(string result = "applied") => await _t.Db.ScalarAsync<long>("select count(*) from dns_changes where kind = 'ddns' and result = $1", default, result);

    [Fact]
    public async Task The_next_due_time_of_a_job_is_read_back()
    {
        await Setup();
        Assert.True((await _runner.CreateAsync(_domain, "home", "A", 300, false, default)).Ok);
        await _t.Db.ExecAsync("update ddns_jobs set next_run_at = '2030-01-02T03:04:05Z'", default);
        Assert.Equal(new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero), await _runner.NextDueAsync(default));   // as DateTimeOffset? this failed every round of the loop
    }

    [Fact]
    public async Task A_job_only_exists_for_a_name_under_a_domain_of_the_app_that_has_a_provider()
    {
        await Setup();
        foreach (var bad in new[] { "a.*", "_acme-challenge", "a b", "", "-x", "{env.X}" }) Assert.False((await _runner.CreateAsync(_domain, bad, "A", 300, false, default)).Ok, bad);
        Assert.True((await _runner.CreateAsync(_domain, "*", "A", 300, false, default)).Ok);                          // the wildcard record follows the address too
        Assert.False((await _runner.CreateAsync(Guid.NewGuid(), "app", "A", 300, false, default)).Ok);              // no such domain
        Assert.False((await _runner.CreateAsync(_domain, "app", "MX", 300, false, default)).Ok);
        Assert.False((await _runner.CreateAsync(_domain, "app", "A", 59, false, default)).Ok);                      // not faster than a minute
        await _t.Db.ExecAsync("update domains set dns_provider_id = null, challenge = 'http', cert_plan = 'single'", default);
        Assert.Equal("ddns.not_under_domain", (await _runner.CreateAsync(_domain, "app", "A", 300, false, default)).Error!.Code);   // a domain without a provider
    }

    [Fact]
    public async Task The_same_check_runs_at_every_run_and_a_job_whose_domain_lost_its_provider_stops_and_writes_nothing()
    {
        await Setup();
        var job = await Job();
        await _t.Db.ExecAsync("update domains set dns_provider_id = null, challenge = 'http'", default);
        var after = await Run(job);
        Assert.Equal(("stopped", "ddns.not_under_domain"), (after.State, after.StateDetail));
        Assert.Equal(0, _dns.Updates); Assert.Equal(0, _finder.Asked);
    }

    [Fact]
    public async Task The_first_run_changes_a_record_it_may_overwrite_only_when_the_job_was_made_to_keep_the_name_on_the_address()
    {
        await Setup();
        var refused = await Run(await Job("app", "A", keep: false));       // app A holds 203.0.113.21, which this job did not set
        Assert.Equal("changed_elsewhere", refused.State); Assert.Equal(0, _dns.Updates);
        Assert.Equal("203.0.113.21", _dns.Zone.First(z => z.Id == "2").Destination);

        await _runner.DeleteAsync(refused.Id, default);
        var kept = await Run(await Job("app", "A", keep: true));
        Assert.Equal(("ok", "198.51.100.7"), (kept.State, kept.LastValue));
        Assert.Equal("198.51.100.7", _dns.Zone.First(z => z.Id == "2").Destination);
        Assert.Equal(1, await Changes());                                   // the write is in the history, by "ddns"
    }

    [Fact]
    public async Task A_missing_record_is_created_at_the_first_run_only_and_never_again()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        Assert.Equal("ok", job.State); Assert.Contains(_dns.Zone, z => z.Name == "home" && z.Destination == "198.51.100.7");
        _dns.Zone.RemoveAll(z => z.Name == "home");                         // somebody deletes it
        await _t.Db.ExecAsync("update ddns_jobs set last_verify_at = null", default);   // the daily check is due
        var later = await Run(job);
        Assert.Equal(("changed_elsewhere", "ddns.record_gone"), (later.State, later.StateDetail));
        Assert.DoesNotContain(_dns.Zone, z => z.Name == "home");
    }

    [Fact]
    public async Task A_steady_address_costs_no_call_to_the_provider_until_the_daily_check()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        var lists = _dns.Lists; var updates = _dns.Updates;
        for (var i = 0; i < 5; i++) { _clock.Advance(TimeSpan.FromMinutes(5)); job = await Run(job); }
        Assert.Equal((lists, updates), (_dns.Lists, _dns.Updates));
        Assert.Equal(6, _finder.Asked);                                     // the two services are asked, the provider is not
        _clock.Advance(TimeSpan.FromHours(25));
        await Run(job);
        Assert.Equal(lists + 1, _dns.Lists);                                // the daily verification
        Assert.Equal(updates, _dns.Updates);
    }

    [Fact]
    public async Task A_new_address_waits_for_its_second_sight_then_is_written_and_read_back()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        _finder.A = _finder.B = "198.51.100.34";
        job = await Run(job);                                               // first sight
        Assert.Equal("198.51.100.7", job.LastValue); Assert.Equal("198.51.100.7", _dns.Zone.First(z => z.Name == "home").Destination);
        _clock.Advance(TimeSpan.FromSeconds(30)); job = await Run(job);     // too early
        Assert.Equal("198.51.100.7", _dns.Zone.First(z => z.Name == "home").Destination);
        _clock.Advance(TimeSpan.FromSeconds(31)); job = await Run(job);     // the second sight, 61 seconds after the first
        Assert.Equal(("ok", "198.51.100.34"), (job.State, job.LastValue));
        Assert.Equal("198.51.100.34", _dns.Zone.First(z => z.Name == "home").Destination);
    }

    [Fact]
    public async Task Services_that_disagree_or_answer_nonsense_change_nothing_and_the_job_says_so()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        var updates = _dns.Updates;
        _finder.A = "198.51.100.34"; _finder.B = "203.0.113.8";
        job = await Run(job);
        Assert.Equal("uncertain", job.State); Assert.Equal("198.51.100.7", job.LastValue); Assert.Equal(updates, _dns.Updates);
        _finder.A = _finder.B = "10.0.0.5";
        job = await Run(job); Assert.Equal("uncertain", job.State); Assert.Equal(updates, _dns.Updates);
        _finder.A = _finder.B = "198.51.100.7";
        Assert.Equal("ok", (await Run(job)).State);                         // and it recovers by itself
    }

    [Fact]
    public async Task An_address_that_changes_too_often_stops_the_job_until_the_owner_resumes_it()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        var addresses = new[] { "203.0.113.8", "203.0.113.4", "203.0.113.11", "203.0.113.12", "203.0.113.99", "198.51.100.112", "198.51.100.222" };
        foreach (var a in addresses)
        {
            _finder.A = _finder.B = a;
            job = await Run(job); _clock.Advance(TimeSpan.FromSeconds(61)); job = await Run(job); _clock.Advance(TimeSpan.FromSeconds(1));
            if (job.State == "flapping") break;
        }
        Assert.Equal("flapping", job.State);
        Assert.Equal(6, await Changes());                                   // six writes in the hour (the first value counts), the seventh is refused
        var held = _dns.Zone.First(z => z.Name == "home").Destination;
        Assert.NotEqual(addresses[6], held);                                // it holds the last good value
        Assert.Null(await _runner.NextDueAsync(default));                   // a stopped job is not due any more
        await _runner.ResumeAsync(job.Id, default);
        Assert.Equal("new", (await _runner.FindAsync(job.Id, default))!.State);
    }

    [Fact]
    public async Task A_write_that_the_read_back_does_not_confirm_is_an_error_and_backs_off()
    {
        await Setup();
        _dns.DropWrites = true;
        var job = await Run(await Job("home", "A"));
        Assert.Equal(("error", "dns.readback_differs"), (job.State, job.StateDetail));
        Assert.True(job.NextRunAt > _clock.GetUtcNow() + TimeSpan.FromSeconds(30));
        Assert.Equal(1, await Changes("partial"));
    }

    [Fact]
    public async Task Writes_that_keep_failing_are_bounded_the_back_off_grows_and_the_history_does_not_fill_up()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));                         // a last value exists now
        _dns.DropWrites = true; _finder.A = _finder.B = "198.51.100.9";
        var updates = _dns.Updates; var waits = new List<double>();
        for (var i = 0; i < 60 && job.State != "flapping"; i++)
        {
            job = await Run(job);
            waits.Add((job.NextRunAt - _clock.GetUtcNow()).TotalMinutes);
            _clock.Advance(job.NextRunAt - _clock.GetUtcNow() + TimeSpan.FromSeconds(1));
        }
        Assert.Equal("flapping", job.State);                                 // every sent update counted toward the limit, written or not
        Assert.True(_dns.Updates - updates <= 6, (_dns.Updates - updates).ToString());
        Assert.True(await Changes("partial") <= 6);
        Assert.True(waits.Max() > waits.Min() * 2);                          // the wait grew; it was not reset by the step that waits for a second sight
    }

    [Fact]
    public async Task A_write_that_may_have_happened_keeps_its_row_even_beyond_the_limit_of_failed_rows()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        var store = new DdnsStore(_t.Db);
        for (var i = 0; i < DdnsLogic.FlapLimitPerHour; i++) { var id = Ids.New(); await store.BeginChangeAsync(id, _provider, _domain, "example.com", "[]", "x", default); await store.FinishChangeAsync(id, "failed", "dns.unreachable", default); }
        _dns.DropWrites = true; _finder.A = _finder.B = "198.51.100.9";
        job = await Run(job); _clock.Advance(TimeSpan.FromSeconds(61)); await Run(job);
        Assert.Equal(1, await Changes("partial"));                          // a real write leaves its trace
    }

    [Fact]
    public async Task A_domain_row_inside_another_rows_zone_gets_no_ddns_job_no_connection_test_and_no_write_test()
    {
        await Setup();
        var store = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        var sub = (await store.CreateDomainAsync(new DomainData(Guid.Empty, "os.example.com", "single", true, "dns", _provider, true))).Value.Id;
        Assert.Equal("dns.in_parent_zone", (await _runner.CreateAsync(sub, "home", "A", 60, false, default)).Error!.Code);
        Assert.Equal("dns.in_parent_zone", (await _checks.TestWriteAsync(_provider, sub, null, "owner", default)).Error!.Code);
        var test = await _checks.TestAsync(_provider, default);
        Assert.Equal(["example.com"], test!.Domains.Select(d => d.Domain));
    }

    [Fact]
    public async Task One_round_asks_the_address_services_once_per_family_however_many_jobs_are_due()
    {
        await Setup();
        await Job("home", "A"); await Job("www", "A");
        Assert.Equal(2, await _runner.RunDueAsync(default));
        Assert.Equal(1, _finder.Asked);
    }

    [Fact]
    public async Task Test_writing_says_so_when_it_may_have_left_its_record_behind()
    {
        await Setup();
        _dns.FailReads = true;                                              // the read after the create fails: nobody knows whether the record is there
        var r = await _checks.TestWriteAsync(_provider, _domain, null, "owner", default);
        Assert.False(r.Value.Ok);
        Assert.StartsWith("_caddy-write-test (", r.Value.Left);
    }

    [Fact]
    public async Task A_job_that_was_deleted_while_its_run_was_busy_does_not_write_once_more()
    {
        await Setup();
        var job = await Run(await Job("home", "A"));
        _finder.A = _finder.B = "203.0.113.50";
        job = await Run(job); _clock.Advance(TimeSpan.FromSeconds(61));        // the first sight
        var updates = _dns.Updates;
        _dns.OnList = async () => await _runner.DeleteAsync(job.Id, default);   // the owner deletes it while the run reads the zone
        await Run(job);
        Assert.Equal(updates, _dns.Updates);
        Assert.Equal("198.51.100.7", _dns.Zone.First(z => z.Name == "home").Destination);
    }

    [Fact]
    public async Task Changing_a_job_changes_only_what_is_sent_and_keeping_the_name_on_my_address_needs_the_look_again()
    {
        await Setup();
        var job = await Job("home", "A", keep: false);
        await _runner.UpdateAsync(job.Id, 120, false, null, false, default);                 // interval and "switched off" only
        var after = (await _runner.FindAsync(job.Id, default))!;
        Assert.Equal((120, false, false), (after.IntervalSeconds, after.Enabled, after.KeepOnMyAddress));
        await _runner.UpdateAsync(job.Id, null, null, null, false, default);                 // an empty body changes nothing: it does not switch the job on
        after = (await _runner.FindAsync(job.Id, default))!;
        Assert.Equal((120, false), (after.IntervalSeconds, after.Enabled));
        var refused = await _runner.UpdateAsync(job.Id, null, null, true, false, default);   // keep on: not without the look at the first run
        Assert.Equal("ddns.confirm_required", refused.Error!.Code);
        Assert.False((await _runner.FindAsync(job.Id, default))!.KeepOnMyAddress);
        Assert.True((await _runner.UpdateAsync(job.Id, null, null, true, true, default)).Ok);
        Assert.True((await _runner.FindAsync(job.Id, default))!.KeepOnMyAddress);
    }

    [Fact]
    public async Task A_refused_login_stops_the_job_instead_of_trying_again_and_again_and_an_unreachable_provider_backs_off()
    {
        await Setup();
        var job = await Job("home", "A");
        _dns.Failure = new Error(ErrorKind.Failed, "dns.login_failed", "x");
        var stopped = await Run(job);
        Assert.Equal(("stopped", "dns.login_failed"), (stopped.State, stopped.StateDetail));
        Assert.Null(await _runner.NextDueAsync(default));
        await _runner.ResumeAsync(job.Id, default);
        _dns.Failure = new Error(ErrorKind.Failed, "dns.unreachable", "x");
        var one = await Run(job); var first = one.NextRunAt - _clock.GetUtcNow();
        var two = await Run(job); var second = two.NextRunAt - _clock.GetUtcNow();
        Assert.Equal("error", two.State); Assert.True(second > first);       // 1 minute, then 2
    }

    [Fact]
    public async Task A_hand_edit_cannot_touch_the_record_a_job_keeps_and_the_preview_of_the_first_run_says_what_would_happen()
    {
        await Setup();
        var create = await _runner.PreviewAsync(_domain, "home", "A", false, default);
        Assert.Equal(("create", "198.51.100.7"), (create.Value.Action, create.Value.Address));
        Assert.Equal("refuse", (await _runner.PreviewAsync(_domain, "app", "A", false, default)).Value.Action);
        Assert.Equal("change", (await _runner.PreviewAsync(_domain, "app", "A", true, default)).Value.Action);
        _finder.B = "203.0.113.8";
        Assert.Equal("uncertain", (await _runner.PreviewAsync(_domain, "home", "A", false, default)).Value.Action);
        Assert.Equal(0, _dns.Updates);                                      // a preview writes nothing
    }

    [Fact]
    public async Task Test_connection_proves_the_login_and_that_every_domain_of_the_provider_is_a_readable_zone_of_the_account()
    {
        await Setup();
        var ok = await _checks.TestAsync(_provider, default);
        Assert.True(ok!.Ok); Assert.Equal(("example.com", true, 2), (ok.Domains[0].Domain, ok.Domains[0].Ok, ok.Domains[0].Records));
        _dns.MissingZones.Add("example.com");
        var zone = await _checks.TestAsync(_provider, default);
        Assert.False(zone!.Ok); Assert.Equal("dns.zone_not_found", zone.Domains[0].Code);
        _dns.Failure = new Error(ErrorKind.Failed, "dns.login_failed", "x");
        Assert.Equal("dns.login_failed", (await _checks.TestAsync(_provider, default))!.Code);
        Assert.Null(await _checks.TestAsync(Guid.NewGuid(), default));
        Assert.Equal(0, _dns.Updates);                                       // the connection test writes nothing
    }

    [Fact]
    public async Task Test_writing_makes_one_record_reads_it_back_deletes_it_and_leaves_the_zone_as_it_was()
    {
        await Setup();
        var before = _dns.Zone.ToArray();
        var r = await _checks.TestWriteAsync(_provider, _domain, null, "owner", default);
        Assert.True(r.Value.Ok); Assert.Equal(["create:ok", "delete:ok"], r.Value.Steps.ToArray()); Assert.Null(r.Value.Left);
        Assert.Equal(before.Select(x => x.Destination), _dns.Zone.Select(x => x.Destination));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from dns_changes where kind = 'test' and result = 'applied'", default));
    }

    [Fact]
    public async Task Test_writing_refuses_when_a_record_of_that_name_already_exists_and_never_deletes_what_it_did_not_make()
    {
        await Setup();
        _dns.Zone.Add(new("77", ProviderChecks.TestName, "TXT", null, "somebody-elses"));
        var r = await _checks.TestWriteAsync(_provider, _domain, null, "owner", default);
        Assert.Equal("dns.write_test_exists", r.Error!.Code);
        Assert.Contains(_dns.Zone, z => z.Id == "77"); Assert.Equal(0, _dns.Updates);
        _dns.Zone.Clear(); _dns.Zone.Add(new("78", ProviderChecks.TestName.ToUpperInvariant(), "A", null, "192.0.2.1"));   // another type, another spelling: refused too
        Assert.Equal("dns.write_test_exists", (await _checks.TestWriteAsync(_provider, _domain, null, "owner", default)).Error!.Code);
    }

    [Fact]
    public async Task Test_writing_says_which_record_is_left_when_the_delete_fails_and_only_works_for_a_domain_of_that_provider()
    {
        await Setup();
        _dns.RefuseDeletes = true;
        var r = await _checks.TestWriteAsync(_provider, _domain, null, "owner", default);
        Assert.False(r.Value.Ok); Assert.Equal("delete:failed", r.Value.Steps[^1]); Assert.Contains(ProviderChecks.TestName, r.Value.Left);
        Assert.False((await _checks.TestWriteAsync(_provider, Guid.NewGuid(), null, "owner", default)).Ok);
    }
}
