using System.Diagnostics;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Tests;

/// <summary>Who reaches an address, as the proxy matches it, and which addresses a change opens to everybody (pure).</summary>
public class ReachabilityTests
{
    private static readonly DomainData Domain = new(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
    private static RouteData Route(string label, string path = "/", bool signIn = false, DomainData? d = null) =>
        new(Guid.CreateVersion7(), (d ?? Domain).Id, label, path, "proxy", 0, true, "inherit", "up", 80, false, false, false, null, false, null, null, null, null, Protected: signIn);
    private static Snapshot Snap(params RouteData[] r) => new([], [Domain], r);
    private static string[] Opened(Snapshot? before, Snapshot after) => [.. Reachability.Openings(before, after).Select(o => o.Address)];

    [Fact]
    public void The_exact_name_answers_before_the_wildcard_which_covers_one_label_and_takes_the_paths_left_over()
    {
        var state = Reachability.Of(Snap(Route("*"), Route("app", "/admin", signIn: true), Route("app", "/Admin/in")));
        Assert.Equal(Reach.SignIn, state.At("app.example.com", "/admin"));
        Assert.Equal(Reach.SignIn, state.At("app.example.com", "/ADMIN/x"));          // Caddy's path matcher has no case
        Assert.Equal(Reach.Open, state.At("app.example.com", "/admin/in/deeper"));    // the longest path first
        Assert.Equal(Reach.Open, state.At("app.example.com", "/administrator"));      // not under /admin: the wildcard
        Assert.Equal(Reach.Open, state.At("other.example.com", "/"));
        Assert.Equal(Reach.None, state.At("a.b.example.com", "/"));                   // two labels
        Assert.Equal(Reach.None, state.At("example.com", "/"));                       // the domain itself
    }

    [Fact]
    public void The_same_name_of_two_domains_is_one_address()
    {
        var sub = new DomainData(Guid.NewGuid(), "os.example.com", "single", true, "http", null, true);
        var wild = Route("*.os");
        var door = Route("", d: sub, signIn: true) with { Label = "a" };
        var before = new Snapshot([], [Domain, sub], [wild, door]);
        Assert.Equal(["a.os.example.com"], Opened(before, before with { Routes = [wild] }));
    }

    [Fact]
    public void Only_what_was_not_open_before_is_an_opening()
    {
        var open = Route("app");
        Assert.Empty(Opened(Snap(open), Snap(open, Route("app", "/more"))));          // it was reachable through the route over it
        Assert.Equal(["app.example.com"], Opened(null, Snap(open)));
        Assert.Equal(["app.example.com/x"], Opened(Snap(open, Route("app", "/x", signIn: true)), Snap(open)));
        Assert.Empty(Opened(Snap(open), Snap()));
    }

    [Fact]
    public void Two_thousand_routes_are_compared_at_once()
    {
        var routes = Enumerable.Range(0, 1900).Select(i => Route($"h{i / 4}", i % 4 == 0 ? "/" : $"/p{i}", signIn: true))
            .Concat(Enumerable.Range(0, 100).Select(i => Route("*", $"/w{i}", signIn: true))).ToArray();
        var before = Snap(routes);
        var after = Snap([.. routes.Select(r => r.PathPrefix == "/" ? r with { Protected = false } : r)]);
        var watch = Stopwatch.StartNew();
        var opened = Reachability.Openings(before, after);
        watch.Stop();
        Assert.True(opened.Count >= 475, opened.Count.ToString());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }
}
