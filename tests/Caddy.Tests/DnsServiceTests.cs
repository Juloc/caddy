using System.Security.Cryptography;
using Base.Core;
using Base.Accounts;
using Base.Data;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>Record changes against a real database and a fake provider that behaves like the real one: what is sent is what was checked, nothing else.</summary>
public sealed class DnsServiceTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly FakeDns _dns = new();
    private DnsService _svc = null!; private Guid _domain, _provider;

    public DnsServiceTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate ddns_jobs, dns_changes, routes, domains, dns_providers cascade", default);
        var store = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        _provider = (await store.CreateProviderAsync("main", "12345", "", "key", "pass")).Value.Id;
        _domain = (await store.CreateDomainAsync(new DomainData(Guid.Empty, "example.com", "single", true, "dns", _provider, true))).Value.Id;
        _dns.Zone = [new("1", "@", "A", null, "203.0.113.200"), new("2", "app", "A", null, "203.0.113.21"), new("3", "_acme-challenge", "TXT", null, "token"), new("4", "@", "MX", 10, "mail.example.com"), new("5", "www", "CNAME", null, "example.com")];
        _svc = new DnsService(_t.Db, store, _dns);
    }

    private static RecordOp Create(DnsRecord r) => new(RecordOpKind.Create, null, r);
    private async Task<DnsApplied> Apply(params RecordOp[] ops)
    {
        var p = await _svc.PreviewAsync(_domain, ops, default);
        Assert.True(p.Ok, p.Error?.Code);
        var a = await _svc.ApplyAsync(_domain, ops, p.Value.Digest, p.Value.ConfirmNames, "change", null, null, "owner", default);
        Assert.True(a.Ok, a.Error?.Code); return a.Value;
    }

    [Theory]
    [InlineData("3")]   // the module's challenge record
    [InlineData("4")]   // MX
    [InlineData("1")]   // the apex A record, which a change by hand asks to be typed for
    [InlineData("2")]   // a record of a name
    public async Task A_create_that_carries_an_id_never_overwrites_the_record_with_that_id(string id)
    {
        await Setup();
        var before = _dns.Zone.ToList();
        var applied = await Apply(Create(new DnsRecord(id, "evil", "TXT", 99, "hello")));
        Assert.Equal("applied", applied.Result);
        Assert.Null(_dns.Sent.Single().After!.Id);                                           // what was sent has no id
        Assert.Null(_dns.Sent.Single().After!.Priority);
        Assert.Equal(before, _dns.Zone.Where(z => before.Any(b => b.Id == z.Id)).ToList());  // every record that was there is as it was
        Assert.Contains(_dns.Zone, z => z.Name == "evil" && z.Destination == "hello");
        var stored = await _t.Db.ScalarAsync<string>("select ops::text from dns_changes order by id desc limit 1", default);
        Assert.DoesNotContain("\"id\":\"" + id + "\"", stored!.Replace(" ", ""));            // and the history does not hold the request's id either
    }

    [Fact]
    public async Task An_update_or_delete_is_sent_as_the_live_record_with_nothing_of_the_request_but_the_new_destination()
    {
        await Setup();
        var live = _dns.Zone[1];
        await Apply(new RecordOp(RecordOpKind.Update, live, live with { Destination = "203.0.113.22", Priority = 5, Id = "1" }));   // an after with another id and a priority
        var sent = _dns.Sent.Single();
        Assert.Equal(("2", null, "203.0.113.22"), (sent.After!.Id, sent.After.Priority, sent.After.Destination));
        Assert.Equal("203.0.113.200", _dns.Zone.First(z => z.Id == "1").Destination);        // the apex A record was not touched
    }

    [Fact]
    public async Task A_change_the_provider_took_whose_read_back_failed_is_unknown_not_failed_and_stays_undoable()
    {
        await Setup();
        _dns.FailReads = true;
        var ops = new[] { Create(new DnsRecord(null, "blog", "A", null, "203.0.113.30")) };
        var p = await _svc.PreviewAsync(_domain, ops, default);
        var a = await _svc.ApplyAsync(_domain, ops, p.Value.Digest, [], "change", null, null, "owner", default);
        Assert.Equal("unknown", a.Value.Result);
        Assert.Contains(_dns.Zone, z => z.Name == "blog");                                       // it was written
        var id = await _t.Db.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1", default);
        _dns.FailReads = false;
        var undo = await _svc.UndoPreviewAsync(id, default);
        Assert.True(undo.Ok, undo.Error?.Code);                                                  // the change can be taken back
    }

    [Fact]
    public async Task Two_applies_with_the_same_digest_cannot_both_send()
    {
        await Setup();
        var ops = new[] { Create(new DnsRecord(null, "blog", "A", null, "203.0.113.30")) };
        var p = await _svc.PreviewAsync(_domain, ops, default);
        var both = await Task.WhenAll(_svc.ApplyAsync(_domain, ops, p.Value.Digest, [], "change", null, null, "a", default), _svc.ApplyAsync(_domain, ops, p.Value.Digest, [], "change", null, null, "b", default));
        Assert.Equal(1, both.Count(r => r.Ok));
        Assert.Equal("dns.changed_since_preview", both.Single(r => !r.Ok).Error!.Code);
        Assert.Equal(1, _dns.Updates); Assert.Single(_dns.Zone, z => z.Name == "blog");
    }

    [Fact]
    public async Task A_certificate_challenge_that_appears_at_that_moment_does_not_turn_a_correct_write_into_partial()
    {
        await Setup();
        _dns.ChallengeAppears = true;
        var applied = await Apply(Create(new DnsRecord(null, "blog", "A", null, "203.0.113.30")));
        Assert.Equal("applied", applied.Result);
    }

    [Fact]
    public async Task A_change_of_a_ddns_job_or_of_another_provider_cannot_be_undone()
    {
        await Setup();
        await Apply(Create(new DnsRecord(null, "blog", "A", null, "203.0.113.30")));
        var change = await _t.Db.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1", default);
        Assert.True((await _svc.UndoPreviewAsync(change, default)).Ok);                         // by hand, same provider: yes
        await _t.Db.ExecAsync("update dns_changes set kind = 'ddns' where id = $1", default, change);
        Assert.Equal("dns.not_undoable", (await _svc.UndoPreviewAsync(change, default)).Error!.Code);
        await _t.Db.ExecAsync("update dns_changes set kind = 'change' where id = $1", default, change);
        Assert.True((await _svc.UndoPreviewAsync(change, default)).Ok);
        var other = Ids.New();
        await _t.Db.ExecAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, 'netcup', 'second', '999', '', $2)", default, other, Array.Empty<byte>());
        await _t.Db.ExecAsync("update dns_changes set provider_id = $2 where id = $1", default, change, other);   // the change was made at another provider than the domain's
        Assert.Equal("dns.not_undoable", (await _svc.UndoPreviewAsync(change, default)).Error!.Code);
    }

    [Fact]
    public async Task An_undo_of_an_update_is_refused_after_a_later_change_of_the_record_and_after_a_day()
    {
        await Setup();
        await Apply(new RecordOp(RecordOpKind.Update, _dns.Zone[1], _dns.Zone[1] with { Destination = "203.0.113.22" }));
        var change = await _t.Db.ScalarAsync<Guid>("select id from dns_changes order by id desc limit 1", default);
        Assert.True((await _svc.UndoPreviewAsync(change, default)).Ok);
        _dns.Zone[1] = _dns.Zone[1] with { Destination = "203.0.113.99" };                       // somebody changed it again
        Assert.Equal("dns.not_undoable", (await _svc.UndoPreviewAsync(change, default)).Error!.Code);
        _dns.Zone[1] = _dns.Zone[1] with { Destination = "203.0.113.22" };
        Assert.True((await _svc.UndoPreviewAsync(change, default)).Ok);
        await _t.Db.ExecAsync("update dns_changes set at = now() - interval '25 hours' where id = $1", default, change);
        Assert.Equal("dns.not_undoable", (await _svc.UndoPreviewAsync(change, default)).Error!.Code);
    }

    [Fact]
    public async Task The_history_row_exists_before_the_send_so_a_crash_leaves_a_trace()
    {
        await Setup();
        long during = -1;
        _dns.OnUpdate = async () => during = await _t.Db.ScalarAsync<long>("select count(*) from dns_changes where result = 'sending'", default);
        await Apply(Create(new DnsRecord(null, "blog", "A", null, "203.0.113.30")));
        Assert.Equal(1, during);                                                                  // it was there while the provider was being written to
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from dns_changes where result = 'sending'", default));   // and it ends in a result
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from dns_changes where result = 'applied'", default));
    }

    [Fact]
    public void An_account_does_not_print_its_key_or_its_password()
    {
        var text = new DnsAccount(Guid.NewGuid(), "12345", "https://p.example.com", "the-key-1234", "the-password-5678", false).ToString();
        Assert.DoesNotContain("the-key-1234", text); Assert.DoesNotContain("the-password-5678", text);
    }

    [Fact]
    public async Task A_route_of_another_domain_row_inside_the_same_zone_is_found_when_a_record_is_deleted()
    {
        await Setup();
        var store = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        var sub = (await store.CreateDomainAsync(new DomainData(Guid.Empty, "sub.example.com", "single", true, "dns", _provider, true))).Value;
        await store.CreateRouteAsync(new RouteData(Guid.NewGuid(), sub.Id, "app", "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null));
        _dns.Zone.Add(new("9", "app.sub", "A", null, "203.0.113.40"));                          // the record of app.sub.example.com, in the zone example.com
        var p = await _svc.PreviewAsync(_domain, [new RecordOp(RecordOpKind.Delete, _dns.Zone.Last(), null)], default);
        Assert.Contains(p.Value.Warnings, w => w.Code == "dns.route_name" && w.Subject == "app.sub.example.com");
        Assert.Equal(["app.sub.example.com"], p.Value.ConfirmNames);                             // and the name has to be typed
    }
}
