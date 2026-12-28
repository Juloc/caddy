using System.Net;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Data;
using Caddy.Proxy;
using ShieldData = Caddy.Shield.Shield;

namespace Caddy.Tests;

/// <summary>
/// The one path of a route that is reachable from abroad (ARCHITECTURE.md, section 12; a signed webhook): the shape the pure builder gives the country refusal, what each address, method, host and path meets, the rules of the value,
/// and the form that saves and shows it. The block list refusal never has an exception (TEST-01).
/// </summary>
public class AbroadPathTests
{
    private static readonly Guid DomainId = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static readonly DomainData Domain = new(DomainId, "example.com", "single", true, "http", null, true);
    private const string Hook = "/api/hooks/deploy";
    private static int _n;

    private static RouteData Route(string label = "ci", string? abroad = Hook, bool home = false, bool enabled = true, string prefix = "/") =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n + 700:000000000000}"), DomainId, label, prefix, "proxy", 0, enabled, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null, HomeOnly: home, AbroadPath: abroad);

    private static ShieldData Sh(string mode, string[] countryRanges, string[]? listRanges = null, string[]? never = null) =>
        new(listRanges is { Length: > 0 } ? ["drop"] : [], mode, ["CN"], never ?? [], listRanges is { Length: > 0 } ? Caddy.Shield.Nets.Digest(listRanges) : null, Caddy.Shield.Nets.Digest(countryRanges))
        { ListRanges = listRanges ?? [], CountryRanges = countryRanges };

    private static JsonArray Routes(ShieldData s, params RouteData[] routes)
    {
        var r = ConfigBuilder.Build(new Snapshot([], [Domain], routes), new ProxySettings(Shield: s));
        Assert.True(r.Ok, r.Error?.Code);
        return JsonNode.Parse(r.Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
    }

    private static string Doc(ShieldData s, params RouteData[] routes) => ConfigBuilder.Build(new Snapshot([], [Domain], routes), new ProxySettings(Shield: s)).Value.Json;

    /// <summary>What Caddy does with one matcher set: the matchers of a set are ANDed; "not" is true when none of its sets match; the path matcher is exact here (no star) and case-insensitive.</summary>
    private static bool Matches(JsonNode set, IPAddress ip, string host, string path, string method)
    {
        foreach (var (key, value) in set.AsObject())
        {
            var ok = key switch
            {
                "client_ip" => value!["ranges"]!.AsArray().Any(r => IPNetwork.Parse(r!.GetValue<string>()).Contains(ip)),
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

    /// <summary>The marker of the first shield route that refuses this request ("list" or "country"), or null when none does.</summary>
    private static string? Refusal(JsonArray routes, string address, string method, string path, string host = "ci.example.com")
    {
        var ip = IPAddress.Parse(address);
        foreach (var r in routes)
        {
            var match = r!["match"]?[0];
            var marker = r["handle"]?[0]?["headers"]?["X-Caddy-Refused"]?[0]?.GetValue<string>();
            if (match is null || marker is null) continue;
            if (Matches(match, ip, host, path, method)) return marker;
        }
        return null;
    }

    private static readonly string[] Cn = ["1.0.1.0/24"], Bad = ["198.51.100.0/24"];

    [Fact]
    public void In_block_mode_only_a_post_to_exactly_that_host_and_path_skips_the_country_rule()
    {
        var routes = Routes(Sh("block", Cn, never: ["1.0.1.5/32"]), Route());
        Assert.Null(Refusal(routes, "1.0.1.9", "POST", Hook));                      // the webhook from a refused country
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "GET", Hook));            // a GET to the same path
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "HEAD", Hook));
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "POST", "/api/hooks/other"));
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "POST", Hook + "/"));     // exact: not a longer path
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "POST", Hook + "/x"));
        Assert.Equal("country", Refusal(routes, "1.0.1.9", "POST", Hook, "other.example.com"));   // another host
        Assert.Null(Refusal(routes, "8.8.8.8", "GET", "/"));                          // an address of no refused country is as before
        Assert.Null(Refusal(routes, "1.0.1.5", "GET", "/"));                          // the never set is as before
    }

    [Fact]
    public void In_allow_mode_too_only_a_post_to_exactly_that_host_and_path_skips_the_country_rule()
    {
        var routes = Routes(Sh("allow", ["5.0.0.0/16"], never: ["203.0.113.5/32"]), Route());
        Assert.Null(Refusal(routes, "8.8.8.8", "POST", Hook));
        Assert.Equal("country", Refusal(routes, "8.8.8.8", "GET", Hook));
        Assert.Equal("country", Refusal(routes, "8.8.8.8", "POST", "/api/hooks/other"));
        Assert.Equal("country", Refusal(routes, "8.8.8.8", "POST", Hook, "other.example.com"));
        Assert.Null(Refusal(routes, "5.0.1.1", "GET", "/"));                          // the allowed country, as before
        Assert.Equal("country", Refusal(routes, "8.8.8.8", "GET", "/"));
    }

    [Fact]
    public void The_exception_set_is_host_path_and_post_in_the_not_of_the_country_refusal_only()
    {
        foreach (var mode in new[] { "block", "allow" })
        {
            var routes = Routes(Sh(mode, mode == "block" ? Cn : ["5.0.0.0/16"], Bad), Route());
            var list = routes.Single(r => r!["handle"]?[0]?["body"]?.GetValue<string>() == "Blocked by a block list.")!;
            var country = routes.Single(r => r!["handle"]?[0]?["body"]?.GetValue<string>() == "Not available from your country.")!;
            // the block list refusal is first and unchanged: its "not" holds the never set and nothing else
            Assert.True(routes.IndexOf(list) < routes.IndexOf(country));
            Assert.Equal(1, routes.IndexOf(country) - routes.IndexOf(list));
            Assert.Single(list["match"]![0]!["not"]!.AsArray());
            Assert.Null(list["match"]![0]!["not"]![0]!["method"]);
            // the country refusal: the never set (and, in allow mode, the ranges) and then the one exception
            var sets = country["match"]![0]!["not"]!.AsArray();
            Assert.Equal(2, sets.Count);
            Assert.NotNull(sets[0]!["client_ip"]);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"host":["ci.example.com"],"path":["/api/hooks/deploy"],"method":["POST"]}"""), sets[1]));
            // a block-listed address is refused whatever it sends
            Assert.Equal("list", Refusal(routes, "198.51.100.7", "POST", Hook));
        }
    }

    [Fact]
    public void A_route_without_the_path_changes_nothing_in_the_document()
    {
        foreach (var s in new[] { Sh("block", Cn), Sh("allow", ["5.0.0.0/16"]) })
        {
            var plain = Route(abroad: null);
            var routes = Routes(s, plain);
            var country = routes.Single(r => r!["handle"]?[0]?["body"]?.GetValue<string>() == "Not available from your country.")!;
            Assert.Single(country["match"]![0]!["not"]!.AsArray());                                   // the never set only, as before
            Assert.Equal(string.Join("\n", ConfigBuilder.ShieldRoutes(s).Select(x => x.ToJsonString())), string.Join("\n", ConfigBuilder.ShieldRoutes(s, []).Select(x => x.ToJsonString())));
            Assert.Equal(Doc(s, plain), Doc(s, plain with { AbroadPath = null }));
            Assert.Equal("country", Refusal(Routes(s, plain), s.CountryMode == "block" ? "1.0.1.9" : "8.8.8.8", "POST", Hook));   // no path named: a POST is refused too
        }
    }

    [Fact]
    public void A_path_that_is_off_or_home_only_or_has_no_country_rule_adds_nothing_and_the_exceptions_are_sorted_without_doubles()
    {
        var s = Sh("block", Cn);
        var off = Routes(s, Route(enabled: false));
        Assert.Equal("country", Refusal(off, "1.0.1.9", "POST", Hook));                                      // a route that is off opens nothing
        // a home-only route with a path is a wrong snapshot: the build refuses it, and the exceptions never list it
        Assert.Equal("invalid", ConfigBuilder.Build(new Snapshot([], [Domain], [Route(home: true)]), new ProxySettings(Shield: s)).Error!.Code);
        Assert.Empty(ConfigBuilder.AbroadExceptions([(Route(home: true), "ci.example.com")]));
        // without a country rule there is no refusal at all
        var r = Route();
        Assert.Equal(Doc(ShieldData.None, r with { AbroadPath = null }), Doc(ShieldData.None, r));
        // two routes: sorted by host and path, a double once
        var two = ConfigBuilder.AbroadExceptions([(Route("b", "/z"), "b.example.com"), (Route("a", "/y"), "a.example.com"), (Route("a", "/y"), "a.example.com")]);
        Assert.Equal([("a.example.com", "/y"), ("b.example.com", "/z")], two);
    }

    [Theory]
    [InlineData("/api/hooks/deploy", true)] [InlineData("/hook", true)] [InlineData("/a-b_c.d/e~f", true)]
    [InlineData("", false)] [InlineData("/", false)] [InlineData("hook", false)] [InlineData("/api/*", false)] [InlineData("/*", false)]
    [InlineData("/hook?x=1", false)] [InlineData("/a/../b", false)] [InlineData("/..", false)] [InlineData("/a b", false)] [InlineData("/a\tb", false)] [InlineData("//a", false)]
    [InlineData("/a%2Fb", false)] [InlineData("/a{b}", false)] [InlineData("/a#b", false)]
    public void The_path_rules(string path, bool ok) => Assert.Equal(ok, ProxyValidator.IsAbroadPath(path));

    private static string? Code(RouteData r)
    {
        var v = new Validator();
        ProxyValidator.CheckRoute(r, Domain, v);
        return v.Error?.Fields?.GetValueOrDefault("abroadPath");
    }

    [Fact]
    public void A_wrong_path_is_named_at_its_field_with_a_plain_reason()
    {
        Assert.Null(Code(Route()));
        Assert.Null(Code(Route(abroad: null)));
        Assert.Equal("route.abroad_invalid", Code(Route(abroad: "/api/*")));
        Assert.Equal("route.abroad_invalid", Code(Route(abroad: "/hook?x=1")));
        Assert.Equal("route.abroad_invalid", Code(Route(abroad: "/a/../b")));
        Assert.Equal("route.abroad_invalid", Code(Route(abroad: "/a b")));
        Assert.Equal("route.abroad_invalid", Code(Route(abroad: "hook")));
        Assert.Equal(Validator.TooLong, Code(Route(abroad: "/" + new string('a', 200))));
        Assert.Null(Code(Route(abroad: "/" + new string('a', 199))));                                        // 200 characters are fine
        Assert.Equal("route.abroad_home", Code(Route(home: true)));                                          // a home-only route is closed to the outside
        Assert.Equal("route.abroad_outside", Code(Route(prefix: "/api", abroad: "/other/hook")));            // inside the route's own path only
        Assert.Equal("route.abroad_outside", Code(Route(prefix: "/api", abroad: "/apix")));
        Assert.Null(Code(Route(prefix: "/api", abroad: "/api/hooks/deploy")));
        Assert.Null(Code(Route(prefix: "/api", abroad: "/api")));
    }

    [Fact]
    public void The_plan_names_a_new_or_changed_path_in_plain_words_and_an_unchanged_one_not()
    {
        var r = Route();
        var before = new Snapshot([], [Domain], [r with { AbroadPath = null }]);
        var after = new Snapshot([], [Domain], [r]);
        Assert.Equal(["ci.example.com" + Hook], Changes.Warnings(before, after).Where(w => w.Code == "route.abroad").Select(w => w.Subject));
        Assert.DoesNotContain(Changes.Warnings(after, after), w => w.Code == "route.abroad");
        Assert.Equal(["abroadPath"], Changes.Compute(before, after).Single().Fields);
    }

    [Fact]
    public async Task The_form_saves_shows_and_refuses_the_path_and_the_pages_say_so()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        (string, string)[] Fields(string abroad, string kind = "proxy") =>
            [("hostMode", "sub"), ("label", "ci"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", kind), ("upstreamHost", "up"), ("upstreamPort", "9000"), ("certSource", "inherit"), ("access", "open"), ("abroadPath", abroad), ("then", "save")];
        // the field is in the form, in the closed fold, with its help text
        var form = (await kit.VisitAsync("/routes/new", admin)).Html;
        Assert.Contains("name=\"abroadPath\"", form);
        Assert.Contains("Reachable from abroad (webhook path)", form);
        Assert.Contains("Only POST to exactly this path skips the country rule; the block list still applies.", form);
        // a wrong path: 422 at its field, with what was typed, nothing saved
        var (bad, badHtml) = await kit.PostAsync("/routes/new", admin, Fields("/api/*"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("id=\"f-abroadPath-error\"", badHtml); Assert.Contains("value=\"/api/*\"", badHtml);
        Assert.Equal(0L, await kit.CountAsync("routes"));
        // a good one: saved (spaces around it cut), shown again in the form and, with the tag, on the facts of the route
        var (made, _) = await kit.PostAsync("/routes/new", admin, Fields(" " + Hook + " "));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        var id = await kit.Data.ScalarAsync<Guid>("select id from routes", default);
        Assert.Equal(Hook, await kit.Data.ScalarAsync<string>("select abroad_path from routes where id = $1", default, id));
        var edit = (await kit.VisitAsync($"/routes/{id}", admin)).Html;
        Assert.Contains($"value=\"{Hook}\"", edit);
        Assert.Contains("Webhook path", edit); Assert.Contains("Reachable from abroad</span>", edit);
        // an empty field takes it away again
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/routes/{id}", admin, Fields(""))).Response.StatusCode);
        Assert.Null(await kit.Data.ScalarAsync<string?>("select abroad_path from routes where id = $1", default, id));
        Assert.DoesNotContain("Webhook path", (await kit.VisitAsync($"/routes/{id}", admin)).Html);
        // the Protection page: one line that links to the routes, only while a country rule is on
        await kit.Data.ExecAsync("update routes set abroad_path = $2 where id = $1", default, id, Hook);
        Assert.DoesNotContain("reachable from abroad", (await kit.VisitAsync("/protection/countries", admin)).Html);
        await kit.PostAsync("/protection/countries", admin, ("mode", "block"), ("add", "FR"));
        var countries = (await kit.VisitAsync("/protection/countries", admin)).Html;
        Assert.Matches("<a [^>]*href=\"/routes\"[^>]*>(<span>)?1 path reachable from abroad(</span>)?</a>", countries);
    }
}
