using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Caddy.Proxy;
using ShieldData = Caddy.Shield.Shield;

namespace Caddy.Tests;

/// <summary>
/// The gateway addresses of Docker networks (ARCHITECTURE.md, section 13): found in the text of the route files, never the home network, never exempt from the country rule (the exception of a webhook stays), and the document is what it was when none is known (TEST-01).
/// The sample text is made up (10.0.0.0/24, 172.16.5.0/24 and documentation addresses).
/// </summary>
public class GatewayTests
{
    // /proc/net/route: first octet in the lowest byte; 172.16.5.0 = 000510AC, mask /24 = 00FFFFFF, 172.16.5.1 = 010510AC, 10.0.0.0 = 0000000A, 10.0.0.1 = 0100000A
    private const string Route =
        "Iface\tDestination\tGateway \tFlags\tRefCnt\tUse\tMetric\tMask\t\tMTU\tWindow\tIRTT\n" +
        "eth0\t00000000\t010510AC\t0003\t0\t0\t0\t00000000\t0\t0\t0\n" +        // default via 172.16.5.1
        "eth0\t000510AC\t00000000\t0001\t0\t0\t0\t00FFFFFF\t0\t0\t0\n" +        // 172.16.5.0/24 on eth0
        "eth1\t0000000A\t00000000\t0001\t0\t0\t0\t00FFFFFF\t0\t0\t0\n" +        // 10.0.0.0/24 on eth1
        "eth2\t0000FEA9\t00000000\t0001\t0\t0\t1000\t0000FFFF\t0\t0\t0\n" +     // 169.254.0.0/16 (link-local: never a gateway)
        "eth3\t0A0010AC\t00000000\t0001\t0\t0\t0\t0000F0FF\t0\t0\t0\n" +        // 172.16.0.10 with a /12 mask (read as its network 172.16.0.0/12: 172.16.0.1)
        "eth4\t0000C0C6\t00000000\t0000\t0\t0\t0\t00FFFFFF\t0\t0\t0\n" +        // not up
        "eth5\t0000A8C0\t010000C0\t0003\t0\t0\t0\t00FFFFFF\t0\t0\t0\n";         // a route through a gateway, not a connected network

    private const string Route6 =
        "00000000000000000000000000000000 00 00000000000000000000000000000000 00 fd000000000000000000000000000001 00000400 00000001 00000000 00000003 eth0\n" +   // default via fd00::1
        "fd000000000000010000000000000000 40 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth1\n" +   // fd00:0:0:1::/64 on eth1
        "fe800000000000000000000000000000 40 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth1\n" +   // link-local
        "00000000000000000000000000000001 80 00000000000000000000000000000000 00 00000000000000000000000000000000 00000000 00000002 00000000 80200001 lo\n" +     // ::1
        "fd000000000000010000000000000001 80 00000000000000000000000000000000 00 00000000000000000000000000000000 00000000 00000001 00000000 80200001 eth1\n" +   // a host route
        "ff000000000000000000000000000000 08 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth1\n";    // multicast

    [Fact]
    public void The_gateways_of_the_networks_and_of_the_default_route_come_from_the_route_text_sorted_and_without_doubles()
    {
        Assert.Equal(["10.0.0.1", "172.16.0.1", "172.16.5.1"], GatewayRoutes.FromIpv4(Route));
        Assert.Empty(GatewayRoutes.FromIpv4(""));
        Assert.Empty(GatewayRoutes.FromIpv4(null));
        Assert.Empty(GatewayRoutes.FromIpv4("garbage\nin\tit 1 2 3 4 5 6 7 8\n"));
    }

    [Fact]
    public void A_loopback_a_link_local_network_and_a_route_that_is_down_are_no_gateways_and_a_network_without_room_for_a_host_has_none()
    {
        var lo = "lo\t0000007F\t00000000\t0001\t0\t0\t0\t000000FF\t0\t0\t0\n";
        var tiny = "eth0\t000510AC\t00000000\t0001\t0\t0\t0\tFFFFFFFF\t0\t0\t0\neth1\t000510AC\t00000000\t0001\t0\t0\t0\tFCFFFFFF\t0\t0\t0\n";   // /32 and /30 (a /30 has room: .1)
        Assert.Empty(GatewayRoutes.FromIpv4(lo));
        Assert.Equal(["172.16.5.1"], GatewayRoutes.FromIpv4(tiny));
        Assert.Empty(GatewayRoutes.FromIpv4("eth0\t000510AC\t00000000\t0001\t0\t0\t0\t00FF00FF\t0\t0\t0\n"));      // a mask that is no prefix
    }

    [Fact]
    public void The_ipv6_routes_give_the_first_address_of_a_connected_network_and_the_default_gateway_but_never_a_link_local_or_loopback_or_host_route()
    {
        Assert.Equal(["fd00:0:0:1::1", "fd00::1"], GatewayRoutes.FromIpv6(Route6));
        Assert.Empty(GatewayRoutes.FromIpv6(null));
        Assert.Empty(GatewayRoutes.FromIpv6("short line\n"));
    }

    [Fact]
    public void Both_files_together_and_the_owners_own_list_make_one_canonical_sorted_list_and_none_known_is_null()
    {
        var found = new DockerGateways(Route, Route6);
        Assert.Equal(["10.0.0.1", "172.16.0.1", "172.16.5.1", "fd00:0:0:1::1", "fd00::1"], found.Found);
        Assert.Equal(["10.0.0.1", "172.16.0.1", "172.16.5.1", "172.16.9.1", "fd00:0:0:1::1", "fd00::1"], found.With(["172.16.9.1", "10.0.0.1"]));
        Assert.Equal(["192.0.2.1"], new DockerGateways(null, null).With(["192.0.2.1"]));
        Assert.Null(new DockerGateways(null, null).With(null));
        Assert.Null(new DockerGateways(null, null).With([]));
        Assert.Empty(new DockerGateways("", "").Found);
    }

    [Fact]
    public void The_setting_takes_single_canonical_addresses_only_at_most_twenty()
    {
        string? Check(string json) => ProxySettingRules.All.Single(r => r.Key == ProxySettingRules.Gateways).Normalize(JsonDocument.Parse(json).RootElement);
        Assert.NotNull(Check("""["172.20.0.1","fd00::1"]"""));
        Assert.NotNull(Check("[]"));
        Assert.Null(Check("""["172.20.0.0/16"]"""));        // a network is not an address
        Assert.Null(Check("""["gateway.example.com"]"""));
        Assert.Null(Check("""["172.020.0.1"]"""));          // not in its canonical text
        Assert.Null(Check("""["172.20.0.1",""]"""));
        Assert.Null(Check(JsonSerializer.Serialize(Enumerable.Range(1, 21).Select(i => "172.20.0." + i))));
        Assert.Equal(["172.20.0.1"], ProxySettingRules.Read(new Dictionary<string, string> { [ProxySettingRules.Gateways] = """["172.20.0.1"]""" }).Gateways);
        Assert.Null(ProxySettingRules.Read(new Dictionary<string, string>()).Gateways);
    }

    // ---- the document ----

    private static readonly DomainData Domain = new(Guid.Parse("00000000-0000-7000-8000-0000000000f1"), "example.com", "single", true, "http", null, true);
    private static int _n;

    private static RouteData Route_(string label, bool home = false, string? abroad = null) =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n + 1100:000000000000}"), Domain.Id, label, "/", "proxy", 0, true, "inherit", "todo", 8080, false, false, true, null, false, null, null, null, null, HomeOnly: home, AbroadPath: abroad);

    private static ShieldData Sh(string mode) =>
        new([], mode, ["CN"], [], null, Caddy.Shield.Nets.Digest(["1.0.1.0/24"])) { CountryRanges = ["1.0.1.0/24"] };

    private static JsonArray Routes(ProxySettings settings, params RouteData[] routes)
    {
        var r = ConfigBuilder.Build(new Snapshot([], [Domain], routes), settings);
        Assert.True(r.Ok, r.Error?.Code);
        return JsonNode.Parse(r.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
    }

    private static string Doc(ProxySettings settings, params RouteData[] routes) => ConfigBuilder.Build(new Snapshot([], [Domain], routes), settings).Value.Json;

    /// <summary>What Caddy does with one matcher set: the matchers of a set are ANDed; "not" is true when none of its sets match.</summary>
    private static bool Matches(JsonNode set, IPAddress ip, string host, string path, string method)
    {
        foreach (var (key, value) in set.AsObject())
        {
            var ok = key switch
            {
                "client_ip" => value!["ranges"]!.AsArray().Any(r => IPNetwork.Parse(r!.GetValue<string>().Contains('/') ? r!.GetValue<string>() : r!.GetValue<string>() + (r!.GetValue<string>().Contains(':') ? "/128" : "/32")).Contains(ip)),
                "host" => value!.AsArray().Any(h => h!.GetValue<string>() == host),
                "path" => value!.AsArray().Any(p => string.Equals(p!.GetValue<string>(), path, StringComparison.OrdinalIgnoreCase)),
                "method" => value!.AsArray().Any(m => m!.GetValue<string>() == method),
                "not" => !value!.AsArray().Any(s => Matches(s!, ip, host, path, method)),
                _ => throw new InvalidOperationException(key),
            };
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>The matcher sets of a route are ORed. The first route of the document that refuses this request: its marker ("country", "home" for the home-network refusal) or null.</summary>
    private static string? Refusal(JsonArray routes, string address, string method = "GET", string path = "/", string host = "todo.example.com")
    {
        var ip = IPAddress.Parse(address);
        foreach (var r in routes)
        {
            if (r!["handle"]?[0]?["status_code"]?.GetValue<int>() != 403) continue;
            if (!r["match"]!.AsArray().Any(m => Matches(m!, ip, host, path, method))) continue;
            return r["handle"]![0]!["headers"]?["X-Caddy-Refused"]?[0]?.GetValue<string>() ?? "home";
        }
        return null;
    }

    private static readonly string[] Gw = ["172.16.5.1", "fd00::1"];

    [Fact]
    public void A_home_only_route_refuses_a_gateway_address_with_the_same_host_and_path_and_lets_a_container_and_the_home_network_in()
    {
        var routes = Routes(new ProxySettings(Gateways: Gw), Route_("todo", home: true));
        Assert.Equal("home", Refusal(routes, "172.16.5.1"));                // a gateway is in 172.16.0.0/12 and still refused
        Assert.Equal("home", Refusal(routes, "fd00::1"));
        Assert.Null(Refusal(routes, "172.16.5.7"));                          // a container on the same network
        Assert.Null(Refusal(routes, "192.168.1.20"));                        // the home network
        Assert.Null(Refusal(routes, "::1"));
        Assert.Equal("home", Refusal(routes, "203.0.113.9"));                // from outside: as before
        // the second set has the host of the first, and a gateway of another host is not refused here
        var refusal = routes.Single(x => x!["handle"]![0]!["status_code"]?.GetValue<int>() == 403)!;
        Assert.Equal(2, refusal["match"]!.AsArray().Count);
        Assert.Equal("todo.example.com", (string)refusal["match"]![1]!["host"]![0]!);
        Assert.Null(Refusal(routes, "172.16.5.1", host: "other.example.com"));
    }

    [Fact]
    public void A_gateway_address_is_refused_by_the_country_rule_in_both_modes_and_a_container_is_not()
    {
        foreach (var mode in new[] { "block", "allow" })
        {
            var routes = Routes(new ProxySettings(Shield: Sh(mode), Gateways: Gw), Route_("todo"));
            Assert.Equal("country", Refusal(routes, "172.16.5.1"));
            Assert.Equal("country", Refusal(routes, "fd00::1"));
            Assert.Null(Refusal(routes, "172.16.5.7"));                      // private addresses are in the never set
            Assert.Null(Refusal(routes, "192.168.1.20"));
        }
        Assert.Equal("country", Refusal(Routes(new ProxySettings(Shield: Sh("block")), Route_("todo")), "1.0.1.9"));   // the country itself, as before
    }

    [Fact]
    public void The_exception_of_a_webhook_holds_for_a_gateway_address_too_and_only_for_the_post_to_that_path()
    {
        const string hook = "/api/hooks/deploy";
        foreach (var mode in new[] { "block", "allow" })
        {
            var routes = Routes(new ProxySettings(Shield: Sh(mode), Gateways: Gw), Route_("todo", abroad: hook));
            Assert.Null(Refusal(routes, "172.16.5.1", "POST", hook));
            Assert.Equal("country", Refusal(routes, "172.16.5.1", "GET", hook));
            Assert.Equal("country", Refusal(routes, "172.16.5.1", "POST", "/api/hooks/other"));
            Assert.Equal("country", Refusal(routes, "172.16.5.1", "POST", hook, "other.example.com"));
        }
    }

    [Fact]
    public void With_no_gateway_known_the_document_is_what_it_was()
    {
        var home = Route_("todo", home: true); var hook = Route_("ci", abroad: "/api/hooks/deploy");
        foreach (var shield in new ShieldData?[] { null, Sh("block"), Sh("allow") })
        {
            var baseline = Doc(new ProxySettings(Shield: shield), home, hook);
            Assert.Equal(baseline, Doc(new ProxySettings(Shield: shield, Gateways: null), home, hook));
            Assert.Equal(baseline, Doc(new ProxySettings(Shield: shield, Gateways: []), home, hook));
            Assert.NotEqual(baseline, Doc(new ProxySettings(Shield: shield, Gateways: Gw), home, hook));
        }
        // and without a home-only route or a country rule the gateways change nothing
        var plain = Route_("plain");
        Assert.Equal(Doc(new ProxySettings(), plain), Doc(new ProxySettings(Gateways: Gw), plain));
    }

    [Fact]
    public void A_gateway_that_is_no_address_is_refused_by_the_build_and_the_same_data_gives_the_same_bytes()
    {
        Assert.False(ConfigBuilder.Build(new Snapshot([], [Domain], [Route_("todo", home: true)]), new ProxySettings(Gateways: ["{env.X}"])).Ok);
        var home = Route_("todo", home: true);
        Assert.Equal(Doc(new ProxySettings(Shield: Sh("block"), Gateways: Gw), home), Doc(new ProxySettings(Shield: Sh("block"), Gateways: Gw), home));
    }

    // ---- a gateway address is never a home exception ----

    [Fact]
    public void An_entry_that_is_a_gateway_address_is_found_as_a_single_address_or_as_its_host_network_and_a_range_is_not()
    {
        Assert.True(GatewayEntries.IsGateway("172.16.5.1", Gw));
        Assert.True(GatewayEntries.IsGateway("172.16.5.1/32", Gw));
        Assert.True(GatewayEntries.IsGateway("fd00::1", Gw));
        Assert.True(GatewayEntries.IsGateway("fd00::1/128", Gw));
        Assert.True(GatewayEntries.IsGateway(" 172.16.5.1 ", Gw));
        Assert.False(GatewayEntries.IsGateway("172.16.5.0/24", Gw));       // a range that contains it stays
        Assert.False(GatewayEntries.IsGateway("172.16.0.0/12", Gw));
        Assert.False(GatewayEntries.IsGateway("fd00::/64", Gw));
        Assert.False(GatewayEntries.IsGateway("172.16.5.7", Gw));
        Assert.False(GatewayEntries.IsGateway("172.16.5.1/31", Gw));
        Assert.False(GatewayEntries.IsGateway("172.16.5.1", null));
        Assert.False(GatewayEntries.IsGateway("172.16.5.1", []));
        Assert.False(GatewayEntries.IsGateway("nope", Gw));
        Assert.Equal(["192.0.2.0/24", "172.16.5.0/24"], GatewayEntries.Without(["172.16.5.1", "192.0.2.0/24", "172.16.5.1/32", "fd00::1/128", "172.16.5.0/24"], Gw));
    }

    [Fact]
    public void Home_addresses_and_never_block_entries_that_are_gateways_are_left_out_of_the_document_and_a_range_around_one_stays()
    {
        var route = Route_("todo", home: true);
        Assert.Equal(Doc(new ProxySettings(HomeAddresses: ["192.0.2.0/24"], Gateways: Gw), route),
            Doc(new ProxySettings(HomeAddresses: ["172.16.5.1", "172.16.5.1/32", "192.0.2.0/24", "fd00::1/128"], Gateways: Gw), route));
        Assert.NotEqual(Doc(new ProxySettings(HomeAddresses: ["192.0.2.0/24"], Gateways: Gw), route), Doc(new ProxySettings(HomeAddresses: ["192.0.2.0/24", "172.16.5.0/24"], Gateways: Gw), route));   // a range stays
        // without the gateway known the entry is an ordinary one
        Assert.NotEqual(Doc(new ProxySettings(HomeAddresses: ["192.0.2.0/24"]), route), Doc(new ProxySettings(HomeAddresses: ["172.16.5.1", "192.0.2.0/24"]), route));
        var shield = Sh("block"); var plain = shield with { Never = ["192.0.2.9"] };
        var withGateways = shield with { Never = ["172.16.5.1", "192.0.2.9", "fd00::1/128"] };
        var hook = Route_("ci");
        Assert.Equal(Doc(new ProxySettings(Shield: plain, Gateways: Gw), hook), Doc(new ProxySettings(Shield: withGateways, Gateways: Gw), hook));
        Assert.NotEqual(Doc(new ProxySettings(Shield: plain), hook), Doc(new ProxySettings(Shield: withGateways), hook));
    }

    [Fact]
    public void A_range_that_contains_a_gateway_never_lets_it_in_as_home_only_or_past_the_country_rule()
    {
        // home only: the owner's range around the gateway is a home exception, the gateway is refused all the same (the second matcher set)
        var home = Routes(new ProxySettings(HomeAddresses: ["172.16.5.0/24"], Gateways: Gw), Route_("todo", home: true));
        Assert.Equal("home", Refusal(home, "172.16.5.1"));
        Assert.Null(Refusal(home, "172.16.5.7"));
        Assert.Equal("home", Refusal(home, "fd00::1"));
        // the country rule: a never-block range around the gateway does not exempt it, in both modes
        foreach (var mode in new[] { "block", "allow" })
        {
            var shield = Sh(mode) with { Never = ["172.16.5.0/24", "172.16.0.0/12", "fd00::/48"] };
            var routes = Routes(new ProxySettings(Shield: shield, Gateways: Gw), Route_("todo"));
            Assert.Equal("country", Refusal(routes, "172.16.5.1"));
            Assert.Equal("country", Refusal(routes, "fd00::1"));
            Assert.Null(Refusal(routes, "172.16.5.7"));
        }
    }
}
