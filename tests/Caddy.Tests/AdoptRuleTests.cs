using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>
/// An installer takes over a route of the owner's (ARCHITECTURE.md, section 13, "Taking over a route"): the pure rules as a table (TEST-01). Same upstream: adopted as it is; a target that did not answer for a day:
/// replaced; everything else is refused with the reason <c>held_by_hand</c> or <c>held_by_app</c>.
/// </summary>
public class AdoptRuleTests
{
    private static readonly Guid G = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), Other = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly DomainData Example = new(Guid.Parse("00000000-0000-7000-8000-0000000000d1"), "example.com", "single", true, "http", null, true);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private const string Host = "todo.example.com";

    private static GrantRule Grant() => new(G, true, "any", [Example.Id], [], true, 10, 10, GrantKinds.Installer);

    private static HandRoute Hand(string host = Host, string upstream = "todo", int port = 8080, bool prot = false, bool home = false, bool group = false, bool abroad = false, bool enabled = true, bool applied = true,
        string kind = RouteKinds.Proxy, TimeSpan? down = null) =>
        new(host, kind, enabled, prot, home, group, abroad, upstream, port, applied, down is { } d ? Now - d : null);

    private static AppWorld World(HandRoute? hand, params WorldRoute[] routes) =>
        new([Example], routes.Length > 0 ? routes : [new WorldRoute(Host, null)], ["www", "caddy"], 0, 0, 0, hand is null ? [] : [hand]);

    private static InstallerAsk Ask(string host = "todo", int port = 8080, bool prot = false, bool home = false, string? sameAsHost = null, int sameAsPort = 0) => new(host, port, home, prot, true, sameAsHost, sameAsPort);

    private static Adoption Adopt(HandRoute? hand, InstallerAsk? ask = null, params WorldRoute[] routes) => AppRules.Adopt(Grant(), Host, ask ?? Ask(), World(hand, routes), Now);

    // ---------- (a) the same upstream

    [Fact]
    public void The_same_upstream_is_adopted_as_it_is()
    {
        var a = Adopt(Hand());
        Assert.True(a.Ok); Assert.Equal("same_upstream", a.Basis); Assert.Null(a.Why);
    }

    [Fact]
    public void The_host_of_the_upstream_is_compared_without_case_and_the_port_exactly()
    {
        Assert.Equal("same_upstream", Adopt(Hand(upstream: "Todo")).Basis);
        Assert.Equal("same_upstream", Adopt(Hand(), Ask(host: "TODO")).Basis);
        var port = Adopt(Hand(port: 9090));
        Assert.False(port.Ok); Assert.Equal("held_by_hand", port.Why);                                      // another port is another service
        Assert.Equal("held_by_hand", Adopt(Hand(upstream: "todo-web")).Why);                                // another host too
    }

    // ---------- (a') the installer says: this address reaches the same container

    [Fact]
    public void The_address_the_installer_names_as_the_same_container_is_taken_and_replaced_for_the_plain_name_only()
    {
        var hand = Hand(upstream: "192.0.2.10", port: 8090);
        var a = Adopt(hand, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090));
        Assert.True(a.Ok); Assert.Equal("same_as", a.Basis);
        Assert.Equal("same_as", Adopt(Hand(upstream: "Docker-Host", port: 8090), Ask(sameAsHost: "docker-host", sameAsPort: 8090)).Basis);   // the host without case
        Assert.Equal("held_by_hand", Adopt(hand, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8091)).Why);                                      // the port exactly
        Assert.Equal("held_by_hand", Adopt(hand, Ask(sameAsHost: "192.0.2.11", sameAsPort: 8090)).Why);
        Assert.Equal("held_by_hand", Adopt(hand, Ask()).Why);                                                                                // no same_as: as before
        Assert.Equal("held_by_hand", Adopt(hand with { UpstreamTls = true }, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090)).Why);          // the PUT cannot say tls
        // never another label than the app's plain name: todo-2 is an alternative the proposal offers
        var two = AppRules.Adopt(Grant(), "todo-2.example.com", Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090), World(hand with { Host = "todo-2.example.com" }, new WorldRoute("todo-2.example.com", null)), Now);
        Assert.False(two.Ok); Assert.Equal("held_by_hand", two.Why);
        // and the old limits stay: protected would be dropped, home-only, other grant, switched off
        Assert.False(Adopt(hand with { Protected = true }, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090)).Ok);
        Assert.False(Adopt(hand with { HomeOnly = true }, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090)).Ok);
        Assert.False(Adopt(hand with { Enabled = false }, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090)).Ok);
        Assert.Equal("held_by_app", Adopt(hand, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090), new WorldRoute(Host, Other)).Why);
    }

    [Theory]
    [InlineData("192.0.2.10:8090", true)]
    [InlineData("docker-host:8090", true)]
    [InlineData(":8090", true)]
    [InlineData(":0", false)]
    [InlineData(":70000", false)]
    [InlineData(":08090", false)]
    [InlineData(":", false)]
    [InlineData(":80a", false)]
    [InlineData("192.0.2.10", false)]
    [InlineData("192.0.2.10:0", false)]
    [InlineData("192.0.2.10:70000", false)]
    [InlineData("192.0.2.10:08090", false)]
    [InlineData("a b:80", false)]
    [InlineData("/run/admin.sock:80", false)]
    [InlineData("", false)]
    public void The_same_as_address_is_checked_like_an_upstream_and_may_be_an_address(string sameAs, bool valid) =>
        Assert.Equal(valid, InstallerRules.Parse(new InstallerBody("todo:8080", "internet", null, true, sameAs), []) is not null);

    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.0.5", true)]
    [InlineData("fd00::5", true)]
    [InlineData("host.docker.internal", true)]
    [InlineData("Host.Docker.Internal", true)]
    [InlineData("172.32.0.1", false)]          // outside 172.16/12
    [InlineData("192.169.0.1", false)]
    [InlineData("192.0.2.10", false)]          // public
    [InlineData("127.0.0.1", false)]           // loopback
    [InlineData("::1", false)]
    [InlineData("localhost", false)]
    [InlineData("docker-host", false)]         // a host name
    [InlineData("pages.example.com", false)]
    [InlineData("2001:db8::1", false)]
    public void A_port_only_same_as_matches_only_a_private_address_or_the_docker_host_name(string upstream, bool matches)
    {
        var a = Adopt(Hand(upstream: upstream, port: 8090), Ask(sameAsHost: "", sameAsPort: 8090));
        Assert.Equal(matches, a.Ok);
        if (matches) Assert.Equal("same_as", a.Basis); else Assert.Equal("held_by_hand", a.Why);
        Assert.False(Adopt(Hand(upstream: upstream, port: 8091), Ask(sameAsHost: "", sameAsPort: 8090)).Ok);   // another port never
    }

    [Fact]
    public void The_port_only_form_keeps_every_other_limit()
    {
        var hand = Hand(upstream: "10.0.0.5", port: 8090);
        var ask = Ask(sameAsHost: "", sameAsPort: 8090);
        Assert.True(Adopt(hand, ask).Ok);
        Assert.False(Adopt(hand with { Protected = true }, ask).Ok);
        Assert.False(Adopt(hand with { HomeOnly = true }, ask).Ok);
        Assert.False(Adopt(hand with { UpstreamTls = true }, ask).Ok);
        Assert.Equal("held_by_app", Adopt(hand, ask, new WorldRoute(Host, Other)).Why);
        var two = AppRules.Adopt(Grant(), "todo-2.example.com", ask, World(hand with { Host = "todo-2.example.com" }, new WorldRoute("todo-2.example.com", null)), Now);
        Assert.False(two.Ok);                                                                               // never another label than the plain name
        Assert.Equal((Host, true), (Propose(World(hand), ask).Host, Propose(World(hand), ask).Adopt));     // the proposal knows it too
    }

    [Fact]
    public void The_proposal_knows_same_as_and_the_plain_name_check_leaves_the_alternatives_out()
    {
        var world = World(Hand(upstream: "192.0.2.10", port: 8090));
        var yes = Propose(world, Ask(sameAsHost: "192.0.2.10", sameAsPort: 8090));
        Assert.Equal((Host, true), (yes.Host, yes.Adopt));
        Assert.Equal(("todo-2.example.com", null), (Propose(world, Ask()).Host, Propose(world, Ask()).Adopt));
        Assert.True(InstallerRules.IsPlainName("todo")); Assert.True(InstallerRules.IsPlainName("my-app")); Assert.False(InstallerRules.IsPlainName("todo-2")); Assert.False(InstallerRules.IsPlainName("todo-9")); Assert.False(InstallerRules.IsPlainName("To_Do"));
    }

    // ---------- (b) a target that did not answer for a day

    [Theory]
    [InlineData(23, 59, false)]
    [InlineData(24, 0, true)]
    [InlineData(48, 0, true)]
    public void A_target_that_did_not_answer_for_24_hours_may_be_replaced_and_one_that_did_for_less_may_not(int hours, int minutes, bool taken)
    {
        var a = Adopt(Hand(upstream: "old", port: 9000, down: new TimeSpan(hours, minutes, 0)));
        Assert.Equal(taken, a.Ok);
        Assert.Equal(taken ? "stale" : "held_by_hand", taken ? a.Basis : a.Why);
    }

    [Fact]
    public void Without_a_probe_state_nothing_is_stale()
    {
        var a = Adopt(Hand(upstream: "old", port: 9000));                                                   // DownSince null: a restart forgets, no state is no proof
        Assert.False(a.Ok); Assert.Equal("held_by_hand", a.Why);
    }

    // ---------- never

    [Fact]
    public void A_route_of_another_grant_is_held_by_app_even_when_it_would_fit()
    {
        var a = Adopt(Hand(), null, new WorldRoute(Host, Other));
        Assert.False(a.Ok); Assert.Equal("held_by_app", a.Why);
        Assert.Equal("held_by_app", Adopt(Hand(), null, new WorldRoute(Host, null), new WorldRoute(Host, Other)).Why);   // however many routes the host has
    }

    [Fact]
    public void More_than_one_route_on_the_host_or_none_the_rules_know_is_held_by_hand()
    {
        Assert.Equal("held_by_hand", Adopt(Hand(), null, new WorldRoute(Host, null), new WorldRoute(Host, null)).Why);   // a path route besides
        Assert.Equal("held_by_hand", Adopt(null).Why);                                                      // a route that only runs (deleted in the draft), or of a kind that is not listed
        Assert.Equal("held_by_hand", Adopt(Hand(host: "other.example.com")).Why);
    }

    [Theory]
    [InlineData("protected_dropped")]
    [InlineData("home_only")]
    [InlineData("custom")]
    [InlineData("redirect")]
    [InlineData("answer")]
    [InlineData("abroad")]
    [InlineData("group")]
    [InlineData("disabled")]
    [InlineData("not_applied")]
    public void A_route_with_more_than_the_PUT_can_say_is_the_owners_even_with_the_same_upstream(string what)
    {
        var hand = what switch
        {
            "protected_dropped" => Hand(prot: true),
            "home_only" => Hand(home: true),
            "custom" => Hand(kind: RouteKinds.Custom),
            "redirect" => Hand(kind: RouteKinds.Redirect),
            "answer" => Hand(kind: RouteKinds.Answer),
            "abroad" => Hand(abroad: true),
            "group" => Hand(group: true),
            "disabled" => Hand(enabled: false),
            _ => Hand(applied: false),
        };
        var a = Adopt(hand, Ask(prot: false));
        Assert.False(a.Ok); Assert.Equal("held_by_hand", a.Why);
        // and not through staleness either
        Assert.False(Adopt(hand with { UpstreamHost = "old", UpstreamPort = 9000, DownSince = Now - TimeSpan.FromDays(3) }, Ask(prot: false)).Ok);
    }

    [Fact]
    public void A_protected_route_may_be_taken_when_the_PUT_keeps_the_sign_in_and_an_open_one_when_it_adds_it()
    {
        Assert.True(Adopt(Hand(prot: true), Ask(prot: true)).Ok);
        Assert.False(Adopt(Hand(prot: true), Ask(prot: false)).Ok);                                         // that would drop the sign-in
        Assert.True(Adopt(Hand(prot: false), Ask(prot: true)).Ok);
    }

    [Fact]
    public void A_reserved_label_and_the_name_of_a_domain_are_never_taken()
    {
        var www = AppRules.Adopt(Grant(), "www.example.com", Ask(), World(Hand(host: "www.example.com"), new WorldRoute("www.example.com", null)), Now);
        Assert.False(www.Ok); Assert.Equal("held_by_hand", www.Why);
        var apex = AppRules.Adopt(Grant(), "example.com", Ask(), World(Hand(host: "example.com"), new WorldRoute("example.com", null)), Now);
        Assert.False(apex.Ok);
    }

    // ---------- the answer without adopt, and how the plain Check and the reason fit

    [Fact]
    public void Without_adopt_the_name_stays_unavailable_and_says_who_holds_it()
    {
        var world = World(Hand());
        Assert.Equal("name_unavailable", AppRules.Check(Grant(), Host, false, world));                      // the old reason stays
        Assert.Equal("held_by_hand", AppRules.WhyHeld(Grant(), Host, world));
        var app = World(Hand(), new WorldRoute(Host, Other));
        Assert.Equal("name_unavailable", AppRules.Check(Grant(), Host, false, app));
        Assert.Equal("held_by_app", AppRules.WhyHeld(Grant(), Host, app));
        // a wildcard of the owner's, a reserved label: his
        Assert.Equal("held_by_hand", AppRules.WhyHeld(Grant(), Host, World(null, new WorldRoute("*.example.com", null))));
        Assert.Equal("held_by_hand", AppRules.WhyHeld(Grant(), "www.example.com", World(null)));
    }

    // ---------- the proposal

    private static ProposalAnswer Propose(AppWorld world, InstallerAsk? ask) => InstallerRules.Propose(Grant(), "todo", null, world, ask, Now);

    [Fact]
    public void The_proposal_prefers_the_plain_name_when_adopt_would_hold_and_only_then()
    {
        var world = World(Hand());
        var yes = Propose(world, Ask());
        Assert.Equal((Host, true), (yes.Host, yes.Adopt));
        // today's behaviour: no upstream known, or a route that adopt would refuse
        var none = Propose(world, null);
        Assert.Equal(("todo-2.example.com", null), (none.Host, none.Adopt));
        var other = Propose(World(Hand(port: 9090)), Ask());
        Assert.Equal(("todo-2.example.com", null), (other.Host, other.Adopt));
        var app = Propose(World(Hand(), new WorldRoute(Host, Other)), Ask());
        Assert.Equal(("todo-2.example.com", null), (app.Host, app.Adopt));
        // a free name is simply free
        var free = Propose(World(null, new WorldRoute("other.example.com", null)), Ask());
        Assert.Equal((Host, null), (free.Host, free.Adopt));
        // only the plain name is ever adopted: todo-2 is the owner's, todo is not adoptable: none
        var second = new WorldRoute("todo-2.example.com", null);
        var onlyPlain = Propose(World(Hand(host: "todo-2.example.com"), new WorldRoute(Host, Other), second), Ask());
        Assert.NotEqual("todo-2.example.com", onlyPlain.Host);
    }

    [Fact]
    public void The_body_of_a_PUT_carries_adopt_as_a_flag_that_defaults_to_false()
    {
        var ask = InstallerRules.Parse(new InstallerBody("todo:8080", "internet", null, true), []);
        Assert.True(ask!.Adopt);
        Assert.False(InstallerRules.Parse(new InstallerBody("todo:8080", "internet", null), [])!.Adopt);
        Assert.False(InstallerRules.Parse(new InstallerBody("todo:8080", "internet", null, false), [])!.Adopt);
    }

    [Fact]
    public void The_plan_of_an_apply_takes_the_route_over_with_the_grant_and_says_so()
    {
        var route = new RouteData(Guid.NewGuid(), Example.Id, "todo", "/", RouteKinds.Proxy, 0, true, "inherit", "todo", 8080, false, false, true, null, false, null, null, null, null);
        var saved = new AppRouteRow(route with { MadeBy = G, Protected = true }, Host, false, Now);
        var plan = AppApplyPlan.Build(new Snapshot([], [Example], [route]), [saved], new Dictionary<Guid, bool> { [G] = true });
        Assert.Equal([AppApplyPlan.Adopted], plan.Items.Select(i => i.Kind));
        var taken = plan.Data.Routes.Single();
        Assert.Equal((G, true), (taken.MadeBy, taken.Protected));
        Assert.Equal(route, plan.Adopted!.Single().Before);                                                 // what to go back to when the proxy refuses it
        // once the live data carries the grant, nothing is left to do
        Assert.True(AppApplyPlan.Build(plan.Data, [saved], new Dictionary<Guid, bool> { [G] = true }).IsEmpty);
        // the words of the history
        var words = RevisionReason.Parse(AppApplyPlan.Reason(plan.Items, new Dictionary<Guid, string> { [G] = "docker" }))!;
        Assert.Equal([new ReasonItem("adopted", "docker", Host, true)], words.Items);
    }
}
