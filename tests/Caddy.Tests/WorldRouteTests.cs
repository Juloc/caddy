using System.Net;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Data;
using Caddy.Proxy;
using ShieldData = Caddy.Shield.Shield;

namespace Caddy.Tests;

/// <summary>
/// A route marked world (ARCHITECTURE.md, section 12): its whole host skips the country rule in both modes and for a gateway address, the block list still applies,
/// and without such a route the built document is what it was before (TEST-01).
/// </summary>
public class WorldRouteTests
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static readonly DomainData Domain = new(DomainId, "example.com", "single", true, "http", null, true);
    private const string Gateway = "192.0.2.1";
    private static int _n;

    private static RouteData Route(string label = "seo", bool world = true, bool home = false, bool enabled = true) =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n + 900:000000000000}"), DomainId, label, "/", "proxy", 0, enabled, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null, HomeOnly: home, World: world);

    private static ShieldData Sh(string mode, string[] countryRanges, string[]? listRanges = null) =>
        new(listRanges is { Length: > 0 } ? ["drop"] : [], mode, ["CN"], [], listRanges is { Length: > 0 } ? Caddy.Shield.Nets.Digest(listRanges) : null, Caddy.Shield.Nets.Digest(countryRanges))
        { ListRanges = listRanges ?? [], CountryRanges = countryRanges };

    private static ProxySettings Settings(ShieldData s, bool gateway = false) => new(Shield: s, Gateways: gateway ? [Gateway] : null);

    private static string Doc(ShieldData s, params RouteData[] routes) => ConfigBuilder.Build(new Snapshot([], [Domain], routes), Settings(s)).Value.Json;

    private static JsonArray Routes(ShieldData s, bool gateway, params RouteData[] routes)
    {
        var r = ConfigBuilder.Build(new Snapshot([], [Domain], routes), Settings(s, gateway));
        Assert.True(r.Ok, r.Error?.Code);
        return JsonNode.Parse(r.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
    }

    private static bool Matches(JsonNode set, IPAddress ip, string host)
    {
        foreach (var (key, value) in set.AsObject())
        {
            var ok = key switch
            {
                "client_ip" => value!["ranges"]!.AsArray().Any(r => IPNetwork.Parse(r!.GetValue<string>().Contains('/') ? r.GetValue<string>() : r.GetValue<string>() + "/32").Contains(ip)),
                "host" => value!.AsArray().Any(h => h!.GetValue<string>() == host),
                "not" => !value!.AsArray().Any(s => Matches(s!, ip, host)),
                _ => throw new InvalidOperationException(key),
            };
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>The marker of the first shield route one of whose matcher sets matches this request, or null.</summary>
    private static string? Refusal(JsonArray routes, string address, string host)
    {
        var ip = IPAddress.Parse(address);
        foreach (var r in routes)
        {
            var marker = r!["handle"]?[0]?["headers"]?["X-Caddy-Refused"]?[0]?.GetValue<string>();
            if (marker is null || r["match"] is not JsonArray sets) continue;
            if (sets.Any(s => Matches(s!, ip, host))) return marker;
        }
        return null;
    }

    private const string World = "seo.example.com", Other = "www.example.com";
    private static readonly string[] Cn = ["1.0.1.0/24"], Bad = ["198.51.100.0/24"];

    private static (ShieldData, string Refused) ModeData(string mode) => mode == "block" ? (Sh(mode, Cn, Bad), "1.0.1.9") : (Sh(mode, ["5.0.0.0/16"], Bad), "8.8.8.8");

    [Theory]
    [InlineData("block")] [InlineData("allow")]
    public void An_address_of_a_refused_country_reaches_the_world_host_and_is_refused_on_another(string mode)
    {
        var (s, refused) = ModeData(mode);
        var routes = Routes(s, false, Route(), Route("www", world: false));
        Assert.Null(Refusal(routes, refused, World));
        Assert.Equal("country", Refusal(routes, refused, Other));
        Assert.Equal("list", Refusal(routes, "198.51.100.7", World));      // the block list has no exception
        Assert.Equal("list", Refusal(routes, "198.51.100.7", Other));
        // the sets: the never set (and, in allow mode, the ranges), then the world host
        var country = routes.Single(r => r!["handle"]?[0]?["body"]?.GetValue<string>() == "Not available from your country.")!;
        var sets = country["match"]![0]!["not"]!.AsArray();
        Assert.Equal(2, sets.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"host":["seo.example.com"]}"""), sets[1]));
    }

    [Theory]
    [InlineData("block")] [InlineData("allow")]
    public void A_gateway_address_passes_to_the_world_host_and_is_refused_on_another(string mode)
    {
        var (s, _) = ModeData(mode);
        var routes = Routes(s, true, Route(), Route("www", world: false));
        Assert.Null(Refusal(routes, Gateway, World));
        Assert.Equal("country", Refusal(routes, Gateway, Other));
    }

    [Fact]
    public void Without_a_world_route_the_document_is_what_it_was_and_the_country_route_has_no_host_key()
    {
        foreach (var s in new[] { Sh("block", Cn), Sh("allow", ["5.0.0.0/16"]) })
        {
            var plain = Route(world: false);
            Assert.Equal(Doc(s, plain), Doc(s, plain with { World = false }));
            Assert.Equal(string.Join("\n", ConfigBuilder.ShieldRoutes(s, null, [Gateway]).Select(x => x.ToJsonString())), string.Join("\n", ConfigBuilder.ShieldRoutes(s, null, [Gateway], []).Select(x => x.ToJsonString())));
            var country = Routes(s, true, plain).Single(r => r!["handle"]?[0]?["body"]?.GetValue<string>() == "Not available from your country.")!;
            Assert.DoesNotContain("\"host\"", country.ToJsonString());
        }
    }

    [Fact]
    public void The_world_hosts_are_sorted_without_doubles_and_skip_home_only()
    {
        var hosts = ConfigBuilder.WorldHosts([(Route("b"), "b.example.com"), (Route("a"), "a.example.com"), (Route("a"), "a.example.com"), (Route("h", home: true), "h.example.com"), (Route("p", world: false), "p.example.com")]);
        Assert.Equal(["a.example.com", "b.example.com"], hosts);
    }

    [Fact]
    public void A_world_flag_on_a_home_only_route_is_refused_at_its_field()
    {
        var v = new Validator();
        ProxyValidator.CheckRoute(Route(home: true), Domain, v);
        Assert.Equal("route.world_home", v.Error?.Fields?.GetValueOrDefault("world"));
        var ok = new Validator();
        ProxyValidator.CheckRoute(Route(), Domain, ok);
        Assert.Null(ok.Error);
    }

    [Fact]
    public void The_plan_names_a_host_turned_world_and_an_unchanged_one_not()
    {
        var r = Route();
        var before = new Snapshot([], [Domain], [r with { World = false }]);
        var after = new Snapshot([], [Domain], [r]);
        Assert.Equal([World], Changes.Warnings(before, after).Where(w => w.Code == "route.world").Select(w => w.Subject));
        Assert.DoesNotContain(Changes.Warnings(after, after), w => w.Code == "route.world");
    }

    [Fact]
    public async Task The_form_saves_and_shows_the_switch()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        (string, string)[] Fields(bool world)
        {
            var f = new List<(string, string)> { ("hostMode", "sub"), ("label", "seo"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "up"), ("upstreamPort", "9000"), ("certSource", "inherit"), ("access", "open"), ("then", "save") };
            if (world) f.Add(("world", "1"));
            return [.. f];
        }
        Assert.Contains("name=\"world\"", (await kit.VisitAsync("/routes/new", admin)).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/routes/new", admin, Fields(true))).Response.StatusCode);
        var id = await kit.Data.ScalarAsync<Guid>("select id from routes", default);
        Assert.True(await kit.Data.ScalarAsync<bool>("select world from routes where id = $1", default, id));
        Assert.Contains("Reachable from every country", (await kit.VisitAsync($"/routes/{id}", admin)).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/routes/{id}", admin, Fields(false))).Response.StatusCode);
        Assert.False(await kit.Data.ScalarAsync<bool>("select world from routes where id = $1", default, id));
    }
}
