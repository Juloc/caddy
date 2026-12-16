using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Caddy.Apps;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The first setup against a real database (ARCHITECTURE.md, section 16; TEST-01): the install file, the grant, the door's refusals, what a setup makes, and the steps.</summary>
public sealed class SetupFlowTests : IClassFixture<TestDb>, IDisposable
{
    private readonly TestDb _t;
    private readonly ManualTime _clock = new(DateTimeOffset.Parse("2026-12-16T10:00:00Z"));
    private const string Address = "203.0.113.7", SetupKey = "made-up-setup-key-0001", OtherKey = "made-up-setup-key-0002";
    private readonly FakeData _data = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-setup-" + Guid.NewGuid().ToString("N"));
    private AppStore _apps = null!;
    private SetupStore _setups = null!;
    private ProxyStore _proxy = null!;
    private RevisionStore _revisions = null!;
    private AppDoor _door = null!;
    private ApplyEngine _engine = null!;
    private SetupService _service = null!;
    private SetupSeed _seed = null!;
    private readonly FakeSetupApply _apply = new();
    private readonly FakeNetwork _network = new();
    private readonly FakeEvents _events = new();

    public SetupFlowTests(TestDb t) { _t = t; Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class FakeSetupApply : ISetupApply
    {
        public int Runs; public Func<Task<Result<ApplyOutcome>>>? Run;
        public Task<Result<ApplyOutcome>> ApplyForSetupAsync() { Runs++; return Run is null ? Task.FromResult<Result<ApplyOutcome>>(new ApplyOutcome(ApplyState.Applied, Guid.NewGuid(), null, null, [], [])) : Run(); }
    }

    private sealed class FakeNetwork : ISetupNetwork
    {
        public bool CheckOff { get; set; } = true;
        public Dictionary<string, IPAddress[]> Names = [];
        public IPAddress? V4, V6 = IPAddress.Parse("2001:db8::10");
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken ct) => Task.FromResult<IReadOnlyList<IPAddress>>(Names.GetValueOrDefault(name, []));
        public Task<IPAddress?> ServerAddressAsync(bool v6, CancellationToken ct) => Task.FromResult(v6 ? V6 : V4);
    }

    private sealed class FakeEvents : ICertificateEvents
    {
        public Dictionary<string, CertificateEvent> Last_ = [];
        public CertificateEvent? Last(string name) => Last_.GetValueOrDefault(name);
    }

    private async Task Setup(bool domainExists = false)
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("update proxy_state set live_revision_id = null, live_digest = null", default);
        await _t.Db.ExecAsync("truncate app_setup, app_audit, app_removed, app_grant_domains, app_grants, routes, domains, dns_providers, revision_steps, revisions, certificate_checks, fixed_addresses cascade", default);
        await _t.Db.ExecAsync("insert into proxy_state (id) values (1) on conflict do nothing", default);
        await _t.Db.ExecAsync("delete from instance_settings", default);
        var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        _proxy = new ProxyStore(_t.Db, box);
        _revisions = new RevisionStore(_t.Db);
        _apps = new AppStore(_t.Db, new SettingsStore(_t.Db), _clock);
        _setups = new SetupStore(_t.Db, _clock);
        var limiter = new AppLimiter(_clock);
        _door = new AppDoor(_apps, limiter, _clock);
        var engine = _engine = new ApplyEngine(new FakeGateway(), new FakeLock(), new SnapshotSource(_proxy), _data, _data, _revisions);
        var applier = new AppApplier(_apps, engine, _revisions, null, _clock, NullLogger<AppApplier>.Instance);
        var appService = new AppService(_apps, limiter, applier, _revisions, _data, _clock);
        _service = new SetupService(_apps, _setups, _proxy, appService, _revisions, _data, _apply, _network, _events, _clock, NullLogger<SetupService>.Instance);
        _seed = new SetupSeed(_dir, _apps, _setups, NullLogger<SetupSeed>.Instance);
        if (domainExists) await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'other.example.com', 'single', 'http')", default, Ids.New());
    }

    private async Task<AppPrincipal> Who(string key)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(Address);
        ctx.Request.Method = "POST"; ctx.Request.Path = "/api/apps/v1/setup/domain";
        ctx.Request.Headers.Authorization = "Bearer " + key;
        Assert.True(await _door.CheckAsync(ctx));
        return (AppPrincipal)ctx.Items[AppDoor.PrincipalKey]!;
    }

    private async Task<AppPrincipal> SetupGrant(string key = SetupKey)
    {
        Assert.True(await _apps.CreateSetupAsync("julos-setup", AppKeys.Hash(key)));
        return await Who(key);
    }

    private static SetupBody Names(string domain = "example.com", params string[] labels) =>
        new(domain, "names", null, [.. (labels.Length == 0 ? ["os"] : labels).Select(l => new SetupNameBody(l, "julos:8080", null))]);

    private static SetupBody Wildcard() => new("example.com", "wildcard", new("netcup", new() { ["customer_number"] = J("12345"), ["api_key"] = J("key-1"), ["api_password"] = J("pass-1") }), [new("os", "julos:8080", null)]);
    private static JsonElement J(string s) => JsonSerializer.SerializeToElement(s);

    private async Task<DoorResult> Post(AppPrincipal who, SetupBody body)
    {
        var r = await _service.PostAsync(who, body, default);
        if (_service.LastRun is { } run) await run;
        return r;
    }

    private static string CodeOf(DoorResult r) => (string)r.Body!.GetType().GetProperty("error")!.GetValue(r.Body)!;

    // ---------- install.json

    private static string Hex(string key) => Convert.ToHexStringLower(AppKeys.Hash(key));
    private static string Entry(string key, string name = "julos-setup") => "\"setup\":{\"name\":\"" + name + "\",\"key_hash\":\"" + Hex(key) + "\"}";
    private string Install(string json) { var p = Path.Combine(_dir, "install.json"); File.WriteAllText(p, json); return p; }
    private const string Link = """{"hub":"https://hub.example.com","origin":"https://caddy.example.com","code":"jos_inst_abcdefghijklmnopqrstuvwxyz"}""";

    [Fact]
    public async Task Install_json_without_the_entry_is_left_alone_and_makes_no_grant()
    {
        await Setup();
        var path = Install(Link);
        _seed.Take();
        await _seed.CreateAsync();
        Assert.Equal(Link, File.ReadAllText(path));
        Assert.Empty(await _apps.GrantsAsync());
        Assert.False(File.Exists(Path.Combine(_dir, SetupSeed.KeptName)));
        // no file at all: nothing either
        File.Delete(path);
        _seed.Take(); await _seed.CreateAsync();
        Assert.Empty(await _apps.GrantsAsync());
    }

    [Fact]
    public async Task The_entry_is_taken_out_for_the_base_and_makes_one_grant_that_the_door_finds_by_its_hash()
    {
        await Setup();
        var path = Install(Link[..^1] + "," + Entry(SetupKey) + "}");
        _seed.Take();
        // what the base reads is exactly what it knew before (it refuses a file with a member it does not know)
        using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
            Assert.Equal(["hub", "origin", "code"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        await _seed.CreateAsync();
        var grant = Assert.Single(await _apps.GrantsAsync());
        Assert.Equal(("julos-setup", GrantKinds.Setup, "any", 0), (grant.Name, grant.Kind, grant.Mode, grant.Domains.Count));
        Assert.False(File.Exists(Path.Combine(_dir, SetupSeed.KeptName)));
        // the key is found by its hash; another key is not
        var who = await Who(SetupKey);
        Assert.Equal(grant.Id, who.Grant.Id);
        var ctx = new DefaultHttpContext(); ctx.Connection.RemoteIpAddress = IPAddress.Parse(Address); ctx.Request.Headers.Authorization = "Bearer " + OtherKey;
        Assert.False(await _door.CheckAsync(ctx));
        // once: a second start with the same entry makes nothing more
        Install(Link[..^1] + "," + Entry(SetupKey) + "}");
        _seed.Take(); await _seed.CreateAsync();
        Assert.Single(await _apps.GrantsAsync());
    }

    [Fact]
    public async Task A_file_with_only_the_entry_is_gone_for_the_base_and_a_bad_entry_makes_no_grant()
    {
        await Setup();
        var path = Install("{" + Entry(SetupKey) + "}");
        _seed.Take();
        Assert.False(File.Exists(path));
        await _seed.CreateAsync();
        Assert.Single(await _apps.GrantsAsync());

        await Setup();
        path = Install("{" + Entry(SetupKey, "Not A Name") + ",\"hub\":\"https://hub.example.com\"}");
        _seed.Take(); await _seed.CreateAsync();
        Assert.Empty(await _apps.GrantsAsync());
        Assert.Equal("""{"hub":"https://hub.example.com"}""", File.ReadAllText(path));
    }

    [Fact]
    public async Task No_grant_is_made_when_the_instance_has_a_domain_already()
    {
        await Setup(domainExists: true);
        Install("{" + Entry(SetupKey) + "}");
        _seed.Take(); await _seed.CreateAsync();
        Assert.Empty(await _apps.GrantsAsync());
    }

    [Fact]
    public async Task An_entry_kept_when_the_app_stopped_before_the_migrations_is_made_at_the_next_start()
    {
        await Setup();
        File.WriteAllText(Path.Combine(_dir, SetupSeed.KeptName), "{\"name\":\"julos-setup\",\"key_hash\":\"" + Hex(SetupKey) + "\"}");
        _seed.Take();   // no install.json any more
        await _seed.CreateAsync();
        Assert.Single(await _apps.GrantsAsync());
    }

    // ---------- CADDY_BOOT_ROUTES

    [Fact]
    public async Task The_boot_routes_are_the_owners_own_routes_on_a_local_domain_made_once()
    {
        await Setup();
        string? text = "julos.local=julos:8080,caddy.julos.local=caddy-app:8080,docker.julos.local=docker-app:8080";
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_BOOT_ROUTES" ? text : null, _t.Db, NullLogger.Instance, default, _proxy);
        var domain = Assert.Single(await _proxy.DomainsAsync());
        Assert.Equal(("julos.local", "single", "http"), (domain.Name, domain.CertPlan, domain.Challenge));
        var routes = await _proxy.RoutesAsync();
        Assert.Equal(["", "caddy", "docker"], routes.Select(r => r.Label).Order());
        Assert.All(routes, r => Assert.Null(r.MadeBy));   // by hand: the owner sees and changes them
        Assert.Equal(("caddy-app", 8080), (routes.Single(r => r.Label == "caddy").UpstreamHost, routes.Single(r => r.Label == "caddy").UpstreamPort));
        Assert.Equal(["julos.local=julos:8080", "caddy.julos.local=caddy-app:8080", "docker.julos.local=docker-app:8080"], System.Text.Json.JsonSerializer.Deserialize<string[]>((await new SettingsStore(_t.Db).GetInstanceAsync())["proxy.bootRoutes"])!);
        // the owner deletes one: a restart does not make it again
        await _proxy.DeleteRouteAsync(routes.Single(r => r.Label == "docker").Id);
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_BOOT_ROUTES" ? text : null, _t.Db, NullLogger.Instance, default, _proxy);
        Assert.Equal(2, (await _proxy.RoutesAsync()).Count);
    }

    [Fact]
    public async Task A_bad_boot_route_is_skipped_and_the_good_ones_are_made()
    {
        await Setup();
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_BOOT_ROUTES" ? "julos.local=julos:8080,nope,Big.local=a:1,x.local=a:99999" : null, _t.Db, NullLogger.Instance, default, _proxy);
        Assert.Equal("julos.local", Assert.Single(await _proxy.DomainsAsync()).Name);
        Assert.Equal("", Assert.Single(await _proxy.RoutesAsync()).Label);
    }

    [Fact]
    public async Task The_local_names_of_the_first_start_do_not_close_the_setup_door()
    {
        await Setup();
        var who = await SetupGrant();
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_BOOT_ROUTES" ? "julos.local=julos:8080" : null, _t.Db, NullLogger.Instance, default, _proxy);
        Assert.Equal(0, await _setups.DomainCountAsync());
        Assert.Equal(202, (await Post(who, Names())).Status);
        Assert.Equal(["example.com", "julos.local"], (await _proxy.DomainsAsync()).Select(d => d.Name).Order());
        Assert.Equal(1, await _setups.DomainCountAsync());
    }

    // ---------- the door

    [Fact]
    public async Task Names_mode_makes_the_domain_and_the_routes_of_the_grant_applies_and_the_grant_becomes_an_installer()
    {
        await Setup();
        var who = await SetupGrant();
        var answer = await Post(who, Names(labels: ["os", "files"]));
        Assert.Equal(202, answer.Status);
        Assert.Equal("running", answer.Body!.GetType().GetProperty("setup")!.GetValue(answer.Body));
        // a domain with a certificate for every name by its own (HTTP-01), no provider
        var domain = Assert.Single(await _proxy.DomainsAsync());
        Assert.Equal(("example.com", "single", "http", null), (domain.Name, domain.CertPlan, domain.Challenge, domain.DnsProviderId));
        Assert.Empty(await _proxy.ProvidersAsync());
        // the routes are the grant's: they count against its limits and are in its audit
        var grant = (await _apps.FindAsync(who.Grant.Id))!;
        Assert.Equal((GrantKinds.Installer, 2, 100, 30, 100), (grant.Kind, grant.RoutesUsed, grant.MaxRoutes, grant.NewNamesPerDay, grant.ChangesPerDay));
        Assert.Equal([domain.Id], grant.Domains.Select(d => d.Id));
        var routes = await _apps.RoutesOfAsync(grant.Id);
        Assert.Equal(["files.example.com", "os.example.com"], routes.Select(r => r.Host).Order());
        Assert.All(routes, r => Assert.Equal(("julos", 8080, false, false, "inherit"), (r.Route.UpstreamHost, r.Route.UpstreamPort, r.Route.Protected, r.Route.HomeOnly, r.Route.CertSource)));
        Assert.Equal(2, await _t.Db.ScalarAsync<long>("select count(*) from app_audit where grant_id = $1 and result in ('created', 'moved')", default, grant.Id));
        // the ordinary apply ran, and its end is written down
        Assert.Equal(1, _apply.Runs);
        Assert.Equal("done", (await _setups.FindAsync(grant.Id))!.State);
        Assert.Equal(domain.Id, (await _setups.FindAsync(grant.Id))!.DomainId);
        // the key still works, now as an installer's
        Assert.Equal(GrantKinds.Installer, (await Who(SetupKey)).Grant.View.Kind);
    }

    [Fact]
    public async Task Wildcard_mode_makes_the_provider_with_its_secret_sealed_and_a_wildcard_domain_by_DNS()
    {
        await Setup();
        var who = await SetupGrant();
        Assert.Equal(202, (await Post(who, Wildcard())).Status);
        var provider = Assert.Single(await _proxy.ProvidersAsync());
        Assert.Equal(("netcup", "12345", true), (provider.Kind, provider.CustomerNumber, provider.HasSecret));
        var stored = await _t.Db.ScalarAsync<string>("select encode(secret_box, 'escape') from dns_providers", default);
        Assert.DoesNotContain("key-1", stored);   // sealed, as the providers of the owner are
        var secret = (await _proxy.SecretAsync(provider.Id))!.Value;
        Assert.Equal(("key-1", "pass-1"), (secret.ApiKey, secret.ApiPassword));
        var domain = Assert.Single(await _proxy.DomainsAsync());
        Assert.Equal(("wildcard", "dns", provider.Id), (domain.CertPlan, domain.Challenge, domain.DnsProviderId));
        Assert.Equal("os.example.com", Assert.Single(await _apps.RoutesOfAsync(who.Grant.Id)).Host);
    }

    [Fact]
    public async Task The_door_is_for_the_setup_grant_once_while_there_is_no_domain()
    {
        await Setup();
        var who = await SetupGrant();
        // a grant of another kind has nothing to do here
        // (the other grants need a domain: they are made after the first setup below)
        Assert.Equal(202, (await Post(who, Names())).Status);
        Assert.Equal(409, (await Post(who, Names("example.org"))).Status);
        Assert.Equal("setup_done", CodeOf(await Post(who, Names("example.org"))));
        Assert.Single(await _proxy.DomainsAsync());
        Assert.Equal(1, _apply.Runs);
        var example = (await _proxy.DomainsAsync())[0].Id;
        var other = await _apps.CreateAsync(new GrantInput("pages", "Pages", "up", 9000, false, "public", [example], [], true, 5, 5));
        var plain = await _apps.CreateAsync(new GrantInput("inst", "Installation", null, null, false, "any", [example], [], true, 5, 5, 100, GrantKinds.Installer));
        foreach (var key in new[] { other.Value.Key, plain.Value.Key })
        {
            var r = await _service.PostAsync(await Who(key), Names("example.net"), default);
            Assert.Equal((403, "forbidden"), (r.Status, CodeOf(r)));
            Assert.Equal(403, (await _service.GetAsync(await Who(key), default)).Status);
        }
        Assert.Single(await _proxy.DomainsAsync());
    }

    [Fact]
    public async Task A_setup_grant_cannot_ask_when_the_instance_has_a_domain_already()
    {
        await Setup();
        var who = await SetupGrant();
        await _t.Db.ExecAsync("insert into domains (id, name, cert_plan, challenge) values ($1, 'mine.example.com', 'single', 'http')", default, Ids.New());
        var r = await Post(who, Names());
        Assert.Equal((409, "setup_done"), (r.Status, CodeOf(r)));
        Assert.Equal(0, _apply.Runs);
        Assert.Equal(GrantKinds.Setup, (await _apps.FindAsync(who.Grant.Id))!.Kind);
    }

    [Fact]
    public async Task A_body_that_is_not_valid_makes_nothing_and_the_grant_may_ask_again()
    {
        await Setup();
        var who = await SetupGrant();
        foreach (var (body, code) in new (SetupBody, string)[]
        {
            (Names("nodot"), "invalid_domain"),
            (Names() with { Mode = null }, "invalid_mode"),
            (Names() with { Mode = "wildcard" }, "provider_required"),
            (Wildcard() with { Provider = new("cloudflare", new()) }, "provider_unsupported"),
            (Wildcard() with { Provider = new("netcup", new()) }, "invalid_token"),
            (Names() with { Names = [] }, "invalid_names"),
            (Names() with { Names = [new("os", "julos:8080", true)] }, "gate_not_configured"),
        })
        {
            var r = await Post(who, body);
            Assert.Equal((400, code), (r.Status, CodeOf(r)));
        }
        Assert.Empty(await _proxy.DomainsAsync());
        Assert.Empty(await _proxy.ProvidersAsync());
        Assert.Equal(GrantKinds.Setup, (await _apps.FindAsync(who.Grant.Id))!.Kind);
        Assert.Equal(202, (await Post(who, Names())).Status);
    }

    [Fact]
    public async Task A_setup_that_cannot_be_made_whole_is_taken_back_and_may_be_asked_again()
    {
        await Setup();
        var who = await SetupGrant();
        // a provider with the label the setup would take exists: the provider cannot be made
        await _proxy.CreateProviderAsync("Setup example.com", "1", "", "k", "p");
        var r = await Post(who, Wildcard());
        Assert.Equal((409, "provider.label_taken"), (r.Status, CodeOf(r)));
        Assert.Empty(await _proxy.DomainsAsync());
        Assert.Equal((GrantKinds.Setup, 0), ((await _apps.FindAsync(who.Grant.Id))!.Kind, (await _apps.FindAsync(who.Grant.Id))!.RoutesUsed));
        Assert.Null(await _setups.FindAsync(who.Grant.Id));
        Assert.Equal(202, (await Post(who, Names())).Status);
    }

    [Fact]
    public async Task A_failed_apply_is_told_as_an_error_with_a_code_and_the_steps_stay()
    {
        await Setup();
        var who = await SetupGrant();
        _apply.Run = () => Task.FromResult<Result<ApplyOutcome>>(new ApplyOutcome(ApplyState.RolledBack, null, "verify.config_differs", "The proxy did not take it.", [], []));
        Assert.Equal(202, (await Post(who, Names())).Status);
        var status = await Get(who);
        Assert.Equal(("example.com", "names", "verify.config_differs"), (status.Domain, status.Mode, status.Error!.Code));
        Assert.Equal("The proxy did not take it.", status.Error.Text);
        Assert.Equal("os.example.com", Assert.Single(status.Steps).Name);
    }

    [Fact]
    public async Task A_setup_that_was_running_when_the_app_stopped_is_applied_again_at_the_next_start()
    {
        await Setup();
        var who = await SetupGrant();
        var gate = new TaskCompletionSource<Result<ApplyOutcome>>();
        _apply.Run = () => gate.Task;
        Assert.Equal(202, (await _service.PostAsync(who, Names(), default)).Status);
        Assert.Equal("running", (await _setups.FindAsync(who.Grant.Id))!.State);
        // (the first run never ends: the app stops here) the next start looks for what still runs
        _apply.Run = null;
        await _service.ResumeAsync();
        await _service.LastRun!;
        Assert.Equal("done", (await _setups.FindAsync(who.Grant.Id))!.State);
        gate.SetCanceled();
    }

    [Fact]
    public async Task The_ordinary_apply_puts_the_domain_and_the_names_live_and_the_steps_say_so()
    {
        await Setup();
        var who = await SetupGrant();
        _apply.Run = () => _engine.ApplyAsync(new ApplyRequest(null, "setup", "setup"), default);
        Assert.Equal(202, (await Post(who, Names(labels: ["os", "files"]))).Status);
        var record = (await _setups.FindAsync(who.Grant.Id))!;
        Assert.Equal(("done", null), (record.State, record.ErrorCode));
        var live = (await _revisions.LiveDataAsync(default))!;
        Assert.Equal(["example.com"], live.Domains.Select(d => d.Name));
        Assert.Equal(["files", "os"], live.Routes.Select(r => r.Label).Order());
        Assert.All(live.Routes, r => Assert.Equal(who.Grant.Id, r.MadeBy));   // made by the grant, so they are the grant's
        Assert.All((await Get(who)).Steps, s => Assert.Equal("live", s.Route));
    }

    // ---------- the steps

    private async Task<SetupStatus> Get(AppPrincipal who)
    {
        var r = await _service.GetAsync(who, default);
        Assert.Equal(200, r.Status);
        return (SetupStatus)r.Body!;
    }

    [Fact]
    public async Task Before_the_setup_the_setup_grant_has_nothing_to_read()
    {
        await Setup();
        var who = await SetupGrant();
        Assert.Equal(404, (await _service.GetAsync(who, default)).Status);
    }

    [Fact]
    public async Task The_steps_say_how_far_each_name_is()
    {
        await Setup();
        var who = await SetupGrant();
        _apply.Run = () => new TaskCompletionSource<Result<ApplyOutcome>>().Task;   // the apply is still running: nothing is live
        await _service.PostAsync(who, Names(labels: ["os", "files"]), default);

        // CADDY_DNS_CHECK=off: every name is seen, whatever DNS says
        _network.CheckOff = true;
        var status = await Get(who);
        Assert.Equal(["os.example.com", "files.example.com"], status.Steps.Select(s => s.Name));   // in the order they were sent
        Assert.All(status.Steps, s => Assert.Equal(("seen", "waiting", "waiting"), (s.Dns, s.Cert, s.Route)));
        Assert.Null(status.Error);

        // the check is on: nothing resolves yet / resolves to the server / to another address / the server's own address is not known
        _network.CheckOff = false;
        _network.V4 = IPAddress.Parse("192.0.2.10");
        _network.Names["os.example.com"] = [IPAddress.Parse("192.0.2.10")];
        _network.Names["files.example.com"] = [IPAddress.Parse("192.0.2.99")];
        status = await Get(who);
        Assert.Equal(["seen", "wrong_address"], status.Steps.Select(s => s.Dns));
        _network.Names.Clear();
        Assert.All((await Get(who)).Steps, s => Assert.Equal("waiting", s.Dns));
        _network.V4 = null;
        _network.Names["os.example.com"] = [IPAddress.Parse("192.0.2.99")];
        Assert.Equal("waiting", (await Get(who)).Steps[0].Dns);

        // the certificate: the proxy's last attempt failed after the setup began / a valid one is served
        var started = (await _setups.FindAsync(who.Grant.Id))!.StartedAt;
        _events.Last_["os.example.com"] = new CertificateEvent(started.AddMinutes(2), false, "no answer from the authority");
        Assert.Equal(["failed", "waiting"], (await Get(who)).Steps.Select(s => s.Cert));
        _events.Last_["os.example.com"] = new CertificateEvent(started.AddMinutes(-9), false, "an old one");
        Assert.Equal("waiting", (await Get(who)).Steps[0].Cert);
        await _t.Db.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('os.example.com', 'os.example.com', 'CN=Test', $1, $2, $3, null, now())", default,
            _clock.GetUtcNow().AddDays(-1), _clock.GetUtcNow().AddDays(80), new[] { "os.example.com" });
        Assert.Equal(["issued", "waiting"], (await Get(who)).Steps.Select(s => s.Cert));

        // the route: live when the live revision has it
        var routes = await _apps.RoutesOfAsync(who.Grant.Id);
        var domains = await _proxy.DomainsAsync();
        var os = routes.Single(r => r.Host == "os.example.com").Route;
        var revision = await _revisions.InsertAsync(new NewRevision(null, "t", "t", "apply", null, new Snapshot([], domains, [os]), "{}", "d1", "applied", null, null), default);
        await _revisions.SealAppliedAsync(revision.Id, "d1", default);
        Assert.Equal(["live", "waiting"], (await Get(who)).Steps.Select(s => s.Route));
    }
}
