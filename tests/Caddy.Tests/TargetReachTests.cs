using System.Net;
using System.Text.Json.Nodes;
using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>Names and addresses of a made-up Docker host: who resolves to what, and what the reverse lookup says.</summary>
internal sealed class FakeResolver : ITargetResolver
{
    private readonly Dictionary<string, string> _addresses = new(StringComparer.OrdinalIgnoreCase), _names = new(StringComparer.Ordinal);
    public IReadOnlyList<IPAddress> Own { get; set; } = [IPAddress.Parse("203.0.113.9")];

    /// <summary>"files" at an address, which answers the reverse lookup with <paramref name="reverse"/> ("container.network").</summary>
    public FakeResolver With(string host, string address, string? reverse = null) { _addresses[host] = address; if (reverse is not null) _names[address] = reverse; return this; }

    public Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IPAddress>>(IPAddress.TryParse(host, out var ip) ? [ip] : _addresses.TryGetValue(host, out var a) ? [IPAddress.Parse(a)] : []);
    public Task<string?> NameAsync(IPAddress address, CancellationToken ct) => Task.FromResult(_names.GetValueOrDefault(address.ToString()));

    /// <summary>"files" with a second name on another network, "blog" beside it, "panel" another name of the app itself.</summary>
    public static FakeResolver Usual() => new FakeResolver()
        .With("files", "192.0.2.2", "stack-files-1.front").With("files-alias", "198.51.100.2", "stack-files-1.back")
        .With("blog", "192.0.2.3", "blog.front").With("host.docker.internal", "192.0.2.1").With("panel", "203.0.113.9")
        .With("dock", "192.0.2.4", "dock.front").With("todo", "192.0.2.5", "todo.front");
}

/// <summary>Targets are compared by what they reach: the names and addresses of one container are one target (TEST-01).</summary>
public class TargetReachTests
{
    private static readonly DomainData Example = new(Guid.Parse("00000000-0000-7000-8000-0000000000f7"), "example.com", "single", true, "http", null, true);

    private static RouteData Route(string label, string host, int port = 9000, bool signIn = false) =>
        new(Guid.CreateVersion7(), Example.Id, label, "/", "proxy", 0, true, "inherit", host, port, false, false, false, null, false, null, null, null, null, "", signIn);

    private static async Task<TargetReach> Reach(params string[] hosts) => await new TargetReaches(FakeResolver.Usual()).ForAsync(hosts, default);

    [Theory]
    [InlineData("files", "files-alias", true)]            // another network, another address, the same container
    [InlineData("files", "192.0.2.2", true)]               // its address
    [InlineData("files-alias", "192.0.2.2", true)]
    [InlineData("files", "FILES.", true)]
    [InlineData("files", "blog", false)]
    [InlineData("files", "192.0.2.3", false)]
    [InlineData("files", "gone", true)]                   // cannot be resolved: it may be anything
    [InlineData("gone", "blog", true)]
    [InlineData("files", "host.docker.internal", true)]   // a published port may be any container
    public async Task Two_targets_on_one_port_may_be_the_same_when_they_reach_the_same_or_that_cannot_be_told(string a, string b, bool same)
    {
        var reach = await Reach(a, b);
        Assert.Equal(same, reach.MayBeSame(a, 9000, b, 9000));
        Assert.False(reach.MayBeSame(a, 9000, b, 9001));
    }

    [Theory]
    [InlineData("files-alias", true)] [InlineData("198.51.100.2", true)] [InlineData("gone", true)] [InlineData("blog", false)]
    public async Task A_route_that_reaches_a_protected_one_under_another_name_needs_the_owner(string upstream, bool hit)
    {
        var door = Route("files", "files", signIn: true);
        var live = new Snapshot([], [Example], [door]);
        var next = new Snapshot([], [Example], [door, Route("second", upstream)]);
        Assert.Equal(hit, GatedHosts.Touched(live, next, await Reach([.. GatedHosts.TargetHosts(live, next)])).Count > 0);
    }

    [Fact]
    public async Task A_custom_route_is_compared_by_what_it_dials()
    {
        var door = Route("files", "files", signIn: true);
        var custom = Route("second", "unused") with { Kind = "custom", UpstreamHost = null, UpstreamPort = null, CustomText = "reverse_proxy files-alias:9000", CustomAdapted = JsonNode.Parse("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"files-alias:9000"}]}]}]""") };
        var live = new Snapshot([], [Example], [door]);
        var next = new Snapshot([], [Example], [door, custom]);
        Assert.Single(GatedHosts.Touched(live, next, await Reach([.. GatedHosts.TargetHosts(live, next)])));
    }

    [Fact]
    public async Task An_ask_of_an_app_for_a_second_name_of_a_protected_target_is_refused()
    {
        var grant = new GrantRule(Guid.NewGuid(), true, "any", [Example.Id], [], true, 10, 10, GrantKinds.Installer);
        var world = new AppWorld([Example], [], [], 0, 0, 0, null, [new GatedRoute("files.example.com", null, "files:9000")], Reach: await Reach("files", "files-alias", "blog"));
        Assert.Equal("same_target_as_protected", AppRules.GatedWhy(grant, "second.example.com", false, world, "files-alias:9000"));
        Assert.Null(AppRules.GatedWhy(grant, "second.example.com", false, world, "blog:9000"));
        Assert.Equal("same_target_as_protected", AppRules.GatedWhy(grant, "second.example.com", false, world with { Reach = null }, "blog:9000"));   // nothing known: the same port may be anything
    }

    [Fact]
    public async Task A_route_to_another_name_of_the_app_has_the_same_closed_door_for_the_apps()
    {
        var reaches = new TargetReaches(FakeResolver.Usual());
        var routes = new[] { Route("panel", "panel", 8080), Route("blog", "blog", 8080), Route("own", "caddy-app", 8080) };
        var aliases = await reaches.AppAliasesAsync(routes.SelectMany(ConfigBuilder.Targets), "caddy-app:8080", default);
        Assert.Equal(["panel"], aliases);
        var built = ConfigBuilder.Build(new Snapshot([], [Example], routes), new ProxySettings(AppAliases: aliases));
        Assert.True(built.Ok, built.Error?.Code);
        var closed = JsonNode.Parse(built.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray()
            .Where(r => r!["match"]?[0]?["path"]?[0]?.ToString() == "/api/apps").Select(r => r!["match"]![0]!["host"]![0]!.ToString()).Order().ToArray();
        Assert.Equal(["own.example.com", "panel.example.com"], closed);
    }
}
