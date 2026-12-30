using System.Net;
using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>
/// The apps against a real database (TEST-01): the grants, the door (key, rotation, limits, audit), the state of a host through its whole life, and the apply of an app,
/// which is built from the live revision and never carries what the owner has not applied.
/// </summary>
public sealed class AppFlowTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.UtcNow);
    private const string Address = "203.0.113.7";
    private static readonly ProxySettings Settings1 = new(AppUrl: "https://caddy.example.com", AcmeEmail: "ops@example.com");

    private sealed class FakeSettings : IProxySettingsSource
    {
        public ProxySettings Value = Settings1;
        public Task<ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(Value);
    }

    private SecretBox _box = null!;
    private ProxyStore _proxy = null!;
    private RevisionStore _revisions = null!;
    private AppStore _store = null!;
    private AppLimiter _limiter = null!;
    private AppDoor _door = null!;
    private AppService _service = null!;
    private AppApplier _applier = null!;
    private ApplyEngine _engine = null!;
    private readonly HookLock _lock = new();
    private readonly FakeGateway _gateway = new();
    private readonly FakeData _data = new();
    private readonly FakeSettings _settings = new();
    private Guid _example, _pages;

    public AppFlowTests(TestDb t) { _t = t; }

    /// <summary>A lock that can run something once just before it is taken: what an owner's apply does in the moment between the reading and the lock of an app apply.</summary>
    private sealed class HookLock : IApplyLock
    {
        private readonly FakeLock _inner = new();
        public Func<Task>? BeforeAcquire;
        public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct)
        {
            if (BeforeAcquire is { } hook) { BeforeAcquire = null; await hook(); }
            return await _inner.TryAcquireAsync(ct);
        }
    }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        _box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        _proxy = new ProxyStore(_t.Db, _box);
        _revisions = new RevisionStore(_t.Db);
        _store = new AppStore(_t.Db, new SettingsStore(_t.Db), _clock);
        _limiter = new AppLimiter(_clock);
        _door = new AppDoor(_store, _limiter, _clock);
        _engine = new ApplyEngine(_gateway, _lock, new SnapshotSource(_proxy), _settings, _data, _revisions) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        _applier = new AppApplier(_store, _engine, _revisions, null, _clock, NullLogger<AppApplier>.Instance);
        _service = new AppService(_store, _limiter, _applier, _revisions, _settings, _clock);
        _example = Ids.New(); _pages = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, _example);
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'pages.example.com', 'single', 'http')", default, _pages);
    }

    private static GrantInput Input(IEnumerable<Guid> domains, string name = "pages", string[]? patterns = null, bool any = false, string mode = "public", int max = 20, int perDay = 20) =>
        new(name, "Pages", "up", 9000, false, mode, [.. domains], patterns ?? [], any, max, perDay);

    private async Task<(GrantView Grant, string Key)> MakeGrant(bool any = true, string[]? patterns = null, string mode = "public", int max = 20, int perDay = 20)
    {
        var made = await _store.CreateAsync(Input([_example, _pages], patterns: patterns, any: any, mode: mode, max: max, perDay: perDay));
        Assert.True(made.Ok);
        return made.Value;
    }

    private static DefaultHttpContext Call(string? key, string address = Address, string method = "GET", string path = "/api/apps/v1/grant")
    {
        var c = new DefaultHttpContext();
        c.Connection.RemoteIpAddress = IPAddress.Parse(address);
        c.Request.Method = method; c.Request.Path = path;
        if (key is not null) c.Request.Headers.Authorization = "Bearer " + key;
        return c;
    }

    private async Task<AppPrincipal> Who(string key)
    {
        var ctx = Call(key);
        Assert.True(await _door.CheckAsync(ctx));
        return (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;
    }

    private Task<int> AuditCount(string? result = null) => _t.Db.ScalarAsync<long>("select count(*) from app_audit where $1::text is null or result = $1", default, result).ContinueWith(t => (int)t.Result);

    /// <summary>The owner applies: what is in the tables is what the proxy runs.</summary>
    private async Task OwnerApplies()
    {
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default);
        Assert.True(r.Ok); Assert.Equal(ApplyState.Applied, r.Value.State);
    }

    private async Task WildcardPlan()
    {
        var provider = Ids.New();
        await _t.Db.ExecAsync("insert into dns_providers (id, kind, label, customer_number, secret_box) values ($1, 'netcup', 'p', '1', '\\x00')", default, provider);
        await _t.Db.ExecAsync("update domains set cert_plan = 'wildcard', challenge = 'dns', dns_provider_id = $1 where id = $2", default, provider, _example);
    }

    // ---------- the grant (the owner's side)

    [Fact]
    public async Task A_grant_is_made_with_a_key_that_is_shown_once_and_stored_only_as_a_hash()
    {
        await Setup();
        var (grant, key) = await MakeGrant(patterns: ["site-*"], any: false);
        Assert.StartsWith("cdy_" + grant.KeyId + "_", key);
        Assert.Equal(["example.com", "pages.example.com"], grant.Domains.Select(d => d.Name));
        Assert.Equal(0, grant.RoutesUsed); Assert.True(grant.Enabled); Assert.Null(grant.LastCallAt);
        var stored = await _t.Db.ScalarAsync<byte[]>("select key_hash from app_grants where id = $1", default, grant.Id);
        Assert.Equal(AppKeys.Hash(key), stored);
        var everything = string.Join("|", await _t.Db.QueryAsync("select row_to_json(g)::text from app_grants g", r => r.GetString(0), default));
        Assert.DoesNotContain(key, everything); Assert.DoesNotContain(key[(key.LastIndexOf('_') + 1)..], everything);
        Assert.False((await _store.CreateAsync(Input([_example], patterns: ["x"]))).Ok);                                                   // the name is taken
        Assert.Equal("grant.name_taken", (await _store.CreateAsync(Input([_example], patterns: ["x"]))).Error!.Code);
    }

    [Fact]
    public async Task A_grant_can_be_changed_switched_off_and_deleted_only_when_it_holds_no_routes()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var changed = await _store.UpdateAsync(grant.Id, Input([_example], patterns: ["site-*"], any: false, max: 5, perDay: 3) with { Label = "Pages 2" });
        Assert.Equal(("Pages 2", 5, 3, false), (changed.Value!.Label, changed.Value.MaxRoutes, changed.Value.NewNamesPerDay, changed.Value.AnyName));
        Assert.Equal(["example.com"], changed.Value.Domains.Select(d => d.Name));
        Assert.Null((await _store.UpdateAsync(Guid.NewGuid(), Input([_example], patterns: ["x"]))).Value);

        var who = await Who(key);
        Assert.Equal(201, (await _service.PutAsync(who, "site-a.example.com", false, default)).Status);
        Assert.Equal("grant.domain_in_use", (await _store.UpdateAsync(grant.Id, Input([_pages], patterns: ["site-*"]))).Error!.Code);   // it holds a route on a domain taken out
        Assert.Equal("grant.has_routes", (await _store.DeleteAsync(grant.Id)).Error!.Code);
        Assert.False(await _t.Db.ScalarAsync<bool>("select count(*) = 0 from app_grants", default));
        // a domain a grant uses cannot be deleted until the grant lets go of it
        Assert.False((await _proxy.DeleteDomainAsync(_example)).Ok);

        Assert.True(await _store.SetEnabledAsync(grant.Id, false));
        Assert.False((await _store.FindAsync(grant.Id))!.Enabled);
        Assert.False(await _t.Db.ScalarAsync<bool>("select enabled from routes where made_by = $1", default, grant.Id));                 // its routes are switched off with it
        Assert.True(await _store.SetEnabledAsync(grant.Id, true));

        Assert.True(await _t.Db.OwnerDeletesAsync((await _proxy.RoutesAsync()).Single().Id));
        Assert.True((await _store.DeleteAsync(grant.Id)).Value);
        Assert.Empty(await _store.GrantsAsync());
        Assert.False((await _store.DeleteAsync(grant.Id)).Value);
    }

    // ---------- the door

    [Fact]
    public async Task Only_the_key_opens_the_door_and_every_wrong_call_is_written_down()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var ctx = Call(key);
        Assert.True(await _door.CheckAsync(ctx));
        Assert.Equal(grant.Id, ((AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!).Grant.Id);
        var secret = key[(key.LastIndexOf('_') + 1)..];
        var wrong = new[] { null, "", "Bearer-less", key + "x", key[..^1], $"cdy_{grant.KeyId}_{new string('A', 43)}", "cdy_0000000000_" + secret, "cdy_garbage" };
        foreach (var w in wrong) { var c = Call(w); Assert.False(await _door.CheckAsync(c)); Assert.Null(c.Items[AppDoor.PrincipalKey]); }
        Assert.Equal(wrong.Length, await AuditCount("unauthorized"));
        Assert.True(await _t.Db.ScalarAsync<long>("select count(*) from app_audit where grant_id = $1 and result = 'unauthorized'", default, grant.Id) >= 1);   // a call with a known id is written to the grant
        Assert.Contains(await _t.Db.QueryAsync("select key_id from app_audit", r => r.GetString(0), default), id => id == grant.KeyId);   // by key id when it is known
        Assert.DoesNotContain(key, string.Join("|", await _t.Db.QueryAsync("select row_to_json(a)::text from app_audit a", r => r.GetString(0), default)));
    }

    [Fact]
    public async Task A_switched_off_grant_still_authenticates_so_the_app_can_read_why()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        await _store.SetEnabledAsync(grant.Id, false);
        var who = await Who(key);
        Assert.False(who.Grant.View.Enabled);
        var answer = await _service.PutAsync(who, "site-a.example.com", false, default);
        Assert.Equal(("refused", "grant_disabled"), (((RouteAnswer)answer.Body!).State, ((RouteAnswer)answer.Body!).Reason));
    }

    [Fact]
    public async Task A_rotated_key_works_at_once_and_the_old_one_for_ten_more_minutes()
    {
        await Setup();
        var (grant, oldKey) = await MakeGrant();
        var newKey = (await _store.RotateKeyAsync(grant.Id))!;
        Assert.NotEqual(oldKey, newKey); Assert.Equal(grant.KeyId, AppKeys.KeyIdOf(newKey));
        Assert.True(await _door.CheckAsync(Call(newKey)));
        Assert.True(await _door.CheckAsync(Call(oldKey)));
        _clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True(await _door.CheckAsync(Call(oldKey)));
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(await _door.CheckAsync(Call(oldKey)));
        Assert.True(await _door.CheckAsync(Call(newKey)));
        // a second rotation: the key before the last one is gone at once, only the one before it is still allowed
        var third = (await _store.RotateKeyAsync(grant.Id))!;
        Assert.False(await _door.CheckAsync(Call(oldKey)));
        Assert.True(await _door.CheckAsync(Call(newKey))); Assert.True(await _door.CheckAsync(Call(third)));
        Assert.Null(await _store.RotateKeyAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task More_than_ten_wrong_keys_from_an_address_close_the_door_without_looking_at_the_key_again()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        for (var i = 0; i < 10; i++) Assert.False(await _door.CheckAsync(Call("cdy_0123456789_wrong")));
        Assert.False(await _door.CheckAsync(Call("cdy_0123456789_wrong")));                         // the eleventh closes it: still 401, written once as "blocked"
        Assert.Equal(1, await AuditCount("unauthorized:blocked"));
        var blocked = Call(key);                                                                   // even the right key is not checked now: it goes on to the 429
        Assert.True(await _door.CheckAsync(blocked));
        Assert.True(blocked.Items[AppDoor.LimitedKey] is int wait and > 0 and <= 60);
        Assert.Null(blocked.Items[AppDoor.PrincipalKey]);
        Assert.Equal(11, await AuditCount());                                                      // a blocked call is not written for every request
        var elsewhere = Call(key, "203.0.113.99"); Assert.True(await _door.CheckAsync(elsewhere)); Assert.NotNull(elsewhere.Items[AppDoor.PrincipalKey]);
        _clock.Advance(TimeSpan.FromSeconds(61));
        var later = Call(key); Assert.True(await _door.CheckAsync(later)); Assert.NotNull(later.Items[AppDoor.PrincipalKey]);
    }

    private Task<List<AuditRow>> AuditOfAsync(Guid grantId) =>
        _t.Db.QueryAsync("select id, at, key_id, address, call, host, result from app_audit where grant_id = $1 order by at desc, id desc",
            r => new AuditRow(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6)), default, grantId);

    [Fact]
    public async Task A_call_is_written_down_with_the_key_the_address_the_host_and_the_result_and_notes_the_last_call()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        await _store.AuditAsync(grant.Id, who.KeyId, who.Address, "PUT /routes/{host}", "site-a.example.com", "created");
        var row = Assert.Single(await AuditOfAsync(grant.Id));
        Assert.Equal((grant.KeyId, Address, "PUT /routes/{host}", "site-a.example.com", "created"), (row.KeyId, row.Address, row.Call, row.Host, row.Result));
        Assert.NotNull((await _store.FindAsync(grant.Id))!.LastCallAt);
        _clock.Advance(TimeSpan.FromDays(91));
        await _store.AuditAsync(grant.Id, who.KeyId, who.Address, "GET /grant", null, "ok");
        Assert.Equal(1, await _store.TrimAuditAsync());                                              // 90 days
        Assert.Equal("GET /grant", Assert.Single(await AuditOfAsync(grant.Id)).Call);
    }

    // ---------- the ask

    [Fact]
    public async Task An_ask_is_idempotent_by_host_a_change_of_protected_is_a_change_and_the_route_has_what_the_grant_says()
    {
        await Setup();
        var (grant, key) = await MakeGrant(patterns: ["site-*"], any: false);
        var who = await Who(key);
        var first = await _service.PutAsync(who, "site-a.example.com", false, default);
        Assert.Equal(201, first.Status); Assert.Equal("asked", ((RouteAnswer)first.Body!).State);
        var again = await _service.PutAsync(who, "site-a.example.com", false, default);
        Assert.Equal(200, again.Status); Assert.Equal("unchanged", again.Audit);
        var route = Assert.Single(await _proxy.RoutesAsync());
        Assert.Equal(("site-a", "proxy", "up", 9000, true, "inherit", grant.Id, false), (route.Label, route.Kind, route.UpstreamHost, route.UpstreamPort, route.PreserveHost, route.CertSource, route.MadeBy, route.Protected));   // the visitor's own Host goes on
        Assert.Equal(1, await _service.PutAsync(who, "site-b.example.com", false, default) is { Status: 201 } ? 1 : 0);
        // the mode of the grant is public: protected is not what it allows
        var refused = await _service.PutAsync(who, "site-a.example.com", true, default);
        Assert.Equal(("refused", "mode_not_allowed"), (((RouteAnswer)refused.Body!).State, ((RouteAnswer)refused.Body!).Reason));
        Assert.Equal(200, refused.Status);
        Assert.Equal("asked", ((RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!).State);                      // the route it has stays as it was
    }

    [Fact]
    public async Task A_refused_ask_is_an_answer_with_a_reason_that_stays_readable_and_a_bad_host_is_a_400()
    {
        await Setup();
        var (_, key) = await MakeGrant(patterns: ["site-*"], any: false);
        var who = await Who(key);
        var refused = await _service.PutAsync(who, "other.example.com", false, default);
        Assert.Equal((200, "refused", "name_not_allowed"), (refused.Status, ((RouteAnswer)refused.Body!).State, ((RouteAnswer)refused.Body!).Reason));
        Assert.Empty(await _proxy.RoutesAsync());                                                                                              // nothing was made
        var read = await _service.GetAsync(who, "other.example.com", default);
        Assert.Equal((200, "name_not_allowed"), (read.Status, ((RouteAnswer)read.Body!).Reason));
        Assert.Equal(404, (await _service.GetAsync(who, "never.example.com", default)).Status);                                                // never asked: not this app's host
        Assert.Equal("not_in_grant", ((RouteAnswer)(await _service.PutAsync(who, "site-a.foreign.test", false, default)).Body!).Reason);
        foreach (var bad in new[] { "Site-a.example.com", "site-a.example.com:443", "*.example.com", "example.com", "a.b.example.com", "site_a.example.com" })
        {
            var r = await _service.PutAsync(who, bad, false, default);
            Assert.Equal((400, "invalid_host"), (r.Status, ((RouteAnswer)r.Body!).Reason));
            if (bad is "Site-a.example.com" or "site-a.example.com:443" or "*.example.com" or "site_a.example.com")   // not a name at all: 400 for every call
            { Assert.Equal(400, (await _service.GetAsync(who, bad, default)).Status); Assert.Equal(400, (await _service.DeleteAsync(who, bad, default)).Status); }
            else { Assert.Equal(404, (await _service.GetAsync(who, bad, default)).Status); Assert.Equal(204, (await _service.DeleteAsync(who, bad, default)).Status); }   // a name that is not the app's
        }
        // a new ask for the refused host clears the refusal and is an ordinary ask
        await _store.UpdateAsync((await _store.GrantsAsync()).Single().Id, Input([_example, _pages], patterns: ["site-*", "other"]));
        Assert.Equal(201, (await _service.PutAsync(who, "other.example.com", false, default)).Status);
        Assert.DoesNotContain(await _store.RefusedOfAsync(who.Grant.Id), r => r.Host == "other.example.com");
    }

    [Fact]
    public async Task A_name_of_the_owner_of_another_app_or_a_wildcard_is_one_answer_and_the_limits_refuse_with_limit_reached()
    {
        await Setup();
        var (_, key) = await MakeGrant(max: 2, perDay: 3);
        var who = await Who(key);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'mine', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, '*', 'proxy', 'x', 1)", default, Ids.New(), _pages);
        Assert.Equal("name_unavailable", ((RouteAnswer)(await _service.PutAsync(who, "mine.example.com", false, default)).Body!).Reason);       // the owner's route
        Assert.Equal("name_unavailable", ((RouteAnswer)(await _service.PutAsync(who, "any.pages.example.com", false, default)).Body!).Reason);  // covered by the owner's wildcard
        Assert.Equal("name_unavailable", ((RouteAnswer)(await _service.PutAsync(who, "www.example.com", false, default)).Body!).Reason);       // reserved by default
        Assert.Equal("name_unavailable", ((RouteAnswer)(await _service.PutAsync(who, "mail.example.com", false, default)).Body!).Reason);
        Assert.Equal(201, (await _service.PutAsync(who, "a.example.com", false, default)).Status);
        Assert.Equal(201, (await _service.PutAsync(who, "b.example.com", false, default)).Status);
        Assert.Equal("limit_reached", ((RouteAnswer)(await _service.PutAsync(who, "c.example.com", false, default)).Body!).Reason);             // the maximum of two
        Assert.Equal(200, (await _service.PutAsync(who, "a.example.com", false, default)).Status);                                               // what it holds is no new name
    }

    [Fact]
    public async Task The_daily_cap_of_new_names_counts_names_that_were_made_and_given_up_again()
    {
        await Setup();
        var (_, key) = await MakeGrant(max: 10, perDay: 2);
        var who = await Who(key);
        foreach (var name in new[] { "a", "b" })
        {
            var r = await _service.PutAsync(who, $"{name}.example.com", false, default);
            Assert.Equal(201, r.Status);
            Assert.Equal(202, (await _service.DeleteAsync(who, $"{name}.example.com", default)).Status);   // marked; the worker deletes a row that never went live
        }
        Assert.Equal("limit_reached", ((RouteAnswer)(await _service.PutAsync(who, "c.example.com", false, default)).Body!).Reason);
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(201, (await _service.PutAsync(who, "c.example.com", false, default)).Status);
    }

    [Fact]
    public async Task The_rate_limit_of_changes_stops_a_change_before_anything_is_written()
    {
        await Setup();
        var (_, key) = await MakeGrant(max: 100, perDay: 100);
        var who = await Who(key);
        await WildcardPlan();                                                                                                                    // (a single-certificate domain allows five new names a day)
        for (var i = 0; i < 10; i++) Assert.Equal(201, (await _service.PutAsync(who, $"n{i}.example.com", false, default)).Status);
        var over = await _service.PutAsync(who, "n10.example.com", false, default);
        Assert.Equal(429, over.Status); Assert.InRange(over.RetryAfter, 1, 60);
        Assert.Equal(10, (await _proxy.RoutesAsync()).Count);                                                                                    // nothing written
        Assert.Equal(200, (await _service.PutAsync(who, "n0.example.com", false, default)).Status);                                              // an ask that changes nothing is not a change
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(201, (await _service.PutAsync(who, "n10.example.com", false, default)).Status);
    }

    // ---------- the life of a host and the apply of an app

    [Fact]
    public async Task An_app_apply_is_built_from_the_live_revision_and_never_carries_what_the_owner_has_not_applied()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        // the owner's applied state: one route of his own
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'owner', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await OwnerApplies();
        var liveBefore = (await _revisions.LiveAsync(default)).RevisionId!.Value;
        Assert.Equal(Settings1, await _revisions.SettingsAsync(liveBefore, default));                                                           // every revision keeps its settings

        // the owner's unapplied work: a new route, an edited domain, another setting
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'draft', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await _t.Db.ExecAsync("update domains set cover_apex = false where id = $1", default, _example);
        _settings.Value = Settings1 with { AcmeStaging = true, AcmeEmail = "other@example.com" };

        Assert.Equal(201, (await _service.PutAsync(who, "site-a.example.com", false, default)).Status);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));

        var live = await _revisions.LiveAsync(default);
        Assert.NotEqual(liveBefore, live.RevisionId);
        var revision = (await _revisions.FindAsync(live.RevisionId!.Value, default))!;
        Assert.Equal(("app", "Pages (App)", "applied"), (revision.Kind, revision.ActorName, revision.State));
        Assert.Equal([new ReasonItem("added", "pages", "site-a.example.com", false)], RevisionReason.Parse(revision.Reason)!.Items);                  // data, said in the reader's language by the page (I18N-01)
        Assert.Equal(["route.added"], revision.Changes!.Select(c => c.Code));                                                                    // only what the app did
        Assert.Equal(Settings1, await _revisions.SettingsAsync(live.RevisionId.Value, default));                                                 // yesterday's settings, not today's
        var data = (await _revisions.DataAsync(live.RevisionId.Value, default))!;
        Assert.Equal(["owner", "site-a"], data.Routes.Select(r => r.Label).Order());                                                             // no 'draft'
        Assert.True(data.Domains.Single(d => d.Id == _example).CoverApex);                                                                      // the live row of the domain, not the edited one
        Assert.DoesNotContain("draft.example.com", _gateway.Running);
        Assert.Contains("site-a.example.com", _gateway.Running);
        Assert.Contains("{http.request.host}", _gateway.Running);                                                                                // the visitor's Host goes to the upstream
        Assert.DoesNotContain("other@example.com", _gateway.Running);

        // the owner's draft is still pending and the app's route is not part of it
        var pending = Changes.Compute(await _revisions.LiveDataAsync(default), await _proxy.SnapshotAsync());
        Assert.Equal(["domain.changed", "route.added"], pending.Select(c => c.Code).Order());
        Assert.Equal("draft.example.com", pending.Single(c => c.Code == "route.added").Subject);
        Assert.Equal(grant.Id, (await _proxy.RoutesAsync()).Single(r => r.Label == "site-a").MadeBy);

        // the state: live, no certificate yet, then a valid one
        var state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("cert_pending", "pending"), (state.State, state.Certificate!.State));
        await _t.Db.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, checked_at) values ('site-a.example.com', 'site-a.example.com', 'CA', now() - interval '1 day', now() + interval '60 days', '{site-a.example.com}', now())", default);
        state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("active", "valid"), (state.State, state.Certificate!.State)); Assert.NotNull(state.Certificate.NotAfter);
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));                                                                   // nothing more to do
    }

    [Fact]
    public async Task An_app_apply_that_would_need_a_revision_without_settings_or_a_drifted_proxy_applies_nothing()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'owner', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await OwnerApplies();
        var liveId = (await _revisions.LiveAsync(default)).RevisionId!.Value;

        // 1 the live proxy was changed by hand
        _gateway.Running = """{"admin":{"listen":"unix//run/caddy/admin/admin.sock|0660"},"apps":{}}""";
        Assert.Equal(201, (await _service.PutAsync(who, "site-a.example.com", false, default)).Status);
        var loads = _gateway.Loads.Count;
        Assert.Equal(AppRound.Blocked, await _applier.RunRoundAsync(default));
        Assert.Equal(loads, _gateway.Loads.Count);                                                                                               // nothing was loaded
        var state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("asked", "blocked_by_drift"), (state.State, state.Reason));                                                                // asked, and says why it waits
        Assert.True(_applier.IsBlocked(liveId));

        // 2 an old revision without a settings snapshot
        _gateway.Running = (await _revisions.ConfigAsync(liveId, default))!;
        await _t.Db.ExecAsync("update revisions set settings = null where id = $1", default, liveId);
        Assert.Equal(AppRound.Blocked, await _applier.RunRoundAsync(default));
        Assert.Equal(loads, _gateway.Loads.Count);
        // the owner's next apply makes a revision with a snapshot, takes the asked route along and ends the block
        await OwnerApplies();
        Assert.Contains("site-a.example.com", _gateway.Running);
        Assert.False(_applier.IsBlocked((await _revisions.LiveAsync(default)).RevisionId));
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task A_proxy_that_refuses_the_load_refuses_the_ask_with_apply_failed_and_changes_nothing()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'owner', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await OwnerApplies();
        var before = _gateway.Running;
        Assert.Equal(201, (await _service.PutAsync(who, "site-a.example.com", false, default)).Status);
        _gateway.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "no"));
        Assert.Equal(AppRound.Failed, await _applier.RunRoundAsync(default));
        Assert.Equal(before, _gateway.Running);
        var state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("refused", "apply_failed"), (state.State, state.Reason));
        Assert.Single(await _proxy.RoutesAsync());                                                                                               // the route was not made
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task A_route_the_owner_deletes_is_removed_by_owner_until_the_app_asks_again()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        Assert.Equal(201, (await _service.PutAsync(who, "site-a.example.com", false, default)).Status);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        var route = (await _proxy.RoutesAsync()).Single();
        Assert.True(await _t.Db.OwnerDeletesAsync(route.Id));
        var state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("refused", "removed_by_owner"), (state.State, state.Reason));
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));                                                                   // an owner's delete is the owner's apply, not the app's
        Assert.Contains("site-a.example.com", _gateway.Running);
        var early = await _service.PutAsync(who, "site-a.example.com", false, default);                                                          // the name still runs for the owner until he applies
        Assert.Equal("name_unavailable", ((RouteAnswer)early.Body!).Reason);
        await OwnerApplies();
        var again = await _service.PutAsync(who, "site-a.example.com", false, default);                                                          // the app asks again: an ordinary ask
        Assert.Equal((201, "asked"), (again.Status, ((RouteAnswer)again.Body!).State));
        Assert.Empty(await _store.RefusedOfAsync(who.Grant.Id));
    }

    [Fact]
    public async Task A_route_the_owner_switches_off_is_refused_and_a_back_to_revision_without_it_is_a_delete_by_the_owner()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        var empty = (await _revisions.LiveAsync(default)).RevisionId!.Value;
        await _service.PutAsync(who, "site-a.example.com", false, default);
        await _applier.RunRoundAsync(default);
        var route = (await _proxy.RoutesAsync()).Single();
        await _proxy.UpdateRouteAsync(route with { Enabled = false });
        var off = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("refused", "removed_by_owner"), (off.State, off.Reason));
        Assert.True((await _proxy.UpdateRouteAsync(route with { Enabled = true })).Ok);
        Assert.Equal("cert_pending", ((RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!).State);

        // "back to this revision" (before the route existed) takes the route away: the app sees removed_by_owner
        var data = (await _revisions.DataAsync(empty, default))!;
        Assert.True((await _revisions.RestoreDataAsync(data, default)).Ok);
        Assert.Empty(await _proxy.RoutesAsync());
        var gone = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("refused", "removed_by_owner"), (gone.State, gone.Reason));
        Assert.Equal(grant.Id, who.Grant.Id);
    }

    [Fact]
    public async Task A_delete_by_the_app_is_removing_until_it_is_live_and_then_the_host_is_gone()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        await _service.PutAsync(who, "site-a.example.com", false, default);
        await _service.PutAsync(who, "site-b.example.com", false, default);
        Assert.Equal(202, (await _service.DeleteAsync(who, "site-b.example.com", default)).Status);                                              // not live yet: marked, the worker deletes the row
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.Equal(404, (await _service.GetAsync(who, "site-b.example.com", default)).Status);
        Assert.Contains("site-a.example.com", _gateway.Running); Assert.DoesNotContain("site-b.example.com", _gateway.Running);

        var removing = await _service.DeleteAsync(who, "site-a.example.com", default);
        Assert.Equal((202, "removing"), (removing.Status, ((RouteAnswer)removing.Body!).State));
        Assert.Equal("removing", ((RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!).State);
        Assert.Equal(202, (await _service.DeleteAsync(who, "site-a.example.com", default)).Status);                                              // idempotent while it waits
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.DoesNotContain("site-a.example.com", _gateway.Running);
        Assert.Equal(404, (await _service.GetAsync(who, "site-a.example.com", default)).Status);                                                 // after the removal is live the host is 404
        Assert.Empty(await _proxy.RoutesAsync());
        Assert.Equal(204, (await _service.DeleteAsync(who, "site-a.example.com", default)).Status);                                              // a host that is gone answers 204
        Assert.Equal(204, (await _service.DeleteAsync(who, "never.example.com", default)).Status);
        var kinds = (await _revisions.ListAsync(new PageRequest(10, null), default)).Items.Select(r => r.Kind).ToArray();
        Assert.Equal(["app", "app", "apply"], kinds.Take(3));                                                                                     // one revision per apply of apps
    }

    [Fact]
    public async Task Switching_a_grant_off_takes_its_routes_out_of_the_proxy_and_they_stay_listed_as_grant_disabled()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        await _service.PutAsync(who, "site-a.example.com", false, default);
        await _applier.RunRoundAsync(default);
        Assert.Contains("site-a.example.com", _gateway.Running);

        await _store.SetEnabledAsync(grant.Id, false);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.DoesNotContain("site-a.example.com", _gateway.Running);                                                                           // gone from the proxy, at once
        Assert.Single(await _proxy.RoutesAsync());                                                                                                // still in the tables, switched off
        var state = (RouteAnswer)(await _service.GetAsync(await Who(key), "site-a.example.com", default)).Body!;
        Assert.Equal(("refused", "grant_disabled"), (state.State, state.Reason));
        Assert.Empty(Changes.Compute(await _revisions.LiveDataAsync(default), await _proxy.SnapshotAsync()));                                    // nothing pending for the owner
        var list = (await _service.ListAsync(await Who(key), default)).Body!;
        Assert.Contains("grant_disabled", System.Text.Json.JsonSerializer.Serialize(list));
        // the owner's list marks it and a revision names the app as the actor
        Assert.Equal("Pages (App)", (await _revisions.ListAsync(new PageRequest(1, null), default)).Items.Single().ActorName);
        Assert.Equal("grant.has_routes", (await _store.DeleteAsync(grant.Id)).Error!.Code);
    }

    [Fact]
    public async Task The_owner_cannot_change_a_route_of_an_app_except_to_switch_it_off_and_the_list_names_the_app()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        await _service.PutAsync(who, "site-a.example.com", false, default);
        var route = (await _proxy.RoutesAsync()).Single();
        Assert.Equal(new Dictionary<Guid, string> { [grant.Id] = "Pages" }, await _proxy.AppLabelsAsync([grant.Id]));
        Assert.False(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(null, null, null, null, null, false, null, null, null, null, null, null, null, null, null, null, null, null), route));
        Assert.True(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(null, "other", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null), route));
        Assert.True(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(null, null, null, null, null, null, null, "evil", null, null, null, null, null, null, null, null, null, null), route));
        Assert.True(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(null, null, null, null, null, null, null, null, 1, null, null, null, null, null, null, null, null, null), route));
        Assert.True(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, true), route));
        Assert.False(ProxyInput.ChangesMoreThanEnabled(new RouteRequest(route.DomainId, "site-a", "/", "proxy", 0, true, "inherit", "up", 9000, false, false, true, null, false, null, null, null, "", false), route));   // the same values are no change
    }

    // ---------- the findings of the security review

    [Fact]
    public async Task An_owner_apply_that_seals_between_reading_and_the_lock_is_never_taken_back_by_an_app_apply()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        await _service.PutAsync(who, "site-a.example.com", false, default);
        // the owner makes and applies a route in the very moment the app apply has read the live revision and is about to take the lock
        _lock.BeforeAcquire = async () =>
        {
            await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'later', 'proxy', 'x', 1)", default, Ids.New(), _example);
            var owners = await _proxy.SnapshotAsync();                                                           // (this apply of his does not have the app's ask: it is a draft of his own)
            var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true, Snapshot: owners with { Routes = [.. owners.Routes.Where(x => x.MadeBy is null)] }), default);
            Assert.Equal(ApplyState.Applied, r.Value.State);
        };
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));                                  // the first try was refused (stale_base), the second was built from the new live revision
        Assert.Contains("later.example.com", _gateway.Running);                                                  // the owner's apply is still there
        Assert.Contains("site-a.example.com", _gateway.Running);
        var data = (await _revisions.LiveDataAsync(default))!;
        Assert.Equal(["later", "site-a"], data.Routes.Select(r => r.Label).Order());
    }

    [Fact]
    public async Task An_apply_built_from_an_old_revision_is_refused_by_the_engine_without_loading_anything()
    {
        await Setup();
        await OwnerApplies();
        var old = (await _revisions.LiveAsync(default)).RevisionId;
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'x', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await OwnerApplies();
        var loads = _gateway.Loads.Count;
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "app", "", Snapshot: await _proxy.SnapshotAsync(), Kind: "app", ExpectLiveRevision: old), default);
        Assert.Equal("apply.stale_base", r.Error!.Code);
        Assert.Equal(loads, _gateway.Loads.Count);
    }

    [Fact]
    public async Task An_app_apply_that_would_rewrite_secret_files_leaves_the_asks_asked_as_blocked_by_drift()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await OwnerApplies();
        await _service.PutAsync(who, "site-a.example.com", false, default);
        _data.WouldChangeSecrets = true;                                                                         // the owner has new credentials that are not applied yet
        var loads = _gateway.Loads.Count;
        Assert.Equal(AppRound.Blocked, await _applier.RunRoundAsync(default));
        Assert.Equal(loads, _gateway.Loads.Count);
        var state = (RouteAnswer)(await _service.GetAsync(who, "site-a.example.com", default)).Body!;
        Assert.Equal(("asked", "blocked_by_drift"), (state.State, state.Reason));
        _data.WouldChangeSecrets = false;
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task The_secret_files_are_only_looked_at_by_an_app_apply_and_a_changed_credential_stops_it()
    {
        await Setup();
        var dir = Path.Combine(Path.GetTempPath(), "caddy-secrets-" + Ids.Token(6));
        try
        {
            var provider = (await _proxy.CreateProviderAsync("p", "123", "", "key-1", "pass-1")).Value;
            await _t.Db.ExecAsync("update domains set cert_plan = 'wildcard', challenge = 'dns', dns_provider_id = $1 where id = $2", default, provider.Id, _example);
            var files = new SecretFiles(_proxy, new Caddy.Gate.GateService(_t.Db, _box, _settings, _clock, _revisions));
            var snapshot = await _proxy.SnapshotAsync();
            var settings = Settings1 with { SecretDirectory = dir };
            Assert.Equal("secrets.would_change", (await files.SyncAsync(snapshot, settings, default, readOnly: true)).Error!.Code);        // no file yet
            Assert.False(Directory.Exists(dir));                                                                                              // and nothing was made
            Assert.True((await files.SyncAsync(snapshot, settings, default)).Ok);                                                            // the owner's apply writes them
            Assert.True((await files.SyncAsync(snapshot, settings, default, readOnly: true)).Ok);                                            // nothing differs: an app apply may go on
            await _proxy.UpdateProviderAsync(provider.Id, "p", "123", "", "key-2", "pass-2");                                                // new credentials, not applied
            var before = Directory.EnumerateFiles(dir).Select(f => File.ReadAllText(f)).Order().ToArray();
            Assert.Equal("secrets.would_change", (await files.SyncAsync(snapshot, settings, default, readOnly: true)).Error!.Code);
            Assert.Equal(before, Directory.EnumerateFiles(dir).Select(f => File.ReadAllText(f)).Order().ToArray());                         // the files are as they were
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_changes_of_a_day_are_capped_per_grant()
    {
        await Setup();
        var made = await _store.CreateAsync(Input([_example], any: true) with { ChangesPerDay = 3 });
        var who = await Who(made.Value.Key);
        Assert.Equal(201, (await _service.PutAsync(who, "a.example.com", false, default)).Status);
        Assert.Equal(201, (await _service.PutAsync(who, "b.example.com", false, default)).Status);
        Assert.Equal(202, (await _service.DeleteAsync(who, "a.example.com", default)).Status);                    // the third change
        await _store.AuditAsync(who.Grant.Id, who.KeyId, who.Address, "DELETE", "a.example.com", "removing");     // (what the endpoint writes after the call)
        var over = await _service.PutAsync(who, "c.example.com", false, default);
        Assert.Equal("limit_reached", ((RouteAnswer)over.Body!).Reason);
        Assert.Equal(429, (await _service.DeleteAsync(who, "b.example.com", default)).Status);
        Assert.Equal(3600, (await _service.DeleteAsync(who, "b.example.com", default)).RetryAfter);
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(201, (await _service.PutAsync(who, "c.example.com", false, default)).Status);
    }

    [Fact]
    public async Task Two_asks_at_once_cannot_both_take_the_last_place_and_a_disabled_grant_is_looked_at_under_the_lock()
    {
        await Setup();
        var (grant, key) = await MakeGrant(max: 1);
        var who = await Who(key);
        var domain = (await _proxy.DomainsAsync()).Single(d => d.Id == _example);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => _store.PutRouteAsync(grant, domain, "n" + i, false, () => true, who.KeyId, who.Address)));
        Assert.Equal(1, results.Count(r => r == AppStore.PutResult.Created));
        Assert.Equal(5, results.Count(r => r == AppStore.PutResult.LimitReached));
        Assert.Single(await _proxy.RoutesAsync());
        await _store.SetEnabledAsync(grant.Id, false);
        Assert.Equal(AppStore.PutResult.GrantDisabled, await _store.PutRouteAsync(grant, domain, "late", false, () => true, who.KeyId, who.Address));   // the view said enabled, the row says not
    }

    [Fact]
    public async Task A_route_an_app_asked_to_delete_or_of_a_switched_off_grant_is_never_in_the_wanted_state_and_back_to_gives_routes_to_the_owner()
    {
        await Setup();
        var (grant, key) = await MakeGrant();
        var who = await Who(key);
        await _service.PutAsync(who, "a.example.com", false, default);
        await _service.PutAsync(who, "b.example.com", false, default);
        Assert.Equal(2, (await _proxy.SnapshotAsync()).Routes.Count);
        await _service.DeleteAsync(who, "a.example.com", default);
        Assert.Equal(["b"], (await _proxy.SnapshotAsync()).Routes.Select(r => r.Label));                           // the owner's apply cannot make a deleted one live
        await _store.SetEnabledAsync(grant.Id, false);
        Assert.Empty((await _proxy.SnapshotAsync()).Routes);                                                       // nor one of a switched-off grant
        // even a route of the old data that says it is enabled and made by this grant
        var b = (await _proxy.RoutesAsync()).Single(r => r.Label == "b");
        Assert.Empty(ProxyStore.RestorableRoutes([b with { Enabled = true }], await _proxy.DisabledGrantsAsync()));
        await _store.SetEnabledAsync(grant.Id, true);
        var restorable = Assert.Single(ProxyStore.RestorableRoutes([b], await _proxy.DisabledGrantsAsync()));
        Assert.Null(restorable.MadeBy);                                                                            // an old route is the owner's own, whatever today's grant says
    }

    [Fact]
    public async Task Back_to_a_revision_says_so_instead_of_failing_when_a_domain_name_clashes()
    {
        await Setup();
        var (_, _) = await MakeGrant();
        var clash = new DomainData(Ids.New(), "example.com", "single", true, "http", null, true);                   // the name of a domain that a grant holds, with another id
        var r = await _revisions.RestoreDataAsync(new Snapshot([], [clash], []), default);
        Assert.Equal("back_to.conflict", r.Error!.Code);
        Assert.Equal(2, (await _proxy.DomainsAsync()).Count);                                                      // nothing changed
    }

    [Fact]
    public async Task Rotating_without_overlap_ends_the_old_key_at_once_and_a_wrong_key_never_counts_as_a_call()
    {
        await Setup();
        var (grant, oldKey) = await MakeGrant();
        var newKey = (await _store.RotateKeyAsync(grant.Id, overlap: false))!;
        Assert.False(await _door.CheckAsync(Call(oldKey)));
        Assert.True(await _door.CheckAsync(Call(newKey)));
        Assert.Null((await _store.FindAsync(grant.Id))!.LastCallAt);                                                // a wrong key (known id) did not note a call, and a check alone does not
        await _store.AuditAsync(grant.Id, grant.KeyId, Address, "GET /grant", null, "ok");
        Assert.NotNull((await _store.FindAsync(grant.Id))!.LastCallAt);
    }

    [Fact]
    public async Task The_door_goes_by_the_address_that_is_connected_never_by_a_header_and_audit_rows_of_wrong_keys_are_bounded()
    {
        await Setup();
        await MakeGrant();
        var c = Call("cdy_0123456789_bad");
        c.Request.Headers["X-Forwarded-For"] = "198.51.100.77";
        c.Items[AppDoor.PeerKey] = IPAddress.Parse("203.0.113.50");
        Assert.Equal("203.0.113.50", AppDoor.Peer(c));
        Assert.Equal(Address, AppDoor.Peer(Call(null)));                                                            // without the note: the connection's own address
        // one address cannot lock out another by naming it; and 200 wrong keys from many addresses write at most 60 rows a minute
        for (var i = 0; i < 200; i++) { var x = Call("cdy_0123456789_bad", $"203.0.113.{i % 250}"); x.Request.Headers["X-Forwarded-For"] = "203.0.113.9"; Assert.False(await _door.CheckAsync(x)); }
        Assert.Equal(60, await AuditCount("unauthorized") + await AuditCount("unauthorized:blocked"));
    }

    [Fact]
    public async Task The_reserved_list_always_holds_this_apps_own_label_and_the_hubs_and_the_taken_names_include_what_runs()
    {
        await Setup();
        await _t.Db.ExecAsync("insert into instance_settings (key, value) values ('apps.reserved', '[\"only\"]'), ('hub.url', '\"https://hub.example.com\"')", default);
        var reserved = await _store.ReservedAsync(new ProxySettings(AppUrl: "https://caddy.example.com"));
        Assert.Equal(["caddy", "hub", "only"], reserved.Order().ToArray());
        // a name the owner deleted in his draft still runs: the app cannot have it until he applies
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'kept', 'proxy', 'x', 1)", default, Ids.New(), _example);
        await OwnerApplies();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await _t.Db.ExecAsync("delete from routes", default);
        Assert.Equal("name_unavailable", ((RouteAnswer)(await _service.PutAsync(who, "kept.example.com", false, default)).Body!).Reason);
        await OwnerApplies();
        Assert.Equal(201, (await _service.PutAsync(who, "kept.example.com", false, default)).Status);
    }

    [Fact]
    public async Task An_apply_of_the_owner_after_a_preview_does_not_fail_because_an_app_changed_something_in_between()
    {
        await Setup();
        var (_, key) = await MakeGrant();
        var who = await Who(key);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port) values ($1, $2, 'owner', 'proxy', 'x', 1)", default, Ids.New(), _example);
        var snapshot = await _proxy.SnapshotAsync();
        var built = ConfigBuilder.Build(snapshot, Settings1);
        var expect = ConfigBuilder.ExpectDigest(snapshot, Settings1, built.Value.Digest);                          // what the preview hands out
        await _service.PutAsync(who, "site-a.example.com", false, default);                                       // an app asks after the preview
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", ExpectDigest: expect, AcceptDrift: true), default);
        Assert.True(r.Ok); Assert.Equal(ApplyState.Applied, r.Value.State);
        // a change of the owner's own data after the preview still stops it
        var again = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", ExpectDigest: "not-the-digest"), default);
        Assert.Equal("apply.changed_since_preview", again.Error!.Code);
    }

    [Fact]
    public async Task A_list_of_patterns_with_a_null_in_it_is_a_field_error_not_a_crash()
    {
        await Setup();
        var (input, error) = Caddy.Apps.GrantChecks.Check(new GrantRequest("x", "X", "up", 9000, false, "public", [_example], [null], false, 5, 5), await _proxy.DomainsAsync(), true);
        Assert.Null(input); Assert.Equal("invalid", error!.Fields!["patterns"]);
    }
}
