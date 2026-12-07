using System.Text.Json.Nodes;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The route of the home network only (ARCHITECTURE.md, section 13): the shape the pure builder gives it, and that every other route stays as it was (TEST-01).</summary>
public class HomeOnlyTests
{
    private static readonly DomainData Domain = new(Guid.Parse("00000000-0000-7000-8000-0000000000e1"), "example.com", "single", true, "http", null, true);
    private static int _n;

    private static RouteData Route(string label, bool home = false, bool prot = false, string prefix = "/") =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n + 900:000000000000}"), Domain.Id, label, prefix, "proxy", 0, true, "inherit", "todo", 8080, false, false, true, null, false, null, null, null, null, Protected: prot, HomeOnly: home);

    private static JsonArray Routes(ProxySettings? settings, params RouteData[] routes)
    {
        var r = ConfigBuilder.Build(new Snapshot([], [Domain], routes), settings ?? new ProxySettings());
        Assert.True(r.Ok, r.Error?.Code);
        return JsonNode.Parse(r.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
    }

    private static JsonObject? Refusal(JsonArray routes, string host) =>
        routes.Select(x => x!.AsObject()).FirstOrDefault(x => x["match"]?[0]?["host"]?[0]?.GetValue<string>() == host && x["match"]![0]!["not"] is not null);

    [Fact]
    public void A_home_route_is_refused_for_a_client_outside_the_home_ranges_before_the_route_itself()
    {
        var routes = Routes(null, Route("todo", home: true));
        var refusal = Refusal(routes, "todo.example.com")!;
        Assert.NotNull(refusal);
        Assert.Equal(403, (int)refusal["handle"]![0]!["status_code"]!);
        Assert.Equal("Only reachable from the home network.", (string)refusal["handle"]![0]!["body"]!);
        Assert.True((bool)refusal["terminal"]!);
        var ranges = refusal["match"]![0]!["not"]![0]!["client_ip"]!["ranges"]!.AsArray().Select(x => (string)x!).ToArray();
        Assert.Equal(["10.0.0.0/8", "127.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1/128", "fc00::/7"], ranges);
        // directly before the route of the same host
        var at = routes.ToList().IndexOf(refusal);
        Assert.Equal("reverse_proxy", (string)routes[at + 1]!["handle"]![0]!["handler"]!);
    }

    [Fact]
    public void The_owners_own_addresses_join_the_ranges_sorted_and_without_doubles()
    {
        var routes = Routes(new ProxySettings(HomeAddresses: ["203.0.113.7", "2001:db8:0:1::/64", "10.0.0.0/8"]), Route("todo", home: true));
        var ranges = Refusal(routes, "todo.example.com")!["match"]![0]!["not"]![0]!["client_ip"]!["ranges"]!.AsArray().Select(x => (string)x!).ToArray();
        Assert.Equal(ranges.Order(StringComparer.Ordinal), ranges);
        Assert.Equal(ranges.Distinct(), ranges);
        Assert.Contains("203.0.113.7", ranges);
        Assert.Contains("2001:db8:0:1::/64", ranges);
        Assert.Equal(8, ranges.Length);
    }

    [Fact]
    public void The_same_data_gives_the_same_bytes_whatever_the_order_of_the_addresses()
    {
        string Json(params string[] a) => ConfigBuilder.Build(new Snapshot([], [Domain], [Route("todo", home: true)]), new ProxySettings(HomeAddresses: a)).Value.Json;
        Assert.Equal(Json("203.0.113.7", "198.51.100.0/24"), Json("198.51.100.0/24", "203.0.113.7", "203.0.113.7"));
    }

    [Fact]
    public void A_route_that_is_not_home_only_gets_no_refusal_and_the_document_is_what_it_was()
    {
        var plain = Route("todo");
        var routes = Routes(new ProxySettings(HomeAddresses: ["203.0.113.7"]), plain);
        Assert.Null(Refusal(routes, "todo.example.com"));
        // the own addresses alone change nothing in the document when no route asks for the home network
        Assert.Equal(ConfigBuilder.Build(new Snapshot([], [Domain], [plain]), new ProxySettings()).Value.Json, ConfigBuilder.Build(new Snapshot([], [Domain], [plain]), new ProxySettings(HomeAddresses: ["203.0.113.7"])).Value.Json);
    }

    [Fact]
    public void The_refusal_stands_before_the_gate_of_a_protected_route_and_keeps_its_path()
    {
        var routes = Routes(new ProxySettings(AppUrl: "https://caddy.example.com"), Route("todo", home: true, prot: true, prefix: "/api"));
        var refusal = Refusal(routes, "todo.example.com")!;
        Assert.Equal("/api", (string)refusal["match"]![0]!["path"]![0]!);
        var list = routes.ToList();
        var gate = list.FindIndex(x => x!["match"]?[0]?["path"]?[0]?.GetValue<string>() == "/__gate/accept");
        Assert.True(gate >= 0 && gate < list.IndexOf(refusal) || gate < 0);   // the gate's doors are answered before; the route's own handlers (the gate check) come after the refusal
        var own = list[list.IndexOf(refusal) + 1]!;
        Assert.Contains("/api/gate/check", own["handle"]![0]!.ToJsonString());
    }

    [Fact]
    public void An_address_list_that_is_not_valid_is_refused()
    {
        Assert.False(ConfigBuilder.Build(new Snapshot([], [Domain], [Route("todo", home: true)]), new ProxySettings(HomeAddresses: ["not-an-address"])).Ok);
    }
}
