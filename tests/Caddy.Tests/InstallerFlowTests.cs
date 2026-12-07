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
using Npgsql;

namespace Caddy.Tests;

/// <summary>The installer grant against a real database (ARCHITECTURE.md, section 13; TEST-01): the constraints, the proposal, the routes it makes and the data that reaches the builder.</summary>
public sealed class InstallerFlowTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.UtcNow);
    private const string Address = "203.0.113.7";
    private readonly FakeData _data = new();
    private AppStore _store = null!;
    private AppService _service = null!;
    private AppDoor _door = null!;
    private Guid _example;

    public InstallerFlowTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks, fixed_addresses cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var proxy = new ProxyStore(_t.Db, box);
        var revisions = new RevisionStore(_t.Db);
        _store = new AppStore(_t.Db, new SettingsStore(_t.Db), _clock);
        var limiter = new AppLimiter(_clock);
        _door = new AppDoor(_store, limiter, _clock);
        var engine = new ApplyEngine(new FakeGateway(), new FakeLock(), new SnapshotSource(proxy), _data, _data, revisions);
        var applier = new AppApplier(_store, engine, revisions, null, _clock, NullLogger<AppApplier>.Instance);
        _service = new AppService(_store, limiter, applier, revisions, _data, _clock);
        _example = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, _example);
    }

    private async Task<(GrantView Grant, string Key)> MakeInstaller(string[]? patterns = null, int max = 20)
    {
        var made = await _store.CreateAsync(new GrantInput("installer", "Installation", null, null, false, "any", [_example], patterns ?? [], patterns is null, max, 20, 100, GrantKinds.Installer));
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

    [Fact]
    public async Task An_installer_has_no_upstream_and_an_app_must_have_one()
    {
        await Setup();
        var (grant, _) = await MakeInstaller();
        Assert.True(grant.IsInstaller);
        Assert.Equal(("any", null, null), (grant.Mode, grant.UpstreamHost, grant.UpstreamPort));
        // the database holds the rule too: an app without a target, and the mode "any" for an app, are refused
        var noTarget = await Assert.ThrowsAsync<PostgresException>(() => _store.CreateAsync(new GrantInput("pages", "Pages", null, null, false, "public", [_example], [], true, 5, 5)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, noTarget.SqlState);
        var any = await Assert.ThrowsAsync<PostgresException>(() => _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "any", [_example], [], true, 5, 5)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, any.SqlState);
        // an app grant is read back as an app
        var app = await _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5));
        Assert.Equal((GrantKinds.App, "up", 9000), (app.Value.Grant.Kind, app.Value.Grant.UpstreamHost, app.Value.Grant.UpstreamPort));
    }

    [Fact]
    public async Task The_proposal_is_free_when_made_and_only_an_installer_may_ask()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        var first = await _service.ProposalAsync(who, "todo", default);
        Assert.Equal(200, first.Status);
        Assert.Equal("todo.example.com", ((ProposalAnswer)first.Body!).Host);
        // the name is taken (by the owner): the next one
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, enabled, cert_source, upstream_host, upstream_port) values ($1, $2, 'todo', '/', 'proxy', true, 'inherit', 'x', 80)", default, Ids.New(), _example);
        Assert.Equal("todo-2.example.com", ((ProposalAnswer)(await _service.ProposalAsync(who, "todo", default)).Body!).Host);
        Assert.Equal("invalid_app", ((ProposalAnswer)(await _service.ProposalAsync(who, "To.Do", default)).Body!).Reason);
        // an app grant gets 404 and nothing else
        var app = await _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5));
        var appWho = await Who(app.Value.Key);
        Assert.Equal(404, (await _service.ProposalAsync(appWho, "todo", default)).Status);
    }

    [Fact]
    public async Task The_setting_chooses_the_domain_of_the_proposal()
    {
        await Setup();
        var other = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'home.example.net', 'single', 'http')", default, other);
        var made = await _store.CreateAsync(new GrantInput("installer", "Installation", null, null, false, "any", [_example, other], [], true, 20, 20, 100, GrantKinds.Installer));
        var who = await Who(made.Value.Key);
        Assert.Equal("todo.example.com", ((ProposalAnswer)(await _service.ProposalAsync(who, "todo", default)).Body!).Host);   // no setting: the first domain by name
        await new SettingsStore(_t.Db).SetInstanceAsync(AppStore.ProposalDomainKey, System.Text.Json.JsonSerializer.Serialize("home.example.net"), default);
        Assert.Equal("todo.home.example.net", ((ProposalAnswer)(await _service.ProposalAsync(who, "todo", default)).Body!).Host);
    }

    [Fact]
    public async Task A_route_of_an_installer_has_the_upstream_and_the_reach_it_asked_for_and_is_idempotent()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        var made = await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "home", null), default);
        Assert.Equal(201, made.Status);
        var answer = (RouteAnswer)made.Body!;
        Assert.Equal(("home", "todo:8080", false), (answer.Reach, answer.Upstream, answer.Protected));
        var row = (await _store.RoutesOfAsync(who.Grant.Id)).Single();
        Assert.Equal((RouteKinds.Proxy, "todo", 8080, true, true, "inherit", who.Grant.Id), (row.Route.Kind, row.Route.UpstreamHost, row.Route.UpstreamPort, row.Route.HomeOnly, row.Route.PreserveHost, row.Route.CertSource, row.Route.MadeBy));
        Assert.False(row.Route.UpstreamTls);
        // the same ask again changes nothing
        var again = await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "home", null), default);
        Assert.Equal(200, again.Status);
        Assert.Equal("unchanged", again.Audit);
        // a different value is a change: reach, then upstream, then the gate
        Assert.Null(((RouteAnswer)(await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "internet", null), default)).Body!).Reason);
        row = (await _store.RoutesOfAsync(who.Grant.Id)).Single();
        Assert.False(row.Route.HomeOnly);
        await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo-web:9000", "internet", true), default);
        row = (await _store.RoutesOfAsync(who.Grant.Id)).Single();
        Assert.Equal(("todo-web", 9000, true), (row.Route.UpstreamHost, row.Route.UpstreamPort, row.Route.Protected));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'created'", default));
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'changed'", default));
    }

    [Fact]
    public async Task An_ask_with_the_gate_and_the_home_network_or_a_bad_upstream_is_refused_before_anything_is_written()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        foreach (var body in new InstallerBody?[] { new("todo:8080", "home", true), new("127.0.0.1:80", "internet", false), new("localhost:80", "internet", false), new("caddy-app:8080", "internet", false), new("todo:0", "internet", false), new(null, "home", false), new("todo:80", "lan", false), null })
        {
            var r = await _service.PutInstallerAsync(who, "todo.example.com", body, default);
            Assert.Equal(400, r.Status);
            Assert.Equal("invalid", r.Audit);
        }
        Assert.Equal(0, await _t.Db.ScalarAsync<long>("select count(*) from routes", default));
        // the rules of the name still apply
        var refused = await _service.PutInstallerAsync(who, "a.b.example.com", new InstallerBody("todo:80", "home", null), default);
        Assert.Equal(400, refused.Status);
        var www = (RouteAnswer)(await _service.PutInstallerAsync(who, "www.example.com", new InstallerBody("todo:80", "home", null), default)).Body!;
        Assert.Equal("name_unavailable", www.Reason);
    }

    [Fact]
    public async Task The_grant_says_its_kind_and_an_app_grant_is_as_it_was()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var answer = (GrantAnswer)(await _service.GrantAsync(await Who(key), default)).Body!;
        Assert.Equal((GrantKinds.Installer, "any"), (answer.Kind, answer.Mode));
        var app = await _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5));
        var appWho = await Who(app.Value.Key);
        Assert.Equal(GrantKinds.App, ((GrantAnswer)(await _service.GrantAsync(appWho, default)).Body!).Kind);
        // an app's route leads where its grant says, is open to everybody, and answers reach "internet"
        var made = await _service.PutAsync(appWho, "x.example.com", false, default);
        var route = (RouteAnswer)made.Body!;
        Assert.Equal(("internet", null), (route.Reach, route.Upstream));
        Assert.False((await _store.RoutesOfAsync(appWho.Grant.Id)).Single().Route.HomeOnly);
    }

    [Fact]
    public async Task The_home_flag_and_the_own_addresses_reach_the_builder_through_the_data_and_the_settings_of_a_revision()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "home", null), default);
        var snapshot = await new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))).SnapshotAsync(default);
        Assert.True(snapshot.Routes.Single().HomeOnly);
        // the flag survives a revision's data (JSON) as it is
        var back = System.Text.Json.JsonSerializer.Deserialize<Snapshot>(System.Text.Json.JsonSerializer.Serialize(snapshot, Changes.Json), Changes.Json)!;
        Assert.True(back.Routes.Single().HomeOnly);
        // the own addresses: the fixed list and the allow-list, canonical and sorted
        await _t.Db.ExecAsync("insert into fixed_addresses (key) values ('203.0.113.9'), ('2001:db8:0:1::/64')", default);
        await new SettingsStore(_t.Db).SetInstanceAsync("protection.allowlist", System.Text.Json.JsonSerializer.Serialize(new[] { "198.51.100.0/24", "203.0.113.9" }), default);
        var settings = await new ProxySettingsSource(new SettingsStore(_t.Db), _t.Db).ReadAsync(default);
        Assert.Equal(["198.51.100.0/24", "2001:db8:0:1::/64", "203.0.113.9"], settings.HomeAddresses);
        // and they are part of the settings a revision keeps
        var kept = System.Text.Json.JsonSerializer.Deserialize<ProxySettings>(System.Text.Json.JsonSerializer.Serialize(settings, Changes.Json), Changes.Json)!;
        Assert.Equal(settings.HomeAddresses, kept.HomeAddresses);
        var built = ConfigBuilder.Build(snapshot, kept with { AppUrl = "https://caddy.example.com" });
        Assert.True(built.Ok, built.Error?.Code);
        Assert.Contains("203.0.113.9", built.Value.Json);
    }
}
