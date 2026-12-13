using System.Text.Json;
using System.Text.Json.Serialization;
using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The pure rules of the installer grant (ARCHITECTURE.md, section 13; TEST-01): the shape of its ask, the search for a free name and what a grant of that kind allows.</summary>
public class InstallerRuleTests
{
    private static readonly Guid G = Guid.Parse("00000000-0000-7000-8000-0000000000b1"), Other = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly DomainData Example = new(Guid.Parse("00000000-0000-7000-8000-0000000000c1"), "example.com", "single", true, "http", null, true);
    private static readonly DomainData Home = new(Guid.Parse("00000000-0000-7000-8000-0000000000c2"), "home.example.net", "single", true, "http", null, true);
    private static readonly DomainData Off = new(Guid.Parse("00000000-0000-7000-8000-0000000000c3"), "aaa.example.org", "single", true, "http", null, false);
    private static readonly DomainData Foreign = new(Guid.Parse("00000000-0000-7000-8000-0000000000c4"), "foreign.net", "single", true, "http", null, true);

    private static GrantRule Installer(bool enabled = true, int max = 50, int perDay = 50, string[]? patterns = null, params DomainData[] domains) =>
        new(G, enabled, "any", [.. (domains.Length == 0 ? [Example, Home, Off] : domains).Select(d => d.Id)], patterns ?? [], patterns is null, max, perDay, GrantKinds.Installer);

    private static AppWorld World(int inUse = 0, string[]? reserved = null, params WorldRoute[] routes) => new([Example, Home, Off, Foreign], routes, reserved ?? ["www", "caddy"], inUse, 0, 0);

    // ---------- the proposal

    [Fact]
    public void The_proposal_is_the_app_id_on_the_domain_of_the_setting()
    {
        var p = InstallerRules.Propose(Installer(), "todo", "home.example.net", World());
        Assert.Equal(("todo.home.example.net", "todo", "home.example.net", null), (p.Host, p.Label, p.Domain, p.Reason));
    }

    [Theory]
    [InlineData(null)]                    // no setting
    [InlineData("")]
    [InlineData("foreign.net")]           // not a domain of the grant
    [InlineData("aaa.example.org")]       // a domain of the grant that is switched off
    [InlineData("nowhere.test")]
    public void Without_a_usable_setting_the_first_domain_of_the_grant_that_is_on_is_used(string? preferred) =>
        Assert.Equal("todo.example.com", InstallerRules.Propose(Installer(), "todo", preferred, World()).Host);   // example.com < home.example.net by name; aaa.example.org is off

    [Fact]
    public void A_taken_name_gets_a_number_from_two_to_nine_and_then_no_proposal()
    {
        static WorldRoute R(string host, Guid? by = null) => new(host, by);
        Assert.Equal("todo-2.example.com", InstallerRules.Propose(Installer(), "todo", "example.com", World(routes: R("todo.example.com"))).Host);
        Assert.Equal("todo-3.example.com", InstallerRules.Propose(Installer(), "todo", "example.com", World(routes: [R("todo.example.com"), R("todo-2.example.com", Other)])).Host);
        // a wildcard of the owner covers every one of them
        var all = InstallerRules.Propose(Installer(), "todo", "example.com", World(routes: R("*.example.com")));
        Assert.Null(all.Host);
        Assert.Equal("name_unavailable", all.Reason);
        // nine are taken: todo, todo-2 ... todo-9
        var nine = Enumerable.Range(1, 9).Select(n => R(n == 1 ? "todo.example.com" : $"todo-{n}.example.com")).ToArray();
        Assert.Equal("name_unavailable", InstallerRules.Propose(Installer(), "todo", "example.com", World(routes: nine)).Reason);
        Assert.Equal("todo-1.example.com", InstallerRules.Propose(Installer(), "todo-1", "example.com", World()).Host);   // an id may end in a number
    }

    [Fact]
    public void A_name_the_installer_holds_already_is_proposed_again()
    {
        var p = InstallerRules.Propose(Installer(max: 1), "todo", "example.com", World(inUse: 1, routes: new WorldRoute("todo.example.com", G)));
        Assert.Equal("todo.example.com", p.Host);   // a reinstall asks for what it has: the limit does not count it as new
    }

    [Fact]
    public void A_reserved_name_is_skipped_like_a_taken_one()
    {
        var p = InstallerRules.Propose(Installer(), "www", "example.com", World());
        Assert.Equal("www-2.example.com", p.Host);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Todo")]
    [InlineData("to.do")]
    [InlineData("-todo")]
    [InlineData("to_do")]
    [InlineData("this-app-id-is-far-too-long-to-be-an-id-of-anything-ok")]
    public void An_app_id_that_is_no_id_gets_invalid_app(string app) => Assert.Equal("invalid_app", InstallerRules.Propose(Installer(), app, null, World()).Reason);

    [Fact]
    public void Reasons_that_are_the_same_for_every_name_end_the_search()
    {
        Assert.Equal("grant_disabled", InstallerRules.Propose(Installer(enabled: false), "todo", null, World()).Reason);
        Assert.Equal("limit_reached", InstallerRules.Propose(Installer(max: 2), "todo", null, World(inUse: 2)).Reason);
        Assert.Equal("no_domain", InstallerRules.Propose(Installer(domains: Off), "todo", null, World()).Reason);
    }

    [Fact]
    public void The_patterns_of_the_grant_apply_to_a_proposal_too()
    {
        var grant = Installer(patterns: ["todo", "site-*"]);
        Assert.Equal("todo.example.com", InstallerRules.Propose(grant, "todo", null, World()).Host);
        Assert.Equal("name_not_allowed", InstallerRules.Propose(grant, "notes", null, World()).Reason);
        // "todo" is taken and "todo-2" fits no pattern: nothing is proposed, and the reason is the one of the last name tried
        Assert.Equal("name_not_allowed", InstallerRules.Propose(grant, "todo", null, World(routes: new WorldRoute("todo.example.com", null))).Reason);
        Assert.Equal("site-a.example.com", InstallerRules.Propose(grant, "site-a", null, World()).Host);
    }

    [Fact]
    public void A_proposal_says_host_null_with_its_reason_and_names_the_parts_when_there_is_one()
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        Assert.Equal("""{"host":null,"reason":"name_unavailable"}""", JsonSerializer.Serialize(new ProposalAnswer(null, null, null, "name_unavailable"), json));
        Assert.Equal("""{"host":"todo.example.com","label":"todo","domain":"example.com"}""", JsonSerializer.Serialize(new ProposalAnswer("todo.example.com", "todo", "example.com", null), json));
    }

    // ---------- what an installer grant allows

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_installer_takes_both_kinds_of_route_and_an_app_grant_only_its_own(bool wantProtected)
    {
        Assert.Null(AppRules.Check(Installer(), "todo.example.com", wantProtected, World()));
        var app = new GrantRule(G, true, "public", [Example.Id], ["*"], true, 5, 5);
        Assert.Equal(wantProtected ? "mode_not_allowed" : null, AppRules.Check(app, "todo.example.com", wantProtected, World()));
    }

    [Fact]
    public void An_installer_is_bound_by_the_same_rules_of_the_name_as_any_app()
    {
        Assert.Equal("invalid_host", AppRules.Check(Installer(), "a.b.example.com", false, World()));
        Assert.Equal("not_in_grant", AppRules.Check(Installer(), "todo.foreign.net", false, World()));
        Assert.Equal("domain_disabled", AppRules.Check(Installer(), "todo.aaa.example.org", false, World()));
        Assert.Equal("grant_disabled", AppRules.Check(Installer(enabled: false), "todo.example.com", false, World()));
        Assert.Equal("name_unavailable", AppRules.Check(Installer(), "www.example.com", false, World()));
        Assert.Equal("limit_reached", AppRules.Check(Installer(max: 1), "todo.example.com", false, World(inUse: 1)));
    }

    // ---------- the body of the ask

    private static InstallerAsk? Ask(string? upstream, string? reach, bool? prot = null) => InstallerRules.Parse(new InstallerBody(upstream, reach, prot), ["caddy-app", "own-host"]);

    [Fact]
    public void Both_reaches_are_asked_for_and_become_the_flag()
    {
        Assert.Equal(new InstallerAsk("todo", 8080, true, false), Ask("todo:8080", "home"));
        Assert.Equal(new InstallerAsk("todo", 8080, false, false), Ask("todo:8080", "internet"));
        Assert.Equal(new InstallerAsk("todo", 8080, false, true), Ask("todo:8080", "internet", true));
        Assert.Equal("todo:8080", Ask("todo:8080", "home")!.Upstream);
        Assert.Equal("home", Ask("todo:8080", "home")!.Reach);
        Assert.Equal("internet", Ask("todo:8080", "internet")!.Reach);
    }

    [Fact]
    public void The_gate_is_only_possible_with_the_internet() => Assert.Null(Ask("todo:8080", "home", true));

    [Theory]
    [InlineData("todo:1", true)]
    [InlineData("todo:65535", true)]
    [InlineData("my-app_1:8080", true)]
    [InlineData("my-app_1.web:8080", false)]         // a single label: no dotted name
    [InlineData("db.internal.example.com:5432", false)]
    [InlineData("own-host:8080", false)]             // the app's host name is one of its own names
    [InlineData("todo:0", false)]
    [InlineData("todo:65536", false)]
    [InlineData("todo:080", false)]
    [InlineData("todo:-1", false)]
    [InlineData("todo:80a", false)]
    [InlineData("todo:", false)]
    [InlineData(":8080", false)]
    [InlineData("todo", false)]
    [InlineData("", false)]
    [InlineData("todo:8080:9090", false)]
    [InlineData("Todo:8080", false)]                 // upper case is no service name
    [InlineData("-todo:8080", false)]
    [InlineData("to do:8080", false)]
    [InlineData("todo/x:8080", false)]
    [InlineData("todo@host:8080", false)]
    [InlineData("http://todo:8080", false)]
    [InlineData("192.0.2.10:8080", false)]           // an address is no service
    [InlineData("10.0.0.1:8080", false)]
    [InlineData("127.0.0.1:8080", false)]
    [InlineData("127.1:8080", false)]                // short forms of an address
    [InlineData("2130706433:8080", false)]
    [InlineData("0x7f.1:8080", false)]
    [InlineData("1.2.3:80", false)]
    [InlineData("[::1]:8080", false)]
    [InlineData("::1:8080", false)]
    [InlineData("localhost:8080", false)]
    [InlineData("api.localhost:8080", false)]
    [InlineData("caddy-app:8080", false)]            // this app's own alias
    [InlineData("app-:8080", false)]                 // names the build refuses (ProxyValidator.IsUpstreamHost)
    [InlineData("a..b:8080", false)]
    [InlineData("app.:8080", false)]
    [InlineData("app\n:8080", false)]
    public void The_upstream_is_a_service_name_and_a_port(string upstream, bool valid) => Assert.Equal(valid, Ask(upstream, "internet") is not null);

    [Theory]
    [InlineData(null, "home")]
    [InlineData("todo:8080", null)]
    [InlineData("todo:8080", "")]
    [InlineData("todo:8080", "lan")]
    [InlineData("todo:8080", "Home")]
    public void Upstream_and_a_known_reach_are_both_needed(string? upstream, string? reach) => Assert.Null(Ask(upstream, reach));

    [Fact]
    public void A_missing_body_is_not_an_ask() => Assert.Null(InstallerRules.Parse(null, ["caddy-app"]));

    [Fact]
    public void A_name_is_checked_against_the_alias_of_the_app_as_it_is_set()
    {
        Assert.NotNull(InstallerRules.Parse(new InstallerBody("caddy-app:8080", "home", null), ["other-alias"]));
        Assert.Null(InstallerRules.Parse(new InstallerBody("other-alias:8080", "home", null), ["other-alias"]));
        Assert.Null(InstallerRules.Parse(new InstallerBody("second:8080", "home", null), ["other-alias", "second"]));   // any of the own names
    }

    // ---------- the setting

    [Theory]
    [InlineData("\"example.com\"", "\"example.com\"")]
    [InlineData("\"\"", "\"\"")]
    [InlineData("\"Example.com\"", null)]
    [InlineData("\"exa mple.com\"", null)]
    [InlineData("\"*.example.com\"", null)]
    [InlineData("\"example.com:443\"", null)]
    [InlineData("42", null)]
    [InlineData("null", null)]
    public void The_proposal_domain_is_a_domain_name_or_empty(string json, string? stored)
    {
        var rule = AppStore.Rules.Single(r => r.Key == AppStore.ProposalDomainKey);
        Assert.Equal(Base.Web.Settings.SettingScope.Instance, rule.Scope);
        Assert.Equal(stored, rule.Normalize(JsonDocument.Parse(json).RootElement));
    }

    // ---------- the owner's form

    [Fact]
    public void The_form_of_an_installer_asks_for_no_target_and_no_access_and_one_of_an_app_still_does()
    {
        var domains = new[] { new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true) };
        var ids = new[] { domains[0].Id };
        var (installer, error) = GrantChecks.Check(new Caddy.GrantRequest("installer", "Installation", null, null, null, null, ids, [], true, null, null, Kind: "installer"), domains, true);
        Assert.Null(error);
        Assert.Equal((GrantKinds.Installer, "any", null, null), (installer!.Kind, installer.Mode, installer.UpstreamHost, installer.UpstreamPort));
        var (_, appError) = GrantChecks.Check(new Caddy.GrantRequest("pages", "Pages", null, null, null, "public", ids, [], true, null, null), domains, true);
        Assert.Equal(["upstreamHost", "upstreamPort"], appError!.Fields!.Keys.Order().ToArray());   // an app without a target says so at its fields
        var (_, kindError) = GrantChecks.Check(new Caddy.GrantRequest("x", "X", null, null, null, null, ids, [], true, null, null, Kind: "root"), domains, true);
        Assert.Contains("kind", kindError!.Fields!.Keys);
    }

    // ---------- a change of reach or upstream goes live and is waited for until it does

    private static RouteData Route(bool home, string host = "todo", int port = 8080) =>
        new(Guid.Parse("00000000-0000-7000-8000-0000000000f1"), Example.Id, "todo", "/", "proxy", 0, true, "inherit", host, port, false, false, true, null, false, null, null, null, null, MadeBy: G, HomeOnly: home);

    [Fact]
    public void A_state_waits_for_the_apply_until_reach_and_upstream_are_live_too()
    {
        var saved = new AppRouteRow(Route(home: true), "todo.example.com", false, DateTimeOffset.UtcNow);
        Assert.Equal(AppStates.CertPending, AppStates.Of(true, saved, Route(home: true), null, false, false)!.State);
        Assert.Equal(AppStates.Asked, AppStates.Of(true, saved, Route(home: false), null, false, true)!.State);               // the reach changed
        Assert.Equal(AppStates.Asked, AppStates.Of(true, saved, Route(home: true, port: 9090), null, false, true)!.State);     // the upstream changed
        Assert.Equal(AppStates.Asked, AppStates.Of(true, saved, Route(home: true, host: "todo-web"), null, false, true)!.State);
        Assert.Equal(AppStates.Active, AppStates.Of(true, saved, Route(home: true), null, false, true)!.State);
    }

    [Fact]
    public void The_apply_of_apps_takes_a_new_reach_and_a_new_upstream_into_the_live_route()
    {
        var live = new Snapshot([], [Example], [Route(home: false)]);
        var saved = new AppRouteRow(Route(home: true, host: "todo-web", port: 9000), "todo.example.com", false, DateTimeOffset.UtcNow);
        var plan = AppApplyPlan.Build(live, [saved], new Dictionary<Guid, bool> { [G] = true });
        var route = plan.Data.Routes.Single();
        Assert.Equal((true, "todo-web", 9000), (route.HomeOnly, route.UpstreamHost, route.UpstreamPort));
        Assert.Equal(AppApplyPlan.Changed, plan.Items.Single().Kind);
        // nothing differs: nothing to apply
        Assert.Empty(AppApplyPlan.Build(new Snapshot([], [Example], [saved.Route]), [saved], new Dictionary<Guid, bool> { [G] = true }).Items);
    }
}
