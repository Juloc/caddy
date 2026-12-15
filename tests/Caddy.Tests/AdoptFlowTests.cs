using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Core;
using Base.Accounts;
using Base.Data;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Proxy;
using Caddy.Statistics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>An installer takes over a route of the owner's through the door (ARCHITECTURE.md, section 13): the whole path against a real database, the apply of apps and the revision history (TEST-01).</summary>
public sealed class AdoptFlowTests : IClassFixture<TestDb>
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

    private ProxyStore _proxy = null!;
    private RevisionStore _revisions = null!;
    private AppStore _store = null!;
    private AppDoor _door = null!;
    private AppService _service = null!;
    private AppApplier _applier = null!;
    private ApplyEngine _engine = null!;
    private TargetProbes _probes = null!;
    private readonly FakeGateway _gateway = new();
    private readonly FakeData _data = new();
    private readonly FakeSettings _settings = new();
    private Guid _example;

    public AdoptFlowTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        _proxy = new ProxyStore(_t.Db, box);
        _revisions = new RevisionStore(_t.Db);
        _store = new AppStore(_t.Db, new SettingsStore(_t.Db), _clock);
        var limiter = new AppLimiter(_clock);
        _door = new AppDoor(_store, limiter, _clock);
        _engine = new ApplyEngine(_gateway, new FakeLock(), new SnapshotSource(_proxy), _settings, _data, _revisions) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        _applier = new AppApplier(_store, _engine, _revisions, null, _clock, NullLogger<AppApplier>.Instance);
        _probes = new TargetProbes();
        _service = new AppService(_store, limiter, _applier, _revisions, _settings, _clock, new TargetView(_probes, new HostActivity(_clock), _clock));
        _example = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, _example);
    }

    private async Task<(GrantView Grant, string Key)> MakeInstaller(string name = "docker", string label = "Docker")
    {
        var made = await _store.CreateAsync(new GrantInput(name, label, null, null, false, "any", [_example], [], true, 20, 20, 100, GrantKinds.Installer));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    private async Task<AppPrincipal> Who(string key)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(Address);
        ctx.Request.Method = "GET"; ctx.Request.Path = "/api/apps/v1/grant";
        ctx.Request.Headers.Authorization = "Bearer " + key;
        Assert.True(await _door.CheckAsync(ctx));
        return (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;
    }

    /// <summary>A route the owner made by hand and applied.</summary>
    private async Task<Guid> HandRoute(string label = "todo", string upstream = "todo", int port = 8080, bool prot = false, bool enabled = true, string kind = "proxy")
    {
        var id = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, protected, enabled) values ($1, $2, $3, $4, $5, $6, $7, $8)", default, id, _example, label, "proxy", upstream, port, prot, enabled);
        if (kind == "redirect") await _t.Db.ExecAsync("update routes set kind = 'redirect', redirect_target = 'https://example.org/', upstream_host = null, upstream_port = null where id = $1", default, id);
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default);
        Assert.True(r.Ok); Assert.Equal(ApplyState.Applied, r.Value.State);
        return id;
    }

    private static InstallerBody Body(string upstream = "todo:8080", bool adopt = true, bool? prot = null, string? sameAs = null) => new(upstream, "internet", prot, adopt, sameAs);

    private Task<DoorResult> Put(AppPrincipal who, InstallerBody body, string host = "todo.example.com") => _service.PutInstallerAsync(who, host, body, default);

    private static string Json(object? body) => JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });

    private async Task<Guid?> MadeBy(Guid route) => await _t.Db.ScalarAsync<Guid?>("select made_by from routes where id = $1", default, route);

    [Fact]
    public async Task The_same_upstream_is_taken_over_recorded_in_the_history_and_then_the_grant_changes_and_deletes_it_and_another_grant_cannot()
    {
        await Setup();
        var route = await HandRoute();
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        var liveBefore = (await _revisions.LiveAsync(default)).RevisionId;

        var taken = await Put(who, Body());
        Assert.Equal(201, taken.Status);
        var answer = (RouteAnswer)taken.Body!;
        Assert.Equal((true, "todo:8080"), (answer.Adopted, answer.Upstream));
        Assert.Equal(grant.Id, await MadeBy(route));                                                        // the row has the grant, the same row
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'adopted' and host = 'todo.example.com'", default));

        // the usual apply follows: a revision of its own, with the words "taken over by ...", even though the proxy's document did not change
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        var live = await _revisions.LiveAsync(default);
        Assert.NotEqual(liveBefore, live.RevisionId);
        var reason = await _t.Db.ScalarAsync<string>("select reason from revisions where id = $1", default, live.RevisionId!.Value);
        var item = Assert.Single(RevisionReason.Parse(reason)!.Items!);
        Assert.Equal(("adopted", "docker", "todo.example.com"), (item.Kind, item.App, item.Host));
        Assert.Equal("app", await _t.Db.ScalarAsync<string>("select kind from revisions where id = $1", default, live.RevisionId.Value));
        Assert.Equal(grant.Id, (await _revisions.DataAsync(live.RevisionId.Value, default))!.Routes.Single().MadeBy);
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));                              // and it does not repeat
        // the owner can take it back: the revision before has the route without the grant
        Assert.Null((await _revisions.DataAsync(liveBefore!.Value, default))!.Routes.Single().MadeBy);

        // the grant can now update ...
        var changed = await Put(who, Body("todo:9090", adopt: false));
        Assert.Equal(200, changed.Status);
        Assert.Equal(9090, await _t.Db.ScalarAsync<int>("select upstream_port from routes where id = $1", default, route));
        // ... another grant cannot touch it, with or without adopt
        var (_, otherKey) = await MakeInstaller("other", "Other");
        var other = await Who(otherKey);
        var refused = (RouteAnswer)(await Put(other, Body("todo:9090"))).Body!;
        Assert.Equal(("name_unavailable", "held_by_app"), (refused.Reason, refused.Why));
        Assert.Equal(204, (await _service.DeleteAsync(other, "todo.example.com", default)).Status);         // not its route: nothing happens
        Assert.Equal(grant.Id, await MadeBy(route));
        Assert.False(await _t.Db.ScalarAsync<bool>("select removal_asked from routes where id = $1", default, route));
        // ... and delete it
        Assert.Equal(202, (await _service.DeleteAsync(who, "todo.example.com", default)).Status);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));
    }

    [Fact]
    public async Task Without_adopt_and_when_neither_rule_holds_the_answer_is_name_unavailable_with_who_holds_it_and_nothing_changes()
    {
        await Setup();
        var route = await HandRoute();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);

        var plain = await Put(who, Body(adopt: false));
        var answer = (RouteAnswer)plain.Body!;
        Assert.Equal((200, "refused", "name_unavailable", "held_by_hand"), (plain.Status, answer.State, answer.Reason, answer.Why));
        Assert.Contains("\"reason\":\"name_unavailable\"", Json(answer)); Assert.Contains("\"why\":\"held_by_hand\"", Json(answer));   // the old shape and the new field
        Assert.DoesNotContain("adopted", Json(answer));
        var other = (RouteAnswer)(await Put(who, Body("todo:9090"))).Body!;                                  // adopt, but another port and no probe state
        Assert.Equal(("name_unavailable", "held_by_hand"), (other.Reason, other.Why));
        Assert.Null(await MadeBy(route));
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'adopted'", default));
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task A_target_that_did_not_answer_for_24_hours_is_replaced_and_one_for_23_is_not()
    {
        await Setup();
        var route = await HandRoute(upstream: "old", port: 9000);
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        _probes.Record("old:9000", ProbeResult.Failed, 0, _clock.GetUtcNow());                              // the first failure of this outage
        _clock.Advance(TimeSpan.FromHours(23));
        _probes.Record("old:9000", ProbeResult.Failed, 0, _clock.GetUtcNow());
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body())).Body!).Why);
        Assert.Null(await MadeBy(route));
        _clock.Advance(TimeSpan.FromHours(1));
        _probes.Record("old:9000", ProbeResult.Failed, 0, _clock.GetUtcNow());
        var taken = await Put(who, Body());
        Assert.Equal(201, taken.Status);
        Assert.Equal(grant.Id, await MadeBy(route));
        Assert.Equal(("todo", 8080), (await _t.Db.ScalarAsync<string>("select upstream_host from routes where id = $1", default, route), await _t.Db.ScalarAsync<int>("select upstream_port from routes where id = $1", default, route)));   // replaced by the PUT
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.Equal("todo", (await _revisions.DataAsync((await _revisions.LiveAsync(default)).RevisionId!.Value, default))!.Routes.Single().UpstreamHost);
    }

    [Fact]
    public async Task A_target_that_answers_again_or_has_no_probe_state_is_not_stale()
    {
        await Setup();
        var route = await HandRoute(upstream: "old", port: 9000);
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        _probes.Record("old:9000", ProbeResult.Failed, 0, _clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromHours(30));
        _probes.Record("old:9000", ProbeResult.Failed, 0, _clock.GetUtcNow());
        _probes.Record("old:9000", ProbeResult.Ok, 3, _clock.GetUtcNow());                                  // it answered: the outage is over
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body())).Body!).Why);
        Assert.Null(await MadeBy(route));
    }

    [Theory]
    [InlineData("protected")]
    [InlineData("disabled")]
    [InlineData("redirect")]
    [InlineData("home")]
    [InlineData("abroad")]
    [InlineData("custom")]
    public async Task A_route_with_more_than_the_PUT_can_say_stays_the_owners_even_with_the_same_upstream(string what)
    {
        await Setup();
        var route = await HandRoute(prot: what == "protected", kind: what == "redirect" ? "redirect" : "proxy");
        if (what == "home") await _t.Db.ExecAsync("update routes set home_only = true where id = $1", default, route);
        if (what == "abroad") await _t.Db.ExecAsync("update routes set abroad_path = '/hook' where id = $1", default, route);
        if (what == "custom") await _t.Db.ExecAsync("update routes set kind = 'custom', custom_text = 'respond \"x\"', custom_adapted = '{}', upstream_host = null, upstream_port = null where id = $1", default, route);
        if (what == "disabled") await _t.Db.ExecAsync("update routes set enabled = false where id = $1", default, route);
        var (_, key) = await MakeInstaller();
        var answer = (RouteAnswer)(await Put(await Who(key), Body())).Body!;
        Assert.Equal(("name_unavailable", "held_by_hand"), (answer.Reason, answer.Why));
        Assert.Null(await MadeBy(route));
    }

    [Fact]
    public async Task A_protected_route_is_taken_only_when_the_PUT_keeps_the_sign_in()
    {
        await Setup();
        var route = await HandRoute(prot: true);
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body(prot: false))).Body!).Why);          // that would drop the sign-in
        Assert.Null(await MadeBy(route));
        Assert.Equal(201, (await Put(who, Body(prot: true))).Status);
        Assert.Equal((grant.Id, true), (await MadeBy(route), await _t.Db.ScalarAsync<bool>("select protected from routes where id = $1", default, route)));
    }

    [Fact]
    public async Task A_route_the_owner_changed_but_did_not_apply_is_not_taken_and_a_failed_apply_gives_it_back()
    {
        await Setup();
        var route = await HandRoute();
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        await _t.Db.ExecAsync("update routes set note = 'draft' where id = $1", default, route);              // an unapplied edit: adopting would put it live
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body())).Body!).Why);
        await _t.Db.ExecAsync("update routes set note = '' where id = $1", default, route);
        Assert.Equal(201, (await Put(who, Body())).Status);
        // the proxy refuses the new configuration: the route is the owner's again and the app is told
        _gateway.LoadScript.Enqueue((_, _) => new LoadResult(LoadOutcome.Rejected, "no"));
        Assert.Equal(AppRound.Failed, await _applier.RunRoundAsync(default));
        Assert.Null(await MadeBy(route));
        var state = (RouteAnswer)(await _service.GetAsync(who, "todo.example.com", default)).Body!;
        Assert.Equal(("refused", "apply_failed"), (state.State, state.Reason));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));              // the owner's route was not deleted
        _ = grant;
    }

    [Fact]
    public async Task The_proposal_gives_the_plain_name_with_adopt_only_when_the_take_over_would_hold()
    {
        await Setup();
        await HandRoute();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        // no upstream named: today's behaviour
        var today = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default)).Body!;
        Assert.Equal(("todo-2.example.com", null), (today.Host, today.Adopt));
        // the same upstream: the plain name, with adopt
        var same = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true))).Body!;
        Assert.Equal(("todo.example.com", true), (same.Host, same.Adopt));
        Assert.Contains("\"adopt\":true", Json(same));
        // another port: not adoptable, so the next free name
        var other = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:9090", "internet", null, true))).Body!;
        Assert.Equal(("todo-2.example.com", null), (other.Host, other.Adopt));
        Assert.DoesNotContain("adopt", Json(other));
        // an upstream that is no upstream: as today
        var bad = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("1.2.3.4:80", "internet", null, true))).Body!;
        Assert.Equal("todo-2.example.com", bad.Host);
        // the PUT that follows takes it
        Assert.Equal(201, (await Put(who, Body())).Status);
        // once it is the grant's own, the plain name is simply free for it (no adopt needed)
        var again = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true))).Body!;
        Assert.Equal(("todo.example.com", null), (again.Host, again.Adopt));
    }

    [Fact]
    public async Task An_address_named_as_the_same_container_is_taken_and_replaced_by_the_container_and_only_for_the_plain_name()
    {
        await Setup();
        var route = await HandRoute(upstream: "192.0.2.10", port: 8090);
        var two = await HandRoute(label: "todo-2", upstream: "192.0.2.10", port: 8091);
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        // without same_as the owner's address is not the PUT's: his
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body())).Body!).Why);
        // another label than the app's plain name: refused even with a matching same_as
        var other = (RouteAnswer)(await Put(who, Body(sameAs: "192.0.2.10:8091"), "todo-2.example.com")).Body!;
        Assert.Equal(("name_unavailable", "held_by_hand"), (other.Reason, other.Why));
        Assert.Null(await MadeBy(two));
        // a wrong port in same_as: refused
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body(sameAs: "192.0.2.10:9999"))).Body!).Why);
        // the right address: taken, and the route now leads to the container, so it works when the published port goes away
        var taken = await Put(who, Body(sameAs: "192.0.2.10:8090"));
        Assert.Equal(201, taken.Status); Assert.True(((RouteAnswer)taken.Body!).Adopted);
        Assert.Equal(grant.Id, await MadeBy(route));
        Assert.Equal(("todo", 8080), (await _t.Db.ScalarAsync<string>("select upstream_host from routes where id = $1", default, route), await _t.Db.ScalarAsync<int>("select upstream_port from routes where id = $1", default, route)));
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        var live = (await _revisions.LiveAsync(default)).RevisionId!.Value;
        Assert.Equal("todo", (await _revisions.DataAsync(live, default))!.Routes.Single(r => r.Id == route).UpstreamHost);
        var item = Assert.Single(RevisionReason.Parse(await _t.Db.ScalarAsync<string>("select reason from revisions where id = $1", default, live))!.Items!);
        Assert.Equal(("adopted", "docker", "todo.example.com"), (item.Kind, item.App, item.Host));
    }

    [Fact]
    public async Task An_invalid_same_as_is_an_invalid_request_and_writes_nothing()
    {
        await Setup();
        var route = await HandRoute(upstream: "192.0.2.10", port: 8090);
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        foreach (var bad in new[] { "192.0.2.10", "192.0.2.10:0", "192.0.2.10:70000", "a b:80", "" })
        {
            var r = await Put(who, Body(sameAs: bad));
            Assert.Equal(400, r.Status);
            Assert.Contains("invalid_request", Json(r.Body));
        }
        Assert.Null(await MadeBy(route));
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'adopted'", default));
    }

    [Fact]
    public async Task The_proposal_takes_same_as_and_answers_the_plain_name_with_adopt()
    {
        await Setup();
        await HandRoute(upstream: "192.0.2.10", port: 8090);
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        var yes = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true, "192.0.2.10:8090"))).Body!;
        Assert.Equal(("todo.example.com", true), (yes.Host, yes.Adopt));
        var no = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true, "192.0.2.10:8091"))).Body!;
        Assert.Equal(("todo-2.example.com", null), (no.Host, no.Adopt));
        var bad = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true, "nonsense"))).Body!;
        Assert.Equal("todo-2.example.com", bad.Host);                                                       // an invalid ask is no ask: today's proposal
    }

    [Fact]
    public async Task An_app_grant_that_sends_adopt_and_same_as_gets_them_ignored()
    {
        await Setup();
        await HandRoute(upstream: "192.0.2.10", port: 8090);
        var made = await _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5));
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(Address);
        ctx.Request.Method = "PUT"; ctx.Request.Path = "/api/apps/v1/routes/todo.example.com";
        ctx.Request.Headers.Authorization = "Bearer " + made.Value.Key;
        ctx.Request.ContentType = "application/json";
        ctx.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"protected\":false,\"adopt\":true,\"same_as\":\"192.0.2.10:8090\",\"upstream\":\"up:9000\"}"));
        Assert.True(await _door.CheckAsync(ctx));
        // the endpoint reads an app grant's body as {protected} only: the other fields are never handed on
        var body = await JsonSerializer.DeserializeAsync<AskBody>(ctx.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.True(body!.Adopt); Assert.Equal("192.0.2.10:8090", body.SameAs);                              // it is in the body ...
        var who = (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;
        Assert.False(who.Grant.View.IsInstaller);
        var answer = (RouteAnswer)(await _service.PutAsync(who, "todo.example.com", body.Protected!.Value, default)).Body!;   // ... and the app path is only handed the protected flag
        Assert.Equal(("name_unavailable", "held_by_hand"), (answer.Reason, answer.Why));
    }

    [Fact]
    public async Task A_port_only_same_as_takes_a_route_to_a_private_address_on_that_port_and_nothing_else()
    {
        await Setup();
        var route = await HandRoute(upstream: "10.0.0.5", port: 8090);
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        Assert.Equal("held_by_hand", ((RouteAnswer)(await Put(who, Body(sameAs: ":8091"))).Body!).Why);        // another port
        Assert.Null(await MadeBy(route));
        var yes = (ProposalAnswer)(await _service.ProposalAsync(who, "todo", default, new("todo:8080", "internet", null, true, ":8090"))).Body!;
        Assert.Equal(("todo.example.com", true), (yes.Host, yes.Adopt));
        Assert.Equal(201, (await Put(who, Body(sameAs: ":8090"))).Status);
        Assert.Equal(grant.Id, await MadeBy(route));
        Assert.Equal("todo", await _t.Db.ScalarAsync<string>("select upstream_host from routes where id = $1", default, route));
        // a public address, a host name and loopback on the same port are not the machine
        foreach (var other in new[] { "192.0.2.10", "docker-host", "127.0.0.1" })
        {
            var label = "x" + other.Replace(".", "");
            var r = await HandRoute(label: label, upstream: other, port: 8090);
            var answer = (RouteAnswer)(await Put(who, Body(sameAs: ":8090"), label + ".example.com")).Body!;
            Assert.Equal(("name_unavailable", "held_by_hand"), (answer.Reason, answer.Why));
            Assert.Null(await MadeBy(r));
        }
        foreach (var bad in new[] { ":0", ":70000", ":08090", ":" })
            Assert.Equal(400, (await Put(who, Body(sameAs: bad))).Status);
    }
}
