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
        _service = new AppService(_store, limiter, applier, revisions, _data, _clock, reaches: new TargetReaches(FakeResolver.Usual()));
        _example = Ids.New();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'example.com', 'single', 'http')", default, _example);
    }

    private async Task<(GrantView Grant, string Key)> MakeInstaller(string[]? patterns = null, int max = 20, int perDay = 20, int changes = 100, string name = "installer")
    {
        var made = await _store.CreateAsync(new GrantInput(name, "Installation", null, null, false, "any", [_example], patterns ?? [], patterns is null, max, perDay, changes, GrantKinds.Installer));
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
    public async Task A_second_name_of_a_protected_container_or_of_the_app_is_not_given_to_an_installer()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, enabled, cert_source, upstream_host, upstream_port, protected) values ($1, $2, 'files', '/', 'proxy', true, 'inherit', 'files', 9000, true)", default, Ids.New(), _example);
        var second = await _service.PutInstallerAsync(who, "second.example.com", new InstallerBody("files-alias:9000", "internet", false), default);
        Assert.Equal(("refused", "gated_target"), (((RouteAnswer)second.Body!).State, ((RouteAnswer)second.Body!).Reason));
        Assert.Equal(201, (await _service.PutInstallerAsync(who, "blog.example.com", new InstallerBody("blog:9000", "internet", false), default)).Status);
        Assert.Equal(400, (await _service.PutInstallerAsync(who, "panel.example.com", new InstallerBody("panel:8080", "internet", false), default)).Status);
    }

    [Fact]
    public async Task The_settings_of_a_build_name_the_other_names_of_the_app_among_the_targets()
    {
        await Setup();
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, enabled, cert_source, upstream_host, upstream_port) values ($1, $2, 'panel', '/', 'proxy', true, 'inherit', 'panel', 8080)", default, Ids.New(), _example);
        var source = new ProxySettingsSource(new SettingsStore(_t.Db), _t.Db, reaches: new TargetReaches(FakeResolver.Usual()));
        var routes = await _t.Db.QueryAsync(ProxyStore.WantedRoutesSql, ProxyStore.ReadRoute, default);
        Assert.Null((await source.ReadAsync(default)).AppAliases);   // a plain read (the gate does one for every request) looks no name up
        var snapshot = new Snapshot([], [], routes);
        Assert.Equal(["panel"], (await ApplyLogic.BuildSettingsAsync(snapshot, source, default)).AppAliases);
        // stored settings of an earlier revision keep theirs
        Assert.Equal(["old", "panel"], (await source.WithAppAliasesAsync(new ProxySettings(AppAliases: ["old"]), routes, default)).AppAliases);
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

    // ---------- a move of an address (ARCHITECTURE.md, section 13)

    private Task<DoorResult> Put(AppPrincipal who, string host, string upstream) => _service.PutInstallerAsync(who, host, new InstallerBody(upstream, "internet", null), default);

    private static string? Reason(DoorResult r) => ((RouteAnswer)r.Body!).Reason;

    [Fact]
    public async Task A_move_at_the_maximum_succeeds_with_one_route_more_and_a_second_new_host_is_refused()
    {
        await Setup();
        var (_, key) = await MakeInstaller(max: 2);
        var who = await Who(key);
        Assert.Equal(201, (await Put(who, "ai-2.example.com", "ai:8080")).Status);
        Assert.Equal(201, (await Put(who, "todo.example.com", "todo:8080")).Status);
        // the grant is full: another upstream is refused
        Assert.Equal("limit_reached", Reason(await Put(who, "notes.example.com", "notes:8080")));
        // the same upstream on a new host is a move: the new route first, the count is the maximum plus one for the moment
        var moved = await Put(who, "ai.example.com", "ai:8080");
        Assert.Equal((201, null), (moved.Status, Reason(moved)));
        Assert.Equal(3, await _t.Db.ScalarAsync<long>("select count(*) from routes where made_by = $1", default, who.Grant.Id));
        Assert.Equal(1, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'moved'", default));
        // still full for anything else, a second new host of another upstream is refused while the move stands
        Assert.Equal("limit_reached", Reason(await Put(who, "notes.example.com", "notes:8080")));
        // the old route goes: back to normal (the apply deletes the row; here the row is deleted as the apply does)
        Assert.Equal(202, (await _service.DeleteAsync(who, "ai-2.example.com", default)).Status);
        await _t.Db.ExecAsync("delete from routes where removal_asked", default);
        Assert.Equal("limit_reached", Reason(await Put(who, "notes.example.com", "notes:8080")));   // 2 of 2 again, the maximum holds
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from routes where made_by = $1", default, who.Grant.Id));
    }

    [Fact]
    public async Task A_move_uses_no_new_name_slot_but_one_change_of_the_day()
    {
        await Setup();
        var (_, key) = await MakeInstaller(max: 50, perDay: 2, changes: 3);
        var who = await Who(key);
        Assert.Equal(201, (await Put(who, "a.example.com", "a:80")).Status);
        Assert.Equal(201, (await Put(who, "b.example.com", "b:80")).Status);
        // two new names of two are used; a third new name is refused, a move is not
        Assert.Equal("limit_reached", Reason(await Put(who, "c.example.com", "c:80")));
        Assert.Equal(201, (await Put(who, "a2.example.com", "a:80")).Status);
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where result = 'created'", default));
        // it was the third change of three: the next move is refused (a move counts as a change)
        Assert.Equal("limit_reached", Reason(await Put(who, "b2.example.com", "b:80")));
        Assert.Equal(3, (await _store.ChangesTodayAsync(who.Grant.Id)).Changes);
    }

    [Fact]
    public async Task A_third_route_with_the_same_upstream_is_not_free()
    {
        await Setup();
        var (_, key) = await MakeInstaller(max: 2);
        var who = await Who(key);
        await Put(who, "a.example.com", "a:80");
        await Put(who, "b.example.com", "b:80");
        Assert.Equal(201, (await Put(who, "a2.example.com", "a:80")).Status);                    // the move
        Assert.Equal("limit_reached", Reason(await Put(who, "a3.example.com", "a:80")));        // a second one is no move: it holds two routes of that upstream
        Assert.Equal(3, await _t.Db.ScalarAsync<long>("select count(*) from routes where made_by = $1", default, who.Grant.Id));
    }

    [Fact]
    public async Task The_migration_raises_the_old_installer_pair_and_leaves_what_the_owner_set_and_the_apps_alone()
    {
        await Setup();
        var (low, _) = await MakeInstaller(max: 5, perDay: 5, changes: 20, name: "docker");
        var (own, _) = await MakeInstaller(max: 7, perDay: 9, changes: 20, name: "other");
        var (half, _) = await MakeInstaller(max: 5, perDay: 9, changes: 20, name: "half");
        var (high, _) = await MakeInstaller(max: 5, perDay: 5, changes: 250, name: "busy");
        var app = (await _store.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [_example], [], true, 5, 5, 20))).Value.Grant;
        var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Caddy/Migrations/031_installer_limits.sql"));
        await _t.Db.ExecAsync(sql, default);
        async Task<(int, int, int)> Of(Guid id) => (await _t.Db.ScalarAsync<int>("select max_routes from app_grants where id = $1", default, id), await _t.Db.ScalarAsync<int>("select new_names_per_day from app_grants where id = $1", default, id), await _t.Db.ScalarAsync<int>("select changes_per_day from app_grants where id = $1", default, id));
        Assert.Equal((100, 30, 60), await Of(low.Id));
        Assert.Equal((7, 9, 20), await Of(own.Id));
        Assert.Equal((5, 9, 20), await Of(half.Id));
        Assert.Equal((100, 30, 250), await Of(high.Id));          // the changes of a day are only raised when below 60
        Assert.Equal((5, 5, 20), await Of(app.Id));
        await _t.Db.ExecAsync(sql, default);                       // twice is the same
        Assert.Equal((100, 30, 60), await Of(low.Id));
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

    [Fact]
    public async Task A_target_of_a_protected_route_is_refused_at_the_door_and_the_proposal_says_so_and_a_protected_move_stays_protected()
    {
        await Setup();
        var (_, key) = await MakeInstaller();
        var who = await Who(key);
        // the owner's protected route leads to dock:8080
        await _t.Db.ExecAsync("insert into routes (id, domain_id, label, path_prefix, kind, enabled, cert_source, upstream_host, upstream_port, protected) values ($1, $2, 'dock', '/', 'proxy', true, 'inherit', 'dock', 8080, true)", default, Ids.New(), _example);
        var refused = await _service.PutInstallerAsync(who, "dock2.example.com", new InstallerBody("dock:8080", "internet", null), default);
        var answer = (RouteAnswer)refused.Body!;
        Assert.Equal((AppStates.Refused, "gated_target", "same_target_as_protected"), (answer.State, answer.Reason, answer.Why));
        Assert.Empty(await _store.RoutesOfAsync(who.Grant.Id));
        Assert.Equal("refused:gated_target", refused.Audit);
        var proposal = (ProposalAnswer)(await _service.ProposalAsync(who, "dock2", default, new InstallerBody("dock:8080", "internet", null))).Body!;
        Assert.Equal(("gated_target", null), (proposal.Reason, proposal.Host));
        Assert.Equal("dock2.example.com", ((ProposalAnswer)(await _service.ProposalAsync(who, "dock2", default, new InstallerBody("dock:8081", "internet", null))).Body!).Host);   // another port
        Assert.Equal(201, (await Put(who, "dock3.example.com", "dock:8081")).Status);
        // the installer's own protected route: a move to a new host keeps the sign-in, and without it the same refusal
        Assert.Equal(201, (await _service.PutInstallerAsync(who, "todo.example.com", new InstallerBody("todo:8080", "internet", true), default)).Status);
        var plain = (RouteAnswer)(await _service.PutInstallerAsync(who, "todo2.example.com", new InstallerBody("todo:8080", "internet", false), default)).Body!;
        Assert.Equal(("gated_target", "protected_required"), (plain.Reason, plain.Why));
        Assert.Equal(201, (await _service.PutInstallerAsync(who, "todo2.example.com", new InstallerBody("todo:8080", "internet", true), default)).Status);
    }
}
