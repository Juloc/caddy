using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Proxy;
using Caddy.Shield;
using ShieldData = Caddy.Shield.Shield;

namespace Caddy.Tests;

/// <summary>The pure part of the lists and countries (TEST-01, ARCHITECTURE.md section 12): networks as numbers, the three parsers, the country table, the continents, and the routes the builder writes.</summary>
public class ShieldTests
{
    private static IPAddress Ip(string s) => IPAddress.Parse(s);
    private static IpRange Net(string s) => Nets.ParseNetwork(s)!.Value;

    // ---------- networks

    [Theory]
    [InlineData("203.0.113.0/24", true)]
    [InlineData("203.0.113.7", true)]
    [InlineData("203.0.113.7/32", true)]
    [InlineData("2001:db8::/32", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("0.0.0.0/8", true)]                 // the widest an IPv4 network may be
    [InlineData("0.0.0.0/7", false)]
    [InlineData("0.0.0.0/0", false)]                // never the whole internet
    [InlineData("::/0", false)]
    [InlineData("2001::/15", false)]
    [InlineData("203.0.113.1/24", false)]           // host bits set
    [InlineData("203.0.113.0/33", false)]
    [InlineData("203.0.113.0/024", false)]
    [InlineData("203.0.113.0/-1", false)]
    [InlineData("203.0.113.0/", false)]
    [InlineData("203.000.113.0/24", false)]         // not canonical (leading zeros are octal elsewhere)
    [InlineData("203.0.113.0/24 ", false)]
    [InlineData("fe80::1%eth0", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void A_network_is_taken_only_in_its_strict_form(string text, bool ok) => Assert.Equal(ok, Nets.ParseNetwork(text) is not null);

    [Fact]
    public void A_range_is_the_fewest_cidrs()
    {
        Assert.Equal(["10.0.0.0/24"], Nets.ToCidrs(Net("10.0.0.0/24")));
        Assert.Equal(["10.0.0.1/32", "10.0.0.2/31", "10.0.0.4/30", "10.0.0.8/32"], Nets.ToCidrs(new IpRange(false, Nets.Number(Ip("10.0.0.1")), Nets.Number(Ip("10.0.0.8")))));
        Assert.Equal(["0.0.0.0/0"], Nets.ToCidrs(new IpRange(false, 0, uint.MaxValue)));
        Assert.Equal(["::/0"], Nets.ToCidrs(new IpRange(true, 0, UInt128.MaxValue)));
        Assert.Equal(["255.255.255.255/32"], Nets.ToCidrs(new IpRange(false, uint.MaxValue, uint.MaxValue)));
        Assert.Equal(["2001:db8::/32"], Nets.ToCidrs(Net("2001:db8::/32")));
    }

    [Fact]
    public void Adjacent_and_overlapping_networks_become_one_and_each_family_stays_apart()
    {
        var cidrs = Nets.Aggregate([Net("10.0.0.0/25"), Net("10.0.0.128/25"), Net("10.0.1.0/24"), Net("10.0.1.64/26"), Net("2001:db8::/33"), Net("2001:db8:8000::/33")]);
        Assert.Equal(["10.0.0.0/23", "2001:db8::/32"], cidrs);
        // a gap is not closed
        Assert.Equal(["10.0.0.0/24", "10.0.2.0/24"], Nets.Aggregate([Net("10.0.2.0/24"), Net("10.0.0.0/24")]));
        // the end of the address space does not wrap
        Assert.Equal(["255.255.255.254/31"], Nets.Aggregate([new IpRange(false, 0xFFFFFFFE, 0xFFFFFFFF)]));
    }

    [Fact]
    public void An_address_is_found_in_merged_ranges_and_a_range_that_touches_them()
    {
        var merged = Nets.Merge([Net("10.0.0.0/24"), Net("198.51.100.0/24"), Net("2001:db8::/32")]);
        Assert.True(Nets.Contains(merged, Ip("10.0.0.255"))); Assert.False(Nets.Contains(merged, Ip("10.0.1.0"))); Assert.False(Nets.Contains(merged, Ip("9.255.255.255")));
        Assert.True(Nets.Contains(merged, Ip("2001:db8:ffff::1"))); Assert.False(Nets.Contains(merged, Ip("2001:db9::")));
        Assert.True(Nets.Contains(merged, Ip("::ffff:198.51.100.7")));                  // a mapped address is the IPv4 one
        Assert.True(Nets.Intersects(merged, Net("10.0.0.0/16"))); Assert.False(Nets.Intersects(merged, Net("10.1.0.0/16")));
        Assert.False(Nets.Contains([], Ip("10.0.0.1")));
    }

    // ---------- the parsers

    [Fact]
    public void Spamhaus_drop_is_read_line_by_line_and_a_bad_line_costs_only_itself()
    {
        var text = string.Join('\n',
            """{"cidr":"1.10.16.0/20","sblid":"SBL256894","rir":"apnic"}""",
            """{"cidr":"2001:678:254::/48","sblid":"SBL1"}""",
            "not json at all",
            """{"cidr":"1.2.3.4/0","sblid":"SBL2"}""",              // too wide
            """{"cidr":"1.2.3.4/24","sblid":"SBL3"}""",             // host bits
            """{"sblid":"SBL4"}""",                                // no network
            """{"cidr":5}""",
            "[1,2]",
            "",
            """{"type":"metadata","timestamp":1,"copyright":"(c) 2026 The Spamhaus Project SLU"}""");
        var p = ListParsers.Drop(text);
        Assert.Equal(2, p.Accepted); Assert.Equal(6, p.Skipped); Assert.False(p.TooMany);
        Assert.Equal("(c) 2026 The Spamhaus Project SLU", p.Note);
        Assert.Equal(["1.10.16.0/20", "2001:678:254::/48"], Nets.Aggregate(p.Ranges));
    }

    [Fact]
    public void A_netset_has_comments_and_single_addresses_and_skips_what_is_not_a_network()
    {
        var p = ListParsers.Netset("# firehol_level1\n# more\n\n0.0.0.0/8\n1.10.16.0/20\n203.0.113.9\n;comment\nhello\n10.0.0.1/8\n300.1.1.1\n");
        Assert.Equal(3, p.Accepted); Assert.Equal(3, p.Skipped);
        Assert.Equal(["0.0.0.0/8", "1.10.16.0/20", "203.0.113.9/32"], Nets.Aggregate(p.Ranges));
        Assert.Null(p.Note);
    }

    [Fact]
    public void A_list_with_too_many_networks_is_an_error_not_a_cut_off_list_and_a_long_line_is_skipped()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < ListParsers.MaxNetworks + 5; i++) sb.Append("10.").Append((i >> 16) & 255).Append('.').Append((i >> 8) & 255).Append('.').Append(i & 255).Append("\n");
        var p = ListParsers.Netset(sb.ToString());
        Assert.True(p.TooMany); Assert.Equal(ListParsers.MaxNetworks, p.Accepted);
        var long1 = ListParsers.Netset(new string('1', 2000) + "\n203.0.113.0/24");
        Assert.Equal(1, long1.Accepted); Assert.Equal(1, long1.Skipped);
        var long2 = ListParsers.Drop("{\"cidr\":\"" + new string('1', 2000) + "\"}\n");
        Assert.Equal(0, long2.Accepted); Assert.Equal(1, long2.Skipped);
    }

    // ---------- the country table

    private static CountryTable Table(string text, int max = 2_000_000) => CountryTable.Parse(new StringReader(text), max);

    private const string Sample = """
        0.0.0.0,0.255.255.255,ZZ
        1.0.0.0,1.0.0.255,AU
        1.0.1.0,1.0.3.255,CN
        1.0.4.0,1.0.7.255,CN
        8.8.8.0,8.8.8.255,US
        ::,ffff:ffff:ffff:ffff:ffff:ffff:0:0,ZZ
        2001:db8::,2001:db8:ffff:ffff:ffff:ffff:ffff:ffff,DE
        2a00::,2a00:ffff:ffff:ffff:ffff:ffff:ffff:ffff,FR
        """;

    [Fact]
    public void A_country_is_found_for_ipv4_and_ipv6_with_the_edges_and_the_gaps_right()
    {
        var t = Table(Sample);
        Assert.Equal(6, t.Rows); Assert.Equal(0, t.Skipped); Assert.Equal(2, t.Unknown);
        Assert.Equal("AU", t.Lookup(Ip("1.0.0.0"))); Assert.Equal("AU", t.Lookup(Ip("1.0.0.255")));
        Assert.Equal("CN", t.Lookup(Ip("1.0.1.0"))); Assert.Equal("CN", t.Lookup(Ip("1.0.7.255")));
        Assert.Null(t.Lookup(Ip("1.0.8.0")));                       // after the last row of the block
        Assert.Null(t.Lookup(Ip("0.0.0.1")));                       // ZZ is no country
        Assert.Null(t.Lookup(Ip("0.255.255.255")));
        Assert.Equal("US", t.Lookup(Ip("8.8.8.8")));
        Assert.Null(t.Lookup(Ip("8.8.9.0"))); Assert.Null(t.Lookup(Ip("255.255.255.255")));
        Assert.Equal("DE", t.Lookup(Ip("2001:db8::1"))); Assert.Equal("DE", t.Lookup(Ip("2001:db8:ffff:ffff:ffff:ffff:ffff:ffff")));
        Assert.Null(t.Lookup(Ip("2001:db9::"))); Assert.Null(t.Lookup(Ip("::1")));
        Assert.Equal("FR", t.Lookup(Ip("2a00:1::5")));
        Assert.Equal("US", t.Lookup(Ip("::ffff:8.8.8.8")));         // a mapped address is looked up as IPv4
        Assert.Equal(["AU", "CN", "DE", "FR", "US"], t.Codes);
    }

    [Fact]
    public void Malformed_and_overlapping_rows_are_skipped_and_counted_and_never_break_a_lookup()
    {
        var t = Table("1.0.0.0,1.0.0.255,AU\nbad line\n1.0.1.0,1.0.0.9,CN\n1.0.2.0,1.0.2.255,cn\n1.0.3.0,1.0.3.255,CNN\n1.0.4.0,2001:db8::,CN\n1.0.0.128,1.0.1.255,US\n1.0.5.0,1.0.5.255,DE,extra\n1.0.6.0,1.0.6.255,DE\n,,\n" + new string('x', 300) + "\n");
        Assert.Equal(2, t.Rows);                                      // AU and the last DE; the overlapping US row is skipped
        Assert.Equal(9, t.Skipped);
        Assert.Equal("AU", t.Lookup(Ip("1.0.0.200"))); Assert.Equal("DE", t.Lookup(Ip("1.0.6.1"))); Assert.Null(t.Lookup(Ip("1.0.2.1")));
        Assert.True(CountryTable.Empty.IsEmpty); Assert.Null(CountryTable.Empty.Lookup(Ip("8.8.8.8")));
    }

    [Fact]
    public void A_row_wider_than_the_lists_allow_is_skipped_and_hides_no_real_row()
    {
        var t = Table("0.0.0.0,255.255.255.255,AU\n::,ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff,FR\n1.0.0.0,1.0.0.255,CN\n8.0.0.0,8.255.255.255,US\n2a00::,2a00:ffff:ffff:ffff:ffff:ffff:ffff:ffff,DE\n");
        Assert.Equal("CN", t.Lookup(Ip("1.0.0.7"))); Assert.Equal("US", t.Lookup(Ip("8.1.2.3"))); Assert.Equal("DE", t.Lookup(Ip("2a00::1")));   // a /8 and a /16 are the widest
        Assert.Null(t.Lookup(Ip("200.1.1.1"))); Assert.Null(t.Lookup(Ip("2001::1")));
        Assert.Equal(2, t.Skipped); Assert.Equal(3, t.Rows);
    }

    [Fact]
    public void More_lines_than_allowed_is_an_error_and_a_table_does_not_need_sorted_input()
    {
        Assert.Throws<CountryTable.TooManyRows>(() => Table("1.0.0.0,1.0.0.255,AU\n1.0.1.0,1.0.1.255,AU\n1.0.2.0,1.0.2.255,AU\n", 2));
        var t = Table("9.0.0.0,9.0.0.255,US\n1.0.0.0,1.0.0.255,AU\n");
        Assert.Equal("AU", t.Lookup(Ip("1.0.0.1"))); Assert.Equal("US", t.Lookup(Ip("9.0.0.1")));
    }

    [Fact]
    public void The_cidrs_of_countries_join_adjacent_rows_and_cover_exactly_the_chosen_ones()
    {
        var t = Table(Sample);
        Assert.Equal(["1.0.1.0/24", "1.0.2.0/23", "1.0.4.0/22"], Nets.Aggregate(t.RangesOf(new HashSet<string> { "CN" })).Take(3));   // 1.0.1.0-1.0.7.255 in three networks
        var both = Nets.Aggregate(t.RangesOf(new HashSet<string> { "AU", "CN" }));
        Assert.Equal(["1.0.0.0/21"], both);                              // AU and CN touch: one /21
        Assert.Equal(["2001:db8::/32"], Nets.Aggregate(t.RangesOf(new HashSet<string> { "DE" })));
        Assert.Empty(t.RangesOf(new HashSet<string> { "BR" }));
    }

    // ---------- continents

    [Fact]
    public void Every_country_has_one_continent_and_the_table_is_what_the_data_uses()
    {
        Assert.Equal(250, Continents.AllCountries.Count);                // the 250 codes of the DB-IP file of 2026-11 (without ZZ)
        Assert.All(Continents.AllCountries, c => { Assert.Equal(2, c.Length); Assert.True(Continents.IsContinent(Continents.Of(c))); });
        Assert.Equal("EU", Continents.Of("DE")); Assert.Equal("EU", Continents.Of("RU")); Assert.Equal("AS", Continents.Of("TR")); Assert.Equal("AS", Continents.Of("CN"));
        Assert.Equal("NA", Continents.Of("US")); Assert.Equal("SA", Continents.Of("BR")); Assert.Equal("AF", Continents.Of("NA")); Assert.Equal("OC", Continents.Of("AS")); Assert.Equal("AN", Continents.Of("AQ"));
        Assert.Null(Continents.Of("ZZ")); Assert.Null(Continents.Of(null)); Assert.Null(Continents.Of("de"));
        Assert.False(Continents.IsContinent("XX")); Assert.True(Continents.IsCountry("XK")); Assert.False(Continents.IsCountry("ZZ"));
    }

    [Fact]
    public void A_choice_of_countries_and_continents_is_expanded_sorted_and_without_doubles()
    {
        var oceania = Continents.Expand([], ["OC"]);
        Assert.Contains("AU", oceania); Assert.Contains("NZ", oceania); Assert.DoesNotContain("DE", oceania);
        var mixed = Continents.Expand(["DE", "AU", "XX", "de"], ["OC", "QQ"]);
        Assert.Equal(1, mixed.Count(c => c == "AU")); Assert.Contains("DE", mixed); Assert.DoesNotContain("XX", mixed);
        Assert.Equal(mixed.Order(StringComparer.Ordinal), mixed);
        Assert.Empty(Continents.Expand([], []));
    }

    // ---------- the routes the builder writes

    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static Snapshot Snap() => new([], [new DomainData(DomainId, "example.com", "single", true, "http", null, true)],
        [new RouteData(Guid.Parse("00000000-0000-7000-8000-000000000001"), DomainId, "app", "/", "proxy", 0, true, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null)]);

    private static ShieldData Sh(string[]? lists = null, string mode = "off", string[]? codes = null, string[]? never = null, string[]? listRanges = null, string[]? countryRanges = null) =>
        new(lists ?? [], mode, codes ?? [], never ?? [], listRanges is { Length: > 0 } ? Nets.Digest(listRanges) : null, countryRanges is { Length: > 0 } ? Nets.Digest(countryRanges) : null)
        { ListRanges = listRanges ?? [], CountryRanges = countryRanges ?? [] };

    private static JsonArray Routes(ShieldData? s) =>
        JsonNode.Parse(ConfigBuilder.Build(Snap(), new ProxySettings(Shield: s)).Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();

    private static int IndexOfHost(JsonArray routes, string host) => routes.ToList().FindIndex(r => r!["match"]?[0]?["host"]?[0]?.GetValue<string>() == host);
    private static int IndexOfShield(JsonArray routes) => routes.ToList().FindIndex(r => r!["match"]?[0]?["client_ip"] is not null || r!["match"]?[0]?["not"] is not null && r["match"]![0]!["host"] is null);

    /// <summary>What Caddy does with the matcher of one route, for an address: the matchers of a set are ANDed; "not" is true when none of its sets match; client_ip is "in one of the ranges".</summary>
    private static bool Matches(JsonNode set, IPAddress ip)
    {
        foreach (var (key, value) in set.AsObject())
        {
            var ok = key switch
            {
                "client_ip" => value!["ranges"]!.AsArray().Any(r => IPNetwork.Parse(r!.GetValue<string>()).Contains(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)),   // as Caddy reads a range: any CIDR
                "not" => !value!.AsArray().Any(s => Matches(s!, ip)),
                _ => throw new InvalidOperationException(key),
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool Refused(JsonArray routes, string address)
    {
        var ip = Ip(address);
        foreach (var r in routes)
        {
            var match = r!["match"]?[0];
            if (match is null || match["host"] is not null) continue;
            if (match["client_ip"] is null && match["not"] is null) continue;
            if (Matches(match, ip)) return (int)r["handle"]![0]!["status_code"]! == 403;
        }
        return false;
    }

    [Fact]
    public void Nothing_is_added_when_nothing_is_on()
    {
        var plain = ConfigBuilder.Build(Snap(), new ProxySettings()).Value.Json;
        Assert.Equal(plain, ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh())).Value.Json);
        Assert.Equal(plain, ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(lists: ["drop"]))).Value.Json);                  // chosen, but no data yet
        Assert.Equal(plain, ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "block", codes: ["CN"]))).Value.Json);      // block mode without data blocks nobody
    }

    private static int Proxies(JsonNode? n, ref int without)
    {
        var count = 0;
        switch (n)
        {
            case JsonArray a: foreach (var x in a) count += Proxies(x, ref without); break;
            case JsonObject o:
                if ((string?)o["handler"] == "reverse_proxy")
                {
                    count++;
                    if (!(o["headers"]?["response"]?["delete"]?.AsArray().Any(x => (string?)x == "X-Caddy-Refused") ?? false)) without++;
                }
                foreach (var kv in o) count += Proxies(kv.Value, ref without);
                break;
        }
        return count;
    }

    [Fact]
    public void Every_reverse_proxy_deletes_the_marker_from_what_its_upstream_answers_so_only_the_proxys_own_refusals_carry_it()
    {
        var without = 0;
        var doc = JsonNode.Parse(ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(lists: ["drop"], listRanges: ["198.51.100.0/24"]))).Value.Json)!;
        Assert.True(Proxies(doc, ref without) >= 1); Assert.Equal(0, without);
        // a custom route's handlers, at any depth, and a handler that already has response headers of its own
        var custom = JsonNode.Parse("""[{"handle":[{"handler":"subroute","routes":[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"up:1"}],"headers":{"response":{"delete":["X-Other"]}}}]}]}]}]""")!;
        ConfigBuilder.StripMarker(custom); ConfigBuilder.StripMarker(custom);              // twice: no double entry
        without = 0; Assert.Equal(1, Proxies(custom, ref without)); Assert.Equal(0, without);
        Assert.Equal(["X-Other", "X-Caddy-Refused"], custom[0]!["handle"]![0]!["routes"]![0]!["handle"]![0]!["headers"]!["response"]!["delete"]!.AsArray().Select(x => (string)x!));
    }

    [Fact]
    public void The_list_route_comes_before_the_owners_routes_and_after_the_closed_doors_and_answers_403()
    {
        var routes = Routes(Sh(lists: ["drop"], listRanges: ["198.51.100.0/24", "2001:db8::/32"]));
        var shield = IndexOfShield(routes);
        Assert.True(shield > 0);
        // behind the guard, the header clean-up and the gate's door that is closed from outside (the first three), and the host routes of the owner come after it
        Assert.True(shield >= 3); Assert.True(shield < IndexOfHost(routes, "app.example.com"));
        var route = routes[shield]!;
        Assert.True((bool)route["terminal"]!);
        Assert.Equal(403, (int)route["handle"]![0]!["status_code"]!);
        Assert.Equal("Blocked by a block list.", (string)route["handle"]![0]!["body"]!);
        Assert.Equal("list", (string)route["handle"]![0]!["headers"]!["X-Caddy-Refused"]![0]!);          // the marker the access log keeps and the statistics count
        var match = route["match"]![0]!;
        Assert.Equal(["198.51.100.0/24", "2001:db8::/32"], match["client_ip"]!["ranges"]!.AsArray().Select(x => (string)x!));
        var never = match["not"]![0]!["client_ip"]!["ranges"]!.AsArray().Select(x => (string)x!).ToList();
        Assert.Contains("10.0.0.0/8", never); Assert.Contains("192.168.0.0/16", never); Assert.Contains("127.0.0.0/8", never); Assert.Contains("::1/128", never); Assert.Contains("172.16.0.0/12", never);
    }

    [Fact]
    public void A_listed_address_is_refused_a_free_one_passes_and_the_never_set_wins_even_inside_a_listed_network()
    {
        // the whole /16 is listed; the owner's address and a front proxy lie inside it, and so does the private network of the app
        var routes = Routes(Sh(lists: ["firehol"], never: ["198.51.100.77/32", "198.51.0.1/32"], listRanges: ["198.51.0.0/16", "10.0.0.0/8", "192.168.0.0/16"]));
        Assert.True(Refused(routes, "198.51.100.9"));
        Assert.False(Refused(routes, "198.51.100.77"));      // the owner's address
        Assert.False(Refused(routes, "198.51.0.1"));         // a front proxy
        Assert.False(Refused(routes, "203.0.113.9"));        // not listed
        Assert.False(Refused(routes, "10.1.2.3"));           // listed (FireHOL carries the bogons) but private: never
        Assert.False(Refused(routes, "192.168.1.1")); Assert.False(Refused(routes, "127.0.0.1")); Assert.False(Refused(routes, "::1"));
    }

    [Fact]
    public void Block_mode_refuses_the_chosen_countries_and_allow_mode_refuses_everybody_else_but_the_never_set()
    {
        var cn = new[] { "1.0.1.0/24", "2a00::/16" };
        var block = Routes(Sh(mode: "block", codes: ["CN"], never: ["1.0.1.5/32"], countryRanges: cn));
        Assert.True(Refused(block, "1.0.1.9")); Assert.True(Refused(block, "2a00::1")); Assert.False(Refused(block, "1.0.1.5")); Assert.False(Refused(block, "8.8.8.8"));
        Assert.Equal("Not available from your country.", (string)block[IndexOfShield(block)]!["handle"]![0]!["body"]!);
        Assert.Equal("country", (string)block[IndexOfShield(block)]!["handle"]![0]!["headers"]!["X-Caddy-Refused"]![0]!);

        var allow = Routes(Sh(mode: "allow", codes: ["DE"], never: ["203.0.113.5/32"], countryRanges: ["5.0.0.0/16", "2001:db8::/32"]));
        Assert.False(Refused(allow, "5.0.1.1")); Assert.False(Refused(allow, "2001:db8::7"));     // the allowed country
        Assert.True(Refused(allow, "8.8.8.8")); Assert.True(Refused(allow, "2a00::1"));          // everybody else, also an address the table does not know
        Assert.False(Refused(allow, "203.0.113.5"));                                              // the owner
        Assert.False(Refused(allow, "10.0.0.7")); Assert.False(Refused(allow, "127.0.0.1"));     // the app's own network
        Assert.Equal(1, allow.Count(r => r!["match"]?[0]?["not"] is not null && r["match"]![0]!["host"] is null && r["match"]![0]!["client_ip"] is null));
    }

    [Fact]
    public void Lists_and_countries_are_two_routes_in_that_order()
    {
        var routes = Routes(Sh(lists: ["drop"], mode: "block", codes: ["CN"], listRanges: ["198.51.100.0/24"], countryRanges: ["1.0.1.0/24"]));
        var i = IndexOfShield(routes);
        Assert.Equal("Blocked by a block list.", (string)routes[i]!["handle"]![0]!["body"]!);
        Assert.Equal("Not available from your country.", (string)routes[i + 1]!["handle"]![0]!["body"]!);
        Assert.Equal(["list", "country"], new[] { routes[i], routes[i + 1] }.Select(r => (string)r!["handle"]![0]!["headers"]!["X-Caddy-Refused"]![0]!));
        // an answer of the owner's own routes carries no marker
        Assert.Null(routes.Select(r => r?["handle"]?[0]?["headers"]?["X-Caddy-Refused"]).Skip(i + 2).FirstOrDefault(x => x is not null));
        Assert.True(Refused(routes, "198.51.100.1")); Assert.True(Refused(routes, "1.0.1.1")); Assert.False(Refused(routes, "9.9.9.9"));
    }

    [Fact]
    public void An_allow_rule_without_country_data_is_refused_so_it_can_never_lock_everybody_out()
    {
        var r = ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "allow", codes: ["DE"])));
        Assert.False(r.Ok); Assert.Equal("shield.no_data", r.Error!.Code);
        Assert.True(ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "allow"))).Ok);   // no countries chosen: the rule is off
    }

    [Fact]
    public void A_selection_over_the_bound_and_values_that_are_not_valid_are_refused()
    {
        var many = Enumerable.Range(0, ShieldData.MaxCountryRanges + 1).Select(i => $"{(i >> 16) + 11}.{(i >> 8) & 255}.{i & 255}.0/24").ToArray();
        var big = ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "block", codes: ["CN"], countryRanges: many)));
        Assert.Equal("shield.too_large", big.Error!.Code);
        Assert.Equal("shield.invalid", ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "sideways"))).Error!.Code);
        Assert.Equal("shield.invalid", ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "block", codes: ["XX"]))).Error!.Code);
        Assert.Equal("shield.invalid", ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(never: ["not an address"], listRanges: ["198.51.100.0/24"]))).Error!.Code);
        Assert.True(ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(mode: "block", codes: ["CN"], countryRanges: many.Take(ShieldData.MaxCountryRanges).ToArray()))).Ok);   // exactly the bound is fine
    }

    [Fact]
    public void The_same_choice_gives_the_same_bytes_and_a_changed_range_changes_them_but_not_the_previews_digest()
    {
        var a = Sh(lists: ["drop"], listRanges: ["198.51.100.0/24", "203.0.113.0/25"]);
        var b = Sh(lists: ["drop"], listRanges: ["198.51.100.0/24", "203.0.113.128/25"]);
        string Json(ShieldData s) => ConfigBuilder.Build(Snap(), new ProxySettings(Shield: s)).Value.Json;
        Assert.Equal(Json(a), Json(a)); Assert.NotEqual(Json(a), Json(b));
        // the owner's preview and apply agree although the list was refreshed in between
        var built = ConfigBuilder.Build(Snap(), new ProxySettings(Shield: a)).Value;
        Assert.Equal(ConfigBuilder.ExpectDigest(Snap(), new ProxySettings(Shield: a), built.Digest), ConfigBuilder.ExpectDigest(Snap(), new ProxySettings(Shield: b), "x"));
        // but turning a list on is a change of the preview
        Assert.NotEqual(ConfigBuilder.ExpectDigest(Snap(), new ProxySettings(Shield: a), "x"), ConfigBuilder.ExpectDigest(Snap(), new ProxySettings(Shield: Sh()), "y"));
    }

    [Fact]
    public void The_ranges_are_one_line_in_a_diff_and_a_change_of_one_network_still_shows()
    {
        var many = Enumerable.Range(1, 2000).Select(i => $"{(i >> 8) + 11}.{i & 255}.0.0/16").ToArray();
        var one = ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(lists: ["drop"], listRanges: many))).Value.Json;
        var two = ConfigBuilder.Build(Snap(), new ProxySettings(Shield: Sh(lists: ["drop"], listRanges: [.. many.Skip(1)]))).Value.Json;
        var pretty = Changes.Pretty(one);
        Assert.True(pretty.Split('\n').Length < 400);
        Assert.Contains("2000 networks", pretty);
        Assert.NotEqual(pretty, Changes.Pretty(two));
        Assert.Contains(Changes.LineDiff(pretty, Changes.Pretty(two)), l => l.Op != DiffOp.Same);
    }

    [Fact]
    public void A_never_set_inside_the_ranges_is_part_of_the_digest_of_the_revision_but_the_placeholder_has_none()
    {
        var s = Sh(lists: ["drop"], never: ["198.51.100.77/32"], listRanges: ["198.51.100.0/24"]);
        var p = s.Placeholder();
        Assert.Empty(p.Never); Assert.Single(p.ListRanges); Assert.Null(p.ListsDigest);
        Assert.Empty(Sh().Placeholder().ListRanges);
        Assert.True(ShieldApplier.Differs(s, s with { Never = [] }));
        Assert.False(ShieldApplier.Differs(s, s with { Lists = [] }));
    }
}
