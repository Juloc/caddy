using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Accounts;
using Base.Data;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The wait page through the door of the apps against a real database (ARCHITECTURE.md, section 15; TEST-01): the contract, who may, no cap, the apply and the expiry.</summary>
public sealed class MaintenanceFlowTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.Parse("2026-12-16T10:00:00Z"));
    private const string Address = "203.0.113.7";
    private static readonly ProxySettings Settings1 = new(AppUrl: "https://caddy.example.com", AcmeEmail: "ops@example.com");

    private sealed class FakeSettings : IProxySettingsSource
    {
        public Task<ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(Settings1);
    }

    private RevisionStore _revisions = null!;
    private AppStore _store = null!;
    private AppDoor _door = null!;
    private AppService _service = null!;
    private AppApplier _applier = null!;
    private ApplyEngine _engine = null!;
    private MaintenanceExpiry _expiry = null!;
    private readonly FakeGateway _gateway = new();
    private readonly FakeData _data = new();
    private readonly FakeSettings _settings = new();
    private Guid _example, _other;

    public MaintenanceFlowTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        var proxy = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        _revisions = new RevisionStore(_t.Db);
        _store = new AppStore(_t.Db, new SettingsStore(_t.Db), _clock);
        var limiter = new AppLimiter(_clock);
        _door = new AppDoor(_store, limiter, _clock);
        _engine = new ApplyEngine(_gateway, new FakeLock(), new SnapshotSource(proxy), _settings, _data, _revisions) { UnknownWindow = TimeSpan.FromSeconds(1), UnknownInterval = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask };
        _applier = new AppApplier(_store, _engine, _revisions, null, _clock, NullLogger<AppApplier>.Instance);
        _service = new AppService(_store, limiter, _applier, _revisions, _settings, _clock);
        _expiry = new MaintenanceExpiry(_store, _applier, _clock, NullLogger<MaintenanceExpiry>.Instance);
        _example = Ids.New(); _other = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http'), ($2, 'example.org', 'single', 'http')", default, _example, _other);
        await OwnerApplies();   // a live revision with its settings: the apply of apps builds from it
    }

    private async Task<(GrantView Grant, string Key)> MakeInstaller(string name = "docker", Guid[]? domains = null)
    {
        var made = await _store.CreateAsync(new GrantInput(name, "Docker", null, null, false, "any", domains ?? [_example], [], true, 20, 20, 100, GrantKinds.Installer));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    private async Task<(GrantView Grant, string Key)> MakeApp(string name = "pages")
    {
        var made = await _store.CreateAsync(new GrantInput(name, "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5));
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
    private async Task<Guid> HandRoute(string label = "todo", string upstream = "todo", int port = 8080, string domain = "example.com")
    {
        var id = Ids.New();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, enabled) values ($1, (select id from domains where name = $2), $3, 'proxy', $4, $5, true)", default, id, domain, label, upstream, port);
        await OwnerApplies();
        return id;
    }

    private async Task OwnerApplies()
    {
        var r = await _engine.ApplyAsync(new ApplyRequest(null, "owner", "", AcceptDrift: true), default);
        Assert.True(r.Ok); Assert.True(r.Value.State is ApplyState.Applied or ApplyState.NoChanges);
    }

    /// <summary>A route of an app: asked through the door and applied.</summary>
    private async Task AppRoute(AppPrincipal who, string host)
    {
        Assert.Equal(201, (await _service.PutAsync(who, host, false, default)).Status);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
    }

    private Task<DoorResult> Put(AppPrincipal who, string host, MaintenanceBody? body) => _service.MaintenanceAsync(who, host, body, default);
    private static MaintenanceBody On(string? until = null, string? label = null, string? details = null) => new(true, label, until, details);
    private static readonly MaintenanceBody Off = new(false);

    private async Task<DateTimeOffset?> UntilOf(string label) => (await _t.Db.QueryAsync("select maintenance_until from routes where label = $1", r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0), default, label)).Single();
    private bool Errors => JsonNode.Parse(_gateway.Running!)!["apps"]!["http"]!["servers"]!["main"]!["errors"] is not null;
    private static JsonObject Obj(object o) => (JsonObject)JsonSerializer.SerializeToNode(o, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    // ---------- the contract

    [Fact]
    public async Task On_answers_200_with_host_and_until_and_off_answers_200_also_when_nothing_was_on()
    {
        await Setup();
        var (_, key) = await MakeApp();
        var who = await Who(key);
        await AppRoute(who, "pages.example.com");

        var off = await Put(who, "pages.example.com", Off);                                                  // nothing was on
        Assert.Equal(200, off.Status);
        Assert.Equal("{\"host\":\"pages.example.com\",\"maintenance\":false}", JsonSerializer.Serialize(off.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("maintenance.off", off.Audit);

        var on = await Put(who, "pages.example.com", On());
        Assert.Equal(200, on.Status);
        var body = Obj(on.Body!);
        Assert.Equal(("pages.example.com", true), ((string)body["host"]!, (bool)body["maintenance"]!));
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), DateTimeOffset.Parse((string)body["until"]!));      // missing: 15 minutes
        Assert.Equal("maintenance.on", on.Audit);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), await UntilOf("pages"));

        Assert.Equal(200, (await Put(who, "pages.example.com", Off)).Status);
        Assert.Null(await UntilOf("pages"));
    }

    [Fact]
    public async Task Until_is_capped_at_thirty_minutes_a_time_in_the_past_is_400_and_a_label_of_any_length_is_accepted_and_never_on_the_page()
    {
        await Setup();
        var (_, key) = await MakeApp();
        var who = await Who(key);
        await AppRoute(who, "pages.example.com");
        var far = await Put(who, "pages.example.com", On(until: "2027-01-01T00:00:00Z"));
        Assert.Equal(200, far.Status);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(30), await UntilOf("pages"));
        var five = await Put(who, "pages.example.com", On(until: "2026-12-16T10:05:00Z"));
        Assert.Equal(_clock.GetUtcNow().AddMinutes(5), DateTimeOffset.Parse((string)Obj(five.Body!)["until"]!));

        var past = await Put(who, "pages.example.com", On(until: "2026-12-16T09:00:00Z"));
        Assert.Equal(400, past.Status);
        Assert.Equal("invalid_request", (string)Obj(past.Body!)["reason"]!);
        Assert.Equal(400, (await Put(who, "pages.example.com", On(until: "soon"))).Status);
        Assert.Equal(400, (await Put(who, "pages.example.com", null)).Status);                                // no body
        Assert.Equal(400, (await Put(who, "pages.example.com", new MaintenanceBody(null))).Status);           // no "on"
        Assert.Equal(_clock.GetUtcNow().AddMinutes(5), await UntilOf("pages"));                              // a refused call changed nothing

        // the label: accepted whatever it says, cut at 60 characters for the audit, never part of the document
        var label = "<script>alert(1)</script>" + new string('x', 100);
        var named = await Put(who, "pages.example.com", On(label: label));
        Assert.Equal(200, named.Status);
        Assert.Equal(60, named.Label!.Length);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.DoesNotContain("script", _gateway.Running!);
        Assert.Contains("Update läuft, gleich wieder da.", JsonNode.Parse(_gateway.Running!)!["apps"]!["http"]!["servers"]!["main"]!["errors"]!["routes"]![0]!["handle"]![0]!["body"]!.ToString());
    }

    [Fact]
    public async Task What_the_grant_does_not_hold_is_the_same_404_as_an_unknown_host_and_a_disabled_grant_holds_nothing()
    {
        await Setup();
        var (_, k1) = await MakeApp("pages"); var (_, k2) = await MakeApp("notes");
        var one = await Who(k1); var two = await Who(k2);
        await AppRoute(one, "pages.example.com");
        await HandRoute("todo");

        var unknown = await Put(one, "nothing.example.com", On());
        Assert.Equal((404, null, "not_found"), (unknown.Status, unknown.Body, unknown.Audit));
        foreach (var host in new[] { "pages.example.com" })                                                    // another grant's host
        {
            var foreign = await Put(two, host, On());
            Assert.Equal((unknown.Status, unknown.Body, unknown.Audit), (foreign.Status, foreign.Body, foreign.Audit));
        }
        var hand = await Put(one, "todo.example.com", On());                                                   // the owner's route, for an app grant
        Assert.Equal((404, null, "not_found"), (hand.Status, hand.Body, hand.Audit));
        Assert.Equal(404, (await Put(one, "Pages.Example.com", On())).Status);                                // not a host name as it is written
        Assert.Null(await UntilOf("pages")); Assert.Null(await UntilOf("todo"));

        await _t.Db.ExecAsync("update app_grants set enabled = false where name = 'pages'", default);
        Assert.Equal(404, (await Put(one, "pages.example.com", On())).Status);
        Assert.Null(await UntilOf("pages"));
    }

    [Fact]
    public async Task An_installer_may_also_on_a_hand_route_in_its_domains_and_not_outside_them()
    {
        await Setup();
        await HandRoute("todo"); await HandRoute("blog", "blog", 80, "example.org");
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        Assert.Equal(200, (await Put(who, "todo.example.com", On())).Status);
        Assert.NotNull(await UntilOf("todo"));
        Assert.Equal(404, (await Put(who, "blog.example.org", On())).Status);                                  // a domain the grant does not have
        Assert.Null(await UntilOf("blog"));
        Assert.Equal(200, (await Put(who, "todo.example.com", Off)).Status);
        Assert.Null(await UntilOf("todo"));
    }

    [Fact]
    public async Task An_adopted_host_works_for_the_grant_that_took_it_over()
    {
        await Setup();
        var route = await HandRoute("todo");
        var (grant, key) = await MakeInstaller();
        var who = await Who(key);
        var taken = await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "internet", null, true, null), default);
        Assert.Equal(201, taken.Status);
        Assert.Equal(grant.Id, await _t.Db.ScalarAsync<Guid?>("select made_by from routes where id = $1", default, route));
        Assert.Equal(200, (await Put(who, "todo.example.com", On())).Status);
        Assert.NotNull(await UntilOf("todo"));
    }

    [Fact]
    public async Task It_is_no_route_change_no_cap_no_day_limit_no_name_slot_and_the_get_shows_it_while_it_is_on()
    {
        await Setup();
        var (grant, key) = await MakeApp();
        var who = await Who(key);
        await AppRoute(who, "pages.example.com");
        var before = (await _store.ChangesTodayAsync(grant.Id), await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result in ('created','changed','adopted','moved','removing','deleted')", default));
        for (var i = 0; i < 150; i++)                                                                         // far over the changes of a day
        {
            Assert.Equal(200, (await Put(who, "pages.example.com", On())).Status);
            Assert.Equal(200, (await Put(who, "pages.example.com", Off)).Status);
        }
        Assert.Equal(before, (await _store.ChangesTodayAsync(grant.Id), await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result in ('created','changed','adopted','moved','removing','deleted')", default)));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));              // no route added

        Assert.Null(((RouteAnswer)(await _service.GetAsync(who, "pages.example.com", default)).Body!).Maintenance);
        await Put(who, "pages.example.com", On(until: "2026-12-16T10:10:00Z"));
        var got = (RouteAnswer)(await _service.GetAsync(who, "pages.example.com", default)).Body!;
        Assert.Equal(_clock.GetUtcNow().AddMinutes(10), got.Maintenance!.Until);
        Assert.Contains("\"maintenance\":{\"until\":", JsonSerializer.Serialize(got, new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        _clock.Advance(TimeSpan.FromMinutes(11));                                                             // over, not yet cleared by the round: no longer shown
        Assert.Null(((RouteAnswer)(await _service.GetAsync(who, "pages.example.com", default)).Body!).Maintenance);
    }

    [Fact]
    public async Task Details_are_kept_when_valid_and_refuse_the_call_when_not()
    {
        await Setup();
        await HandRoute("progress", "p", 80);
        var (_, key) = await MakeApp();
        var who = await Who(key);
        await AppRoute(who, "pages.example.com");
        Assert.Equal(200, (await Put(who, "pages.example.com", On(details: "https://progress.example.com/job/1"))).Status);
        Assert.Equal("https://progress.example.com/job/1", await _t.Db.ScalarAsync<string>("select maintenance_details from routes where label = 'pages'", default));
        foreach (var bad in new[] { "http://progress.example.com/", "https://elsewhere.example.net/", "https://progress.example.com:8443/", "javascript:alert(1)", "https://u:p@progress.example.com/" })
        {
            var refused = await Put(who, "pages.example.com", On(details: bad));
            Assert.Equal(400, refused.Status);
            Assert.Equal("invalid_request", (string)Obj(refused.Body!)["reason"]!);
        }
        Assert.Equal("https://progress.example.com/job/1", await _t.Db.ScalarAsync<string>("select maintenance_details from routes where label = 'pages'", default));   // unchanged by the refusals
        await Put(who, "pages.example.com", On());                                                             // a new call without details: no link
        Assert.Null(await _t.Db.ScalarAsync<string>("select maintenance_details from routes where label = 'pages'", default));
    }

    // ---------- the apply and the expiry

    [Fact]
    public async Task The_mark_reaches_the_proxy_through_the_apply_of_apps_for_an_app_route_and_for_a_hand_route_and_goes_with_off()
    {
        await Setup();
        var (_, k1) = await MakeApp(); var (_, k2) = await MakeInstaller();
        var app = await Who(k1); var installer = await Who(k2);
        await AppRoute(app, "pages.example.com");
        await HandRoute("todo");
        Assert.False(Errors);
        var liveBefore = (await _revisions.LiveAsync(default)).RevisionId;

        await Put(app, "pages.example.com", On()); await Put(installer, "todo.example.com", On(details: null));
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.True(Errors);
        var errors = JsonNode.Parse(_gateway.Running!)!["apps"]!["http"]!["servers"]!["main"]!["errors"]!["routes"]!.AsArray();
        Assert.Equal(["pages.example.com", "todo.example.com"], errors.Select(e => (string)e!["match"]![0]!["host"]![0]!).ToArray());
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));                                // and it does not repeat

        var live = await _revisions.LiveAsync(default);
        var reason = await _t.Db.ScalarAsync<string>("select reason from revisions where id = $1", default, live.RevisionId!.Value);
        Assert.Equal(["wait_on", "wait_on"], RevisionReason.Parse(reason)!.Items!.Select(i => i.Kind).ToArray());
        Assert.Equal("app", await _t.Db.ScalarAsync<string>("select kind from revisions where id = $1", default, live.RevisionId.Value));
        Assert.Equal(2, (await _revisions.DataAsync(live.RevisionId.Value, default))!.Routes.Count(r => r.Maintenance));
        Assert.DoesNotContain(await _revisions.DataAsync(liveBefore!.Value, default) is { } old ? old.Routes : [], r => r.Maintenance);   // the revision before has none: back to it is possible

        await Put(app, "pages.example.com", Off); await Put(installer, "todo.example.com", Off);
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.False(Errors);
        Assert.Equal(AppRound.Nothing, await _applier.RunRoundAsync(default));
    }

    [Fact]
    public async Task An_owners_apply_carries_the_marks_and_does_not_clear_them()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        await HandRoute("todo");
        await Put(who, "todo.example.com", On());
        await _t.Db.ExecAsync("update routes set note = 'edited' where label = 'todo'", default);              // the owner edits and applies
        await OwnerApplies();
        Assert.True(Errors);
        Assert.NotNull(await UntilOf("todo"));
    }

    [Fact]
    public async Task A_mark_that_is_over_is_cleared_by_the_round_and_applied_and_one_that_is_not_is_left()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        await HandRoute("todo"); await HandRoute("blog", "blog", 81);
        await Put(who, "todo.example.com", On(until: "2026-12-16T10:05:00Z")); await Put(who, "blog.example.com", On());
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.Equal(0, await _expiry.RunAsync(default));                                                      // nothing is over yet

        _clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await _expiry.RunAsync(default));
        Assert.Null(await UntilOf("todo")); Assert.NotNull(await UntilOf("blog"));
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        var errors = JsonNode.Parse(_gateway.Running!)!["apps"]!["http"]!["servers"]!["main"]!["errors"]!["routes"]!.AsArray();
        Assert.Equal("blog.example.com", (string)Assert.Single(errors)!["match"]![0]!["host"]![0]!);

        _clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(1, await _expiry.RunAsync(default));
        Assert.Equal(AppRound.Applied, await _applier.RunRoundAsync(default));
        Assert.False(Errors);
        var live = (await _revisions.LiveAsync(default)).RevisionId!.Value;
        Assert.Equal(["wait_off"], RevisionReason.Parse(await _t.Db.ScalarAsync<string>("select reason from revisions where id = $1", default, live))!.Items!.Select(i => i.Kind).ToArray());
    }

    [Fact]
    public async Task Through_the_real_door_the_call_is_in_the_audit_with_its_label_and_a_wrong_key_or_a_foreign_host_gets_nothing()
    {
        TestDbGuard.Require(AppKit.DatabaseVariable);
        await using var kit = await AppKit.StartAsync(background: false);
        var domain = Ids.New();
        await kit.Data.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, domain);
        await kit.Data.ExecAsync("insert into routes (id, domain_id, label, kind, upstream_host, upstream_port, enabled) values ($1, $2, 'todo', 'proxy', 'todo', 8080, true)", default, Ids.New(), domain);
        var store = kit.App.Services.GetRequiredService<AppStore>();
        var made = await store.CreateAsync(new GrantInput("docker", "Docker", null, null, false, "any", [domain], [], true, 20, 20, 100, GrantKinds.Installer));
        async Task<HttpResponseMessage> Send(string host, string json, string? key)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, "/api/apps/v1/routes/" + host + "/maintenance") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            return await kit.Client.SendAsync(request);
        }
        var ok = await Send("todo.example.com", "{\"on\":true,\"label\":\"Todo\",\"until\":\"2999-01-01T00:00:00Z\"}", made.Value.Key);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = JsonNode.Parse(await ok.Content.ReadAsStringAsync())!;
        Assert.Equal(("todo.example.com", true), ((string)body["host"]!, (bool)body["maintenance"]!));
        Assert.NotNull(body["until"]);
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from app_audit where result = 'maintenance.on' and host = 'todo.example.com' and call = 'PUT /routes/{host}/maintenance · Todo'", default));
        var off = await Send("todo.example.com", "{\"on\":false}", made.Value.Key);
        Assert.Equal("{\"host\":\"todo.example.com\",\"maintenance\":false}", await off.Content.ReadAsStringAsync());
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from app_audit where result = 'maintenance.off' and host = 'todo.example.com'", default));
        Assert.Equal(HttpStatusCode.NotFound, (await Send("unknown.example.com", "{\"on\":true}", made.Value.Key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("todo.example.com", "{\"on\":true}", "cdy_wrong_key")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("todo.example.com", "{\"on\":true}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("todo.example.com", "{\"on\":true,\"until\":\"2000-01-01T00:00:00Z\"}", made.Value.Key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("todo.example.com", "not json", made.Value.Key)).StatusCode);
    }
}
