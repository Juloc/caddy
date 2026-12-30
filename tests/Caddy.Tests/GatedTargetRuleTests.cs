using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The target of an ask (ARCHITECTURE.md, section 13): where a route with a sign-in leads is not given to a second name (TEST-01). Made-up names and addresses.</summary>
public class GatedTargetRuleTests
{
    private static readonly Guid G = Guid.Parse("00000000-0000-7000-8000-0000000000e1"), Other = Guid.Parse("00000000-0000-7000-8000-0000000000e2");
    private static readonly DomainData Example = new(Guid.Parse("00000000-0000-7000-8000-0000000000f1"), "example.com", "single", true, "http", null, true);
    private static readonly GrantRule Installer = new(G, true, "any", [Example.Id], [], true, 10, 10, GrantKinds.Installer);
    private static readonly GrantRule App = new(G, true, "public", [Example.Id], [], true, 10, 10);

    // every name of these tests resolves to a place of its own
    private static readonly TargetReach Apart = new(new[] { "up", "other", "x" }.ToDictionary(h => h, h => (IReadOnlySet<string>)new HashSet<string> { h }));
    private static AppWorld World(WorldRoute[] routes, params GatedRoute[] gated) => new([Example], routes, ["www"], 0, 0, 0, null, gated, Reach: Apart);

    [Fact]
    public void A_target_of_a_protected_route_of_the_owner_or_another_app_is_refused_with_its_why_and_a_different_port_is_not()
    {
        var owner = World([new("dock.example.com", null, "up:9000", true)], new GatedRoute("dock.example.com", null, "up:9000"));
        foreach (var grant in new[] { Installer, App })
        {
            Assert.Equal("gated_target", AppRules.Check(grant, "dock2.example.com", false, owner, null, "up:9000"));
            Assert.Equal("gated_target", AppRules.Check(grant, "dock2.example.com", grant.Kind == GrantKinds.Installer, owner, null, "up:9000"));   // asking for the sign-in too does not make it the grant's
            Assert.Equal("same_target_as_protected", AppRules.GatedWhy(grant, "dock2.example.com", false, owner, "up:9000"));
            Assert.Null(AppRules.Check(grant, "dock2.example.com", false, owner, null, "up:9001"));              // another port
            Assert.Null(AppRules.Check(grant, "dock2.example.com", false, owner, null, "other:9000"));           // another host
            Assert.Null(AppRules.Check(grant, "dock2.example.com", false, owner, null, null));                   // no target known
        }
        var app = World([new("dock.example.com", Other, "up:9000", true)], new GatedRoute("dock.example.com", Other, "up:9000"));
        Assert.Equal("same_target_as_protected", AppRules.GatedWhy(Installer, "dock2.example.com", true, app, "up:9000"));
        // the host of the target is compared without case
        var upper = World([], new GatedRoute("dock.example.com", null, "UP:9000"));
        Assert.Equal("gated_target", AppRules.Check(Installer, "dock2.example.com", false, upper, null, "up:9000"));
        Assert.Equal("gated_target", AppRules.Check(Installer, "dock2.example.com", false, World([], new GatedRoute("dock.example.com", null, "up:9000")), null, "Up:9000"));
    }

    [Fact]
    public void A_route_the_grant_holds_itself_may_be_moved_only_with_the_sign_in()
    {
        var mine = World([new("todo.example.com", G, "up:9000", true)], new GatedRoute("todo.example.com", G, "up:9000"));
        Assert.Null(AppRules.Check(Installer, "todo2.example.com", true, mine, null, "up:9000"));               // the move keeps the sign-in
        Assert.Equal("gated_target", AppRules.Check(Installer, "todo2.example.com", false, mine, null, "up:9000"));
        Assert.Equal("protected_required", AppRules.GatedWhy(Installer, "todo2.example.com", false, mine, "up:9000"));
        // another holder's route with the same target as well: it is not the grant's
        var both = World([new("todo.example.com", G, "up:9000", true), new("dock.example.com", null, "up:9000", true)], new GatedRoute("todo.example.com", G, "up:9000"), new GatedRoute("dock.example.com", null, "up:9000"));
        Assert.Equal("same_target_as_protected", AppRules.GatedWhy(Installer, "todo2.example.com", true, both, "up:9000"));
    }

    [Fact]
    public void The_same_ask_for_a_route_the_grant_holds_already_is_no_change_and_the_name_is_checked_first()
    {
        var mine = World([new("todo.example.com", G, "up:9000", true)], new GatedRoute("todo.example.com", G, "up:9000"));
        Assert.Null(AppRules.Check(Installer, "todo.example.com", true, mine, null, "up:9000"));
        Assert.Equal("gated_target", AppRules.Check(Installer, "todo.example.com", false, mine, null, "up:9000"));   // taking the sign-in away is the same refusal
        // a name that is taken is name_unavailable whatever its target is
        var taken = World([new("dock2.example.com", null, "x:1")], new GatedRoute("dock.example.com", null, "up:9000"));
        Assert.Equal("name_unavailable", AppRules.Check(Installer, "dock2.example.com", false, taken, null, "up:9000"));
    }

    [Fact]
    public void The_proposal_answers_the_same_and_the_take_over_of_a_hand_route_is_not_touched()
    {
        var owner = World([new("dock.example.com", null, "up:9000", true)], new GatedRoute("dock.example.com", null, "up:9000"));
        var ask = new InstallerAsk("up", 9000, false, false);
        var refused = InstallerRules.Propose(Installer, "dock2", "example.com", owner, ask);
        Assert.Null(refused.Host); Assert.Equal("gated_target", refused.Reason);
        Assert.Equal("dock2.example.com", InstallerRules.Propose(Installer, "dock2", "example.com", owner, new InstallerAsk("up", 9001, false, false)).Host);
        Assert.Equal("dock2.example.com", InstallerRules.Propose(Installer, "dock2", "example.com", owner).Host);   // no upstream named: as before
        // adopt: the hand route on the host is taken as before, whatever else leads to its target
        var hand = new HandRoute("todo.example.com", RouteKinds.Proxy, true, false, false, false, false, "up", 9000, true, null);
        var world = new AppWorld([Example], [new("todo.example.com", null, "up:9000")], ["www"], 0, 0, 0, [hand], [new GatedRoute("dock.example.com", null, "up:9000")]);
        Assert.Equal("same_upstream", AppRules.Adopt(Installer, "todo.example.com", new InstallerAsk("up", 9000, false, false, true), world, DateTimeOffset.UnixEpoch).Basis);
    }
}
