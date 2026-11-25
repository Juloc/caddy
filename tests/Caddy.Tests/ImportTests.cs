using System.Text.Json.Nodes;
using Caddy.Import;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The mapping of the old app's rows (TEST-01), on made-up rows shaped like the old schema: each kind of row, what is not taken over and why, no secrets.</summary>
public class ImportTests
{
    private static readonly Guid P = Guid.Parse("00000000-0000-7000-8000-00000000a001"), Wild = Guid.Parse("00000000-0000-7000-8000-00000000b001"), Ind = Guid.Parse("00000000-0000-7000-8000-00000000b002"), Group = Guid.NewGuid();
    private static int _n;

    private static JsonNode Cfg(string upstream = "", string prefix = "/", string redirect = "", bool permanent = true, int status = 200, string body = "", string snippet = "", bool preserve = false, bool skipTls = false, string health = "") =>
        JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new { schema = "route-v1", pathPrefix = prefix, upstream, preserveHost = preserve, healthPath = health, healthIntervalSeconds = 30, redirectTarget = redirect, redirectPermanent = permanent, staticStatusCode = status, staticBody = body, customSnippet = snippet, skipUpstreamTlsVerification = skipTls }))!;

    private static OldRoute R(string sub, string kind, JsonNode cfg, Guid? domain = null, bool enabled = true, string mode = "inherit", Guid? group = null, int order = 0) =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n:000000000000}"), sub, domain ?? Wild, sub, sub + ".example.com", kind, enabled, order, mode, group, group is null ? null : "family", cfg);

    private static OldData Data(params OldRoute[] routes) => new(
        [new OldProvider(P, "netcup", "main", JsonNode.Parse("""{"settings":{"customer_number":"10001"},"secrets":{"api_key":"env:X"}}"""))],
        [new OldDomain(Wild, "example.com", true, "wildcard", P, JsonNode.Parse("""{"certificatePlan":{"wildcard":true,"baseDomain":true}}""")),
         new OldDomain(Ind, "example.org", true, "individual", null, JsonNode.Parse("""{"certificatePlan":{"wildcard":false,"baseDomain":true}}"""))],
        routes, [new OldBlock(Guid.NewGuid(), "203.0.113.5", "a", null), new OldBlock(Guid.NewGuid(), "203.0.113.6", "b", null), new OldBlock(Guid.NewGuid(), "203.0.113.7", "c", null)], 1, 2);

    [Fact]
    public void Providers_and_domains_become_plans_and_no_secret_is_taken()
    {
        var plan = ImportMapper.Map(Data());
        Assert.Equal([("main", "10001")], plan.Providers.Select(p => (p.Label, p.CustomerNumber)));
        Assert.Contains(plan.Notes, n => n.Code == "provider.secret_to_enter");
        var wildcard = plan.Domains.Single(d => d.Name == "example.com");
        Assert.Equal(("wildcard", "dns", true), (wildcard.CertPlan, wildcard.Challenge, wildcard.CoverApex));
        var single = plan.Domains.Single(d => d.Name == "example.org");
        Assert.Equal(("single", "http"), (single.CertPlan, single.Challenge));
        Assert.DoesNotContain("api_key", System.Text.Json.JsonSerializer.Serialize(plan));
    }

    [Fact]
    public void A_customer_number_that_is_not_digits_is_not_taken_from_the_old_database()
    {
        var old = new OldData([new OldProvider(P, "netcup", "main", JsonNode.Parse("""{"settings":{"customer_number":"{env.SECRET}"}}"""))], [], [], [], 0, 0);
        var plan = ImportMapper.Map(old);
        Assert.Empty(plan.Providers); Assert.Contains(plan.Skipped, s => s.Code == "provider.no_customer");
    }

    [Fact]
    public void A_wildcard_domain_without_a_provider_becomes_single_and_is_said()
    {
        var old = new OldData([], [new OldDomain(Wild, "example.com", true, "wildcard", null, JsonNode.Parse("""{"certificatePlan":{"wildcard":true,"baseDomain":true}}"""))], [], [], 0, 0);
        var plan = ImportMapper.Map(old);
        Assert.Equal("single", plan.Domains.Single().CertPlan);
        Assert.Contains(plan.Notes, n => n.Code == "domain.wildcard_without_provider");
    }

    [Fact]
    public void Each_kind_maps_to_its_kind()
    {
        var plan = ImportMapper.Map(Data(
            R("app", "proxy", Cfg(upstream: "http://upstream-a:9000", preserve: true)),
            R("tls", "proxy", Cfg(upstream: "https://upstream-a:9443", skipTls: true)),
            R("old", "redirect", Cfg(redirect: "https://example.net/new", permanent: false)),
            R("hello", "static_response", Cfg(status: 418, body: "hi"))));
        var byLabel = plan.Routes.ToDictionary(r => r.Route.Label, r => r.Route);
        Assert.Equal(("proxy", "upstream-a", 9000, false, true), (byLabel["app"].Kind, byLabel["app"].UpstreamHost, byLabel["app"].UpstreamPort, byLabel["app"].UpstreamTls, byLabel["app"].PreserveHost));
        Assert.Equal((9443, true, true), (byLabel["tls"].UpstreamPort!.Value, byLabel["tls"].UpstreamTls, byLabel["tls"].UpstreamTlsSkipVerify));
        Assert.Equal(("redirect", false), (byLabel["old"].Kind, byLabel["old"].RedirectPermanent));
        Assert.Equal(("answer", 418, "hi"), (byLabel["hello"].Kind, byLabel["hello"].AnswerStatus, byLabel["hello"].AnswerBody));
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void A_route_that_was_protected_comes_in_switched_off_so_it_can_never_become_public_by_an_import()
    {
        var plan = ImportMapper.Map(Data(R("private", "proxy", Cfg(upstream: "upstream-a:9000"), group: Group)));
        var r = plan.Routes.Single().Route;
        Assert.False(r.Enabled);
        Assert.Contains("family", r.Note);
        Assert.Contains(plan.Notes, n => n.Code == "route.was_protected");
    }

    [Fact]
    public void A_custom_snippet_comes_in_switched_off_with_its_text_to_be_checked_when_it_is_switched_on()
    {
        var plan = ImportMapper.Map(Data(R("snip", "custom", Cfg(snippet: "header X-A 1"))));
        var r = plan.Routes.Single().Route;
        Assert.Equal(("custom", false, "header X-A 1"), (r.Kind, r.Enabled, r.CustomText));
        Assert.Contains(plan.Notes, n => n.Code == "route.custom_disabled");
    }

    [Fact]
    public void What_is_not_taken_is_said_with_its_reason()
    {
        var plan = ImportMapper.Map(Data(
            R("site", "static_site", Cfg()),
            R("nodomain", "proxy", Cfg(upstream: "a:1")) with { DomainId = null },
            R("bad", "proxy", Cfg(upstream: "unix//run/x.sock")),
            R("weird", "magic", Cfg()),
            R("BAD LABEL", "proxy", Cfg(upstream: "a:1")),
            R("health", "proxy", Cfg(upstream: "a:1", health: "/up"))));
        Assert.Equal(new[] { "route.no_domain", "route.static_site", "route.upstream_invalid", "route.kind_unknown", "route.invalid" }.Order().ToArray(), plan.Skipped.Select(x => x.Code).Order().ToArray());
        Assert.Contains(plan.Notes, n => n.Code == "route.health_dropped");
        Assert.Equal(3, plan.Blocks.Count);
        Assert.Contains(plan.Notes, n => n.Code == "credentials.not_taken" && n.Detail == "2");
        Assert.Single(plan.Routes);
    }

    [Fact]
    public void Two_live_routes_for_one_host_and_prefix_keep_the_first_and_say_the_second()
    {
        var plan = ImportMapper.Map(Data(R("app", "proxy", Cfg(upstream: "a:1"), order: 0), R("app", "proxy", Cfg(upstream: "b:1"), order: 1), R("app", "proxy", Cfg(upstream: "c:1", prefix: "/api"), order: 2)));
        Assert.Equal(2, plan.Routes.Count);
        Assert.Contains(plan.Skipped, s => s.Code == "route.duplicate");
    }

    [Fact]
    public void Certificate_modes_map_and_a_nested_name_under_a_wildcard_needs_its_own()
    {
        var plan = ImportMapper.Map(Data(R("a", "proxy", Cfg(upstream: "a:1"), mode: "individual"), R("b", "proxy", Cfg(upstream: "a:1"), mode: "wildcard")));
        Assert.Equal(new[] { "own", "wildcard" }, plan.Routes.OrderBy(r => r.Route.Label).Select(r => r.Route.CertSource).ToArray());
    }

    [Theory]
    [InlineData("http://host:9000", "host", 9000, false)] [InlineData("host:9000", "host", 9000, false)] [InlineData("host", "host", 80, false)]
    [InlineData("https://host", "host", 443, true)] [InlineData("https://Host:9443/", "host", 9443, true)] [InlineData("[::1]:8080", "::1", 8080, false)] [InlineData("192.0.2.5:81", "192.0.2.5", 81, false)]
    public void An_upstream_is_split_into_host_port_and_tls(string input, string host, int port, bool tls) => Assert.Equal((host, port, tls), ImportMapper.ParseUpstream(input));

    [Theory]
    [InlineData("")] [InlineData("unix//run/x.sock")] [InlineData("http://a/b")] [InlineData("user@host:80")] [InlineData("a:99999")] [InlineData("{env.X}:80")]
    public void An_upstream_that_is_not_plain_is_not_taken(string input) => Assert.Null(ImportMapper.ParseUpstream(input));

    [Fact]
    public void Old_blocks_are_taken_only_as_exact_addresses_and_the_rest_is_said()
    {
        var at = DateTimeOffset.UtcNow.AddDays(3);
        var plan = ImportMapper.Map(new OldData([], [], [],
        [
            new OldBlock(Guid.NewGuid(), "203.0.113.5", "scanner", at), new OldBlock(Guid.NewGuid(), "198.51.100.9/32", "", null),
            new OldBlock(Guid.NewGuid(), "198.51.100.0/24", "a network", null), new OldBlock(Guid.NewGuid(), "not an address", "x", null),
            new OldBlock(Guid.NewGuid(), "203.0.113.5", "twice", null), new OldBlock(Guid.NewGuid(), "0.0.0.0", "never", null),
        ], 0, 0));
        Assert.Equal(["203.0.113.5", "198.51.100.9"], plan.Blocks.Select(b => b.Address).ToArray());
        Assert.Equal(at, plan.Blocks[0].ExpiresAt); Assert.Null(plan.Blocks[1].ExpiresAt);   // the service gives an old block without an end 30 days
        Assert.Equal(["block.network", "block.invalid", "block.invalid"], plan.Skipped.Select(x => x.Code).ToArray());
    }
}
