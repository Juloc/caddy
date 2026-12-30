using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The pure part (TEST-01): data to configuration, and the rules that protect the running proxy from a bad value.</summary>
public class ProxyTests
{
    private static readonly Guid Provider = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid Wild = Guid.Parse("00000000-0000-7000-8000-000000000011");
    private static readonly Guid Single = Guid.Parse("00000000-0000-7000-8000-000000000012");
    private static int _n;

    private static ProviderData Prov() => new(Provider, "netcup", "main", "12345", "", true);
    private static DomainData WildcardDomain(bool apex = true) => new(Wild, "example.com", "wildcard", apex, "dns", Provider, true);
    private static DomainData SingleDomain() => new(Single, "example.org", "single", true, "http", null, true);

    private static RouteData Proxy(DomainData d, string label = "app", string prefix = "/", string host = "upstream-a", int port = 9000, string cert = "inherit") =>
        Route(d, label, prefix, "proxy", cert) with { UpstreamHost = host, UpstreamPort = port };

    private static RouteData Route(DomainData d, string label, string prefix, string kind, string cert = "inherit") =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n:000000000000}"), d.Id, label, prefix, kind, 0, true, cert, null, null, false, false, false, null, false, null, null, null, null);

    private static Snapshot Snap(DomainData[] d, params RouteData[] r) => new([Prov()], d, r);
    private static ProxyConfig Build(Snapshot s, ProxySettings? settings = null)
    {
        var r = ConfigBuilder.Build(s, settings ?? new ProxySettings());
        Assert.True(r.Ok, r.Error?.Code + " " + string.Join(",", r.Error?.Fields?.Select(f => f.Key + "=" + f.Value) ?? []));
        return r.Value;
    }
    private static JsonNode Doc(ProxyConfig c) => JsonNode.Parse(c.Json)!;
    private static JsonArray AllRoutes(ProxyConfig c) => Doc(c)["apps"]!["http"]!["servers"]!["main"]!["routes"]!.AsArray();
    // without the four routes that are always first: the guard, the removal of the gate's headers, the closed door of the gate and the closed door of the ACME challenge
    private static JsonArray MainRoutes(ProxyConfig c) => new(AllRoutes(c).Skip(4).Select(x => x!.DeepClone()).ToArray());
    private static IReadOnlyDictionary<string, string> Fields(Result<ProxyConfig> r) => r.Error!.Fields!;

    [Fact]
    public void The_same_data_gives_the_same_bytes_in_any_order()
    {
        var a = Proxy(WildcardDomain(), "a"); var b = Proxy(WildcardDomain(), "b", "/api"); var c = Route(SingleDomain(), "", "/", "answer") with { AnswerStatus = 200, AnswerBody = "hi" };
        var one = Build(Snap([WildcardDomain(), SingleDomain()], a, b, c));
        var two = Build(Snap([SingleDomain(), WildcardDomain()], c, b, a));
        Assert.Equal(one.Json, two.Json);
        Assert.Equal(one.Digest, two.Digest);
        Assert.Equal(64, one.Digest.Length);
    }

    [Fact]
    public void The_admin_block_and_the_canary_are_always_there()
    {
        var c = Build(Snap([]));
        Assert.Equal("unix//run/caddy/admin/admin.sock|0660", (string)Doc(c)["admin"]!["listen"]!);
        var canary = Doc(c)["apps"]!["http"]!["servers"]!["canary"]!;
        Assert.Equal(":18999", (string)canary["listen"]![0]!);
        Assert.True((bool)canary["automatic_https"]!["disable"]!);
        Assert.Equal(404, (int)MainRoutes(c).Last()!["handle"]![0]!["status_code"]!);
    }

    [Fact]
    public void Each_kind_becomes_its_handler()
    {
        var d = WildcardDomain();
        var p = Proxy(d, "p") with { UpstreamTls = true, UpstreamTlsSkipVerify = true, PreserveHost = true };
        var r = Route(d, "r", "/", "redirect") with { RedirectTarget = "https://example.net{uri}", RedirectPermanent = true };
        var a = Route(d, "a", "/", "answer") with { AnswerStatus = 418, AnswerBody = "short" };
        var routes = MainRoutes(Build(Snap([d], p, r, a)));
        var byHost = routes.Take(3).ToDictionary(x => (string)x!["match"]![0]!["host"]![0]!, x => x!["handle"]![0]!);
        Assert.Equal("reverse_proxy", (string)byHost["p.example.com"]["handler"]!);
        Assert.Equal("upstream-a:9000", (string)byHost["p.example.com"]["upstreams"]![0]!["dial"]!);
        Assert.True((bool)byHost["p.example.com"]["transport"]!["tls"]!["insecure_skip_verify"]!);
        Assert.Equal(301, (int)byHost["r.example.com"]["status_code"]!);
        Assert.Equal("https://example.net{http.request.uri}", (string)byHost["r.example.com"]["headers"]!["Location"]![0]!);
        Assert.Equal(418, (int)byHost["a.example.com"]["status_code"]!);
        Assert.Equal("short", (string)byHost["a.example.com"]["body"]!);
    }

    [Fact]
    public void The_longest_prefix_comes_first_and_wildcards_come_last()
    {
        var d = WildcardDomain();
        var routes = MainRoutes(Build(Snap([d], Proxy(d, "*"), Proxy(d, "app", "/"), Proxy(d, "app", "/api"), Proxy(d, "app", "/api/v2"))));
        var seen = routes.Take(4).Select(x => $"{x!["match"]![0]!["host"]![0]}{x["match"]![0]!["path"]?[0]}").ToArray();
        Assert.Equal(["app.example.com/api/v2", "app.example.com/api", "app.example.com", "*.example.com"], seen);
        Assert.Equal("/api/v2/*", (string)routes[0]!["match"]![0]!["path"]![1]!);
    }

    [Fact]
    public void Certificates_follow_the_rule_per_route()
    {
        var wild = WildcardDomain();
        var covered = Build(Snap([wild], Proxy(wild, "app")));
        Assert.Equal(["*.example.com", "example.com"], Doc(covered)["apps"]!["tls"]!["certificates"]!["automate"]!.AsArray().Select(x => (string)x!).ToArray());

        var noApex = Build(Snap([WildcardDomain(false)], Proxy(WildcardDomain(false), "")));   // the apex is not covered: its own single certificate
        Assert.Contains("example.com", Doc(noApex)["apps"]!["tls"]!["certificates"]!["automate"]!.AsArray().Select(x => (string)x!));

        var nested = ConfigBuilder.Build(Snap([wild], Proxy(wild, "a.b")), new ProxySettings());   // a wildcard covers one label only
        Assert.False(nested.Ok);
        Assert.Equal("cert.not_covered", Fields(nested).Single().Value);

        var own = Build(Snap([wild], Proxy(wild, "a.b", cert: "own")));
        Assert.Contains("a.b.example.com", Doc(own)["apps"]!["tls"]!["certificates"]!["automate"]!.AsArray().Select(x => (string)x!));

        var single = SingleDomain();
        Assert.Equal("cert.no_wildcard", Fields(ConfigBuilder.Build(Snap([single], Proxy(single, "x", cert: "wildcard")), new ProxySettings())).Single().Value);
        Assert.Equal("cert.wildcard_needs_dns", Fields(ConfigBuilder.Build(Snap([single], Proxy(single, "*")), new ProxySettings())).Single().Value);
    }

    [Fact]
    public void The_dns_policy_names_the_secret_files_and_never_holds_a_secret()
    {
        var wild = WildcardDomain();
        var c = Build(Snap([wild], Proxy(wild)), new ProxySettings(AcmeEmail: "me@example.com", AcmeStaging: true));
        var policies = Doc(c)["apps"]!["tls"]!["automation"]!["policies"]!.AsArray();
        Assert.Equal(2, policies.Count);
        var provider = policies[0]!["issuers"]![0]!["challenges"]!["dns"]!["provider"]!;
        Assert.Equal("{env.DNSP_00000000000070008000000000000001_KEY}", (string)provider["api_key"]!);
        Assert.Equal(ConfigBuilder.StagingCa, (string)policies[0]!["issuers"]![0]!["ca"]!);
        Assert.Equal("me@example.com", (string)policies[0]!["issuers"]![0]!["email"]!);
        Assert.Contains("\"api_password\":\"{env.DNSP_", c.Json);   // a placeholder of a secret file, never the secret
        var internalIssuer = Build(Snap([wild], Proxy(wild)), new ProxySettings(AcmeIssuer: "internal"));
        Assert.DoesNotContain("challenges", internalIssuer.Json);
    }

    [Fact]
    public void A_proxy_route_keeps_its_open_streams_through_an_apply()
    {
        var wild = WildcardDomain();
        var json = Build(Snap([wild], Proxy(wild)), new ProxySettings()).Json;
        Assert.Contains("\"stream_close_delay\":\"" + ConfigBuilder.StreamCloseDelay + "\"", json);
    }

    [Fact]
    public void Netcup_gets_the_long_propagation_wait_but_a_development_authority_does_not()
    {
        var wild = WildcardDomain();
        var real = Doc(Build(Snap([wild], Proxy(wild)), new ProxySettings()))["apps"]!["tls"]!["automation"]!["policies"]![0]!["issuers"]![0]!["challenges"]!["dns"]!;
        Assert.Equal("netcup", (string)real["provider"]!["name"]!);
        Assert.Equal(ConfigBuilder.NetcupPropagationDelay, (string)real["propagation_delay"]!);
        Assert.Equal(ConfigBuilder.NetcupPropagationTimeout, (string)real["propagation_timeout"]!);
        var dev = Doc(Build(Snap([wild], Proxy(wild)), new ProxySettings(AcmeDirectory: "https://acme.test/dir")))["apps"]!["tls"]!["automation"]!["policies"]![0]!["issuers"]![0]!["challenges"]!["dns"]!;
        Assert.Null(dev["propagation_delay"]);
    }

    [Fact]
    public void A_name_the_data_does_not_own_is_refused()
    {
        var d = WildcardDomain();
        var stray = Proxy(d) with { DomainId = Guid.NewGuid() };
        Assert.False(ConfigBuilder.Build(Snap([d], stray), new ProxySettings()).Ok);
    }

    [Theory]
    [InlineData("a\"b")] [InlineData("a b")] [InlineData("a{b}")] [InlineData("a\nb")] [InlineData("UPPER")] [InlineData("a..b")] [InlineData("-a")] [InlineData("*.*")] [InlineData("a*")] [InlineData("a/b")]
    public void A_label_that_could_change_the_structure_is_refused(string label)
    {
        var d = WildcardDomain();
        var r = ConfigBuilder.Build(Snap([d], Proxy(d, label)), new ProxySettings());
        Assert.False(r.Ok);
        Assert.Contains(Fields(r), f => f.Key.EndsWith(".label"));
    }

    [Theory]
    [InlineData("unix//run/caddy/admin/admin.sock")] [InlineData("a/b")] [InlineData("a:80")] [InlineData("a b")] [InlineData("{env.X}")] [InlineData("")]
    public void An_upstream_that_is_not_a_plain_host_is_refused(string host)
    {
        var d = WildcardDomain();
        Assert.False(ConfigBuilder.Build(Snap([d], Proxy(d, host: host)), new ProxySettings()).Ok);
    }

    [Theory]
    [InlineData("/api/")] [InlineData("api")] [InlineData("/a/../b")] [InlineData("/a b")] [InlineData("/a//b")] [InlineData("/{x}")]
    public void A_path_prefix_that_is_not_plain_is_refused(string prefix)
    {
        var d = WildcardDomain();
        Assert.False(ConfigBuilder.Build(Snap([d], Proxy(d, prefix: prefix)), new ProxySettings()).Ok);
    }

    [Theory]
    [InlineData("javascript:alert(1)")] [InlineData("//evil.example")] [InlineData("https://a.example/{env.X}")] [InlineData("https://a b")] [InlineData("ftp://a.example")]
    public void A_redirect_target_must_be_a_local_path_or_an_http_address(string target)
    {
        var d = WildcardDomain();
        Assert.False(ConfigBuilder.Build(Snap([d], Route(d, "r", "/", "redirect") with { RedirectTarget = target }), new ProxySettings()).Ok);
    }

    [Fact]
    public void A_fixed_answer_cannot_ask_for_a_placeholder()
    {
        var d = WildcardDomain();
        var c = Build(Snap([d], Route(d, "a", "/", "answer") with { AnswerStatus = 200, AnswerBody = "{env.SECRET} and {\"ok\":true}" }));
        Assert.Equal("\\{env.SECRET} and \\{\"ok\":true}", (string)MainRoutes(c)[0]!["handle"]![0]!["body"]!);
    }

    [Fact]
    public void Two_live_routes_for_one_host_and_prefix_are_refused_but_a_disabled_one_is_fine()
    {
        var d = WildcardDomain();
        var a = Proxy(d, "app"); var b = Proxy(d, "app");
        Assert.Contains(Fields(ConfigBuilder.Build(Snap([d], a, b), new ProxySettings())), f => f.Value == "route.duplicate");
        Assert.True(ConfigBuilder.Build(Snap([d], a, b with { Enabled = false }), new ProxySettings()).Ok);
    }

    [Fact]
    public void A_wildcard_plan_needs_dns_and_a_provider_with_a_secret()
    {
        var bad = new DomainData(Wild, "example.com", "wildcard", true, "http", null, true);
        var r = ConfigBuilder.Build(Snap([bad]), new ProxySettings());
        Assert.False(r.Ok);
        Assert.Equal("domain.wildcard_needs_dns", Fields(r)[$"domains.{Wild:N}.challenge"]);
        var noSecret = new Snapshot([Prov() with { HasSecret = false }], [WildcardDomain()], []);
        Assert.Equal("provider.secret_missing", Fields(ConfigBuilder.Build(noSecret, new ProxySettings())).Single().Value);
    }

    // ---------- extra wildcards (ARCHITECTURE.md, section 1 and 2)

    private static DomainData WithExtra(params string[] x) => WildcardDomain() with { ExtraWildcards = x };
    private static JsonArray Automate(ProxyConfig c) => Doc(c)["apps"]!["tls"]!["certificates"]!["automate"]!.AsArray();

    [Fact]
    public void An_extra_wildcard_adds_its_certificate_with_the_dns_policy_of_the_domain()
    {
        var d = WithExtra("pages", "os");
        var c = Build(Snap([d], Proxy(d, "preview.pages")));
        Assert.Equal(["*.example.com", "*.os.example.com", "*.pages.example.com", "example.com"], Automate(c).Select(x => (string)x!).ToArray());
        var policy = Doc(c)["apps"]!["tls"]!["automation"]!["policies"]![0]!;
        Assert.Contains("*.pages.example.com", policy["subjects"]!.AsArray().Select(x => (string)x!));
        Assert.Equal("netcup", (string)policy["issuers"]![0]!["challenges"]!["dns"]!["provider"]!["name"]!);
        Assert.Equal(["*.example.com", "*.os.example.com", "*.pages.example.com", "example.com"], ConfigBuilder.ManagedNames(Snap([d])).ToArray());
    }

    [Fact]
    public void A_route_one_label_below_an_extra_wildcard_is_covered_and_every_other_nested_name_is_not()
    {
        var d = WithExtra("pages");
        Assert.True(ConfigBuilder.Build(Snap([d], Proxy(d, "preview.pages")), new ProxySettings()).Ok);
        Assert.True(ConfigBuilder.Build(Snap([d], Proxy(d, "preview.pages", cert: "wildcard")), new ProxySettings()).Ok);
        Assert.True(ConfigBuilder.Build(Snap([d], Proxy(d, "pages")), new ProxySettings()).Ok);          // the label itself stays a route covered by *.example.com
        Assert.Equal("cert.not_covered", Fields(ConfigBuilder.Build(Snap([d], Proxy(d, "a.os")), new ProxySettings())).Single().Value);            // os is no extra wildcard
        Assert.Equal("cert.not_covered", Fields(ConfigBuilder.Build(Snap([d], Proxy(d, "a.b.pages")), new ProxySettings())).Single().Value);      // two labels below
        Assert.Equal("cert.not_covered", Fields(ConfigBuilder.Build(Snap([d], Proxy(d, "*.pages")), new ProxySettings())).Single().Value);        // the star is not "a normal label"
        Assert.Equal("cert.not_covered", Fields(ConfigBuilder.Build(Snap([WildcardDomain()], Proxy(WildcardDomain(), "preview.pages")), new ProxySettings())).Single().Value);   // no extra at all
        Assert.True(ProxyValidator.CoveredByPlan(d, "x.pages.example.com"));
        Assert.False(ProxyValidator.CoveredByPlan(d, "x.pages.example.org"));
    }

    [Fact]
    public void A_disabled_domain_adds_no_extra_certificate_and_its_routes_are_not_judged()
    {
        var d = WithExtra("pages") with { Enabled = false };
        var c = Build(Snap([d], Proxy(d, "preview.pages")));
        Assert.Null(Doc(c)["apps"]!["tls"]!["certificates"]);
        Assert.Empty(ConfigBuilder.ManagedNames(Snap([d])));
    }

    [Fact]
    public void The_preview_shows_the_new_extra_certificate_like_a_new_wildcard_and_the_change_of_the_list()
    {
        var before = Snap([WildcardDomain()]); var after = Snap([WithExtra("pages")]);
        Assert.Equal(["*.pages.example.com"], Changes.Warnings(before, after).Where(w => w.Code == "cert.new").Select(w => w.Subject).ToArray());
        var change = Changes.Compute(before, after).Single();
        Assert.Equal("domain.changed", change.Code);
        Assert.Equal(["extraWildcards"], change.Fields);
        Assert.Empty(Changes.Compute(before, Snap([WildcardDomain() with { ExtraWildcards = [] }])));   // null (an older revision) and an empty list are the same
    }

    [Fact]
    public void The_list_of_extra_wildcards_is_checked()
    {
        string? Code(DomainData d) { var r = ConfigBuilder.Build(Snap([d]), new ProxySettings()); return r.Ok ? null : Fields(r)[$"domains.{Wild:N}.extraWildcards"]; }
        Assert.Null(Code(WithExtra("pages", "os-2", "a1")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("Pages")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("-x")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("x-")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("a.b")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("*")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra("_x")));
        Assert.Equal("domain.extra_invalid", Code(WithExtra(new string('a', 64))));
        Assert.Null(Code(WithExtra(new string('a', 63))));
        Assert.Equal("domain.extra_duplicate", Code(WithExtra("pages", "pages")));
        Assert.Null(Code(WithExtra(Enumerable.Range(1, 10).Select(i => "x" + i).ToArray())));
        Assert.Equal("too_long", Code(WithExtra(Enumerable.Range(1, 11).Select(i => "x" + i).ToArray())));
        // only the wildcard plan with the DNS challenge
        var single = SingleDomain() with { ExtraWildcards = ["pages"] };
        Assert.Equal("domain.extra_needs_wildcard", Fields(ConfigBuilder.Build(Snap([single]), new ProxySettings()))[$"domains.{Single:N}.extraWildcards"]);
    }

    [Fact]
    public void Every_wrong_field_is_reported_at_once()
    {
        var d = WildcardDomain();
        var r = ConfigBuilder.Build(Snap([d], Proxy(d, "BAD", "nope", port: 70000), Route(d, "r", "/", "redirect")), new ProxySettings());
        Assert.False(r.Ok);
        Assert.True(Fields(r).Count >= 4);
    }

    [Fact]
    public void The_gate_is_told_the_client_address_the_proxy_worked_out_not_the_peer()
    {
        var d = WildcardDomain();
        var built = Build(Snap([d], Proxy(d) with { Protected = true }), new ProxySettings(AppUrl: "https://caddy.example.com"));
        Assert.Contains("\"X-Gate-Client\":[\"{http.vars.client_ip}\"]", built.Json);
        Assert.DoesNotContain("http.request.remote", built.Json);
    }

    [Fact]
    public void A_custom_route_that_dials_this_app_gets_the_apps_door_404_and_one_that_dials_another_service_does_not()
    {
        var d = WildcardDomain();
        RouteData Dials(string label, string dial) => Route(d, label, "/", "custom") with { CustomText = "reverse_proxy " + dial, CustomAdapted = JsonNode.Parse("[{\"handle\":[{\"handler\":\"subroute\",\"routes\":[{\"handle\":[{\"handler\":\"reverse_proxy\",\"upstreams\":[{\"dial\":\"" + dial + "\"}]}]}]}]}]") };
        var built = Build(Snap([d], Dials("self", "CADDY-APP:8080"), Dials("other", "hub:3000")));
        var doors = AllRoutes(built).Where(x => x!["match"]?[0]?["path"]?.AsArray().Any(p => (string?)p == "/api/apps/*") == true).ToList();
        var door = Assert.Single(doors)!;
        Assert.Equal(["self.example.com"], door["match"]![0]!["host"]!.AsArray().Select(h => (string)h!).ToArray());
        Assert.Equal(404, (int)door["handle"]![0]!["status_code"]!);
    }

    [Fact]
    public void A_custom_route_embeds_its_adapted_routes_as_data_inside_the_routes_own_match()
    {
        var d = WildcardDomain();
        var adapted = JsonNode.Parse("""[{"handle":[{"handler":"headers","response":{"set":{"X-A":["1"]}}}]}]""");
        var custom = Route(d, "c", "/x", "custom") with { CustomText = "header X-A 1", CustomAdapted = adapted };
        var route = MainRoutes(Build(Snap([d], custom)))[0]!;
        Assert.Equal("c.example.com", (string)route["match"]![0]!["host"]![0]!);
        Assert.True((bool)route["terminal"]!);
        Assert.Equal("subroute", (string)route["handle"]![0]!["handler"]!);
        Assert.Equal("headers", (string)route["handle"]![0]!["routes"]![0]!["handle"]![0]!["handler"]!);
        Assert.False(ConfigBuilder.Build(Snap([d], custom with { CustomAdapted = null }), new ProxySettings()).Ok);   // never built without a successful check
    }

    [Fact]
    public void Every_log_of_the_proxy_is_written_without_headers_and_without_a_query()
    {
        var logs = Doc(Build(Snap([])))["logging"]!["logs"]!;
        foreach (var name in new[] { "access", "proxy", "default" })
        {
            var encoder = logs[name]!["encoder"]!;
            Assert.Equal("filter", (string)encoder["format"]!);
            Assert.Equal("json", (string)encoder["wrap"]!["format"]!);
            var fields = encoder["fields"]!.AsObject();
            Assert.Equal("delete", (string)fields["request>headers"]!["filter"]!);
            Assert.Equal("delete", (string)fields["resp_headers"]!["filter"]!);
            // the patterns mean the same in Caddy's RE2 and here
            string Written(string field, string value) => System.Text.RegularExpressions.Regex.Replace(value, (string)fields[field]!["regexp"]!, (string)fields[field]!["value"]!);
            Assert.Equal("/hook/in", Written("request>uri", "/hook/in?key=abc&x=1"));
            Assert.Equal("/a", Written("uri", "/a#part?q=1"));
            Assert.Equal("/", Written("request>uri", "/"));
            Assert.Equal("https://example.com/back", Written("location", "https://example.com/back?code=abc"));
            Assert.Equal(1000, Written("request>uri", "/" + new string('a', 5000)).Length);
            Assert.Equal(200, Written("user_agent", new string('a', 5000)).Length);
            Assert.Equal("", Written("user_agent", ""));
            Assert.Equal("text/html; charset=utf-8", Written("content_type", "text/html; charset=utf-8"));
        }
    }

    [Fact]
    public void The_access_log_gets_only_the_header_values_the_app_reads()
    {
        var first = Doc(Build(Snap([])))["apps"]!["http"]!["servers"]!["main"]!["routes"]![0]!;
        var added = first["handle"]!.AsArray().Where(h => (string)h!["handler"]! == "log_append").ToDictionary(h => (string)h!["key"]!, h => (string)h!["value"]!);
        Assert.Equal(["content_type", "location", "refused", "user_agent"], added.Keys.Order());
        Assert.Equal("{http.request.header.User-Agent}", added["user_agent"]);
        Assert.Equal("{http.response.header.Content-Type}", added["content_type"]);
        Assert.Equal("{http.response.header.Location}", added["location"]);
        Assert.Equal("{http.response.header.X-Caddy-Refused}", added["refused"]);
        // in front of the guard, which ends a refused request
        Assert.Equal("caddy_ui_guard", (string)first["handle"]!.AsArray()[^1]!["handler"]!);
    }

    [Fact]
    public void The_proxy_log_leaves_out_the_requests_and_rolls_small_next_to_the_access_log()
    {
        var logs = Doc(Build(Snap([])))["logging"]!["logs"]!.AsObject();
        Assert.Equal(["access", "default", "proxy"], logs.Select(l => l.Key).Order());
        Assert.Equal(["encoder"], logs["default"]!.AsObject().Select(x => x.Key));   // stderr goes on as before, only its encoder is ours
        var proxy = logs["proxy"]!;
        Assert.Equal(["http.log.access"], proxy["exclude"]!.AsArray().Select(x => (string)x!));
        Assert.Null(proxy["include"]);
        Assert.Equal("INFO", (string)proxy["level"]!);
        var w = proxy["writer"]!.AsObject();
        Assert.Equal("file", (string)w["output"]!);
        Assert.Equal("/run/caddy/logs/proxy.json", (string)w["filename"]!);
        Assert.Equal("0640", (string)w["mode"]!);
        Assert.True((bool)w["roll"]!);
        Assert.Equal(10, (int)w["roll_size_mb"]!);
        Assert.Equal(3, (int)w["roll_keep"]!);
        Assert.Equal(6, w.Count);
    }

    [Fact]
    public void The_proxy_log_sits_in_the_folder_of_the_access_log()
    {
        Assert.Equal("/var/x/proxy.json", ConfigBuilder.ProxyLogPath("/var/x/access.json"));
        Assert.Equal("proxy.json", ConfigBuilder.ProxyLogPath("access.json"));
        var doc = Doc(Build(Snap([]), new ProxySettings(LogFile: "/srv/logs/a.json")))["logging"]!["logs"]!;
        Assert.Equal("/srv/logs/proxy.json", (string)doc["proxy"]!["writer"]!["filename"]!);
        Assert.Equal("/srv/logs/a.json", (string)doc["access"]!["writer"]!["filename"]!);
    }

    [Fact]
    public void The_access_log_entry_is_what_it_was()
    {
        var access = Doc(Build(Snap([])))["logging"]!["logs"]!["access"]!;
        Assert.Equal(["http.log.access.main"], access["include"]!.AsArray().Select(x => (string)x!));
        Assert.Null(access["exclude"]);
        var w = access["writer"]!;
        Assert.Equal("/run/caddy/logs/access.json", (string)w["filename"]!);
        Assert.Equal("0640", (string)w["mode"]!);
        Assert.Equal(100, (int)w["roll_size_mb"]!);
        Assert.Equal(10, (int)w["roll_keep"]!);
        Assert.Equal("filter", (string)access["encoder"]!["format"]!);
    }

    [Fact]
    public void A_changed_builder_is_told_from_the_live_revisions_own_data_and_settings()
    {
        var data = Snap([WildcardDomain()], Proxy(WildcardDomain()));
        var settings = new ProxySettings();
        var digest = Build(data, settings).Digest;
        Assert.False(ConfigFreshness.Compare(data, settings, digest));          // the same builder: not behind
        Assert.True(ConfigFreshness.Compare(data, settings, "an-older-document"));   // another document for the same data: behind
        Assert.Null(ConfigFreshness.Compare(null, settings, digest));           // an adopted proxy has no data: not told
        var known = new ConfigFreshness();
        known.Set(digest, true);
        Assert.True(known.Behind(digest));
        Assert.False(known.Behind("another-digest"));   // after an apply the live digest is another one: not behind
        Assert.False(known.Behind(null));
    }

    [Fact]
    public void A_document_from_caddy_is_brought_into_the_same_form()
    {
        var c = Build(Snap([WildcardDomain()], Proxy(WildcardDomain())));
        var pretty = JsonNode.Parse(c.Json)!.ToJsonString(new() { WriteIndented = true });
        Assert.Equal(c.Json, Canonical.Normalize(pretty));
        Assert.Equal("{\"a\":1,\"b\":{\"c\":2,\"d\":3}}", Canonical.Normalize("{\"b\":{\"d\":3,\"c\":2},\"a\":1}"));
    }

    [Theory]
    [InlineData("12345", true)] [InlineData("", false)] [InlineData("{env.SECRET}", false)] [InlineData("12a", false)] [InlineData("1 2", false)] [InlineData("123456789012345678901", false)]
    public void A_customer_number_is_digits_only_because_the_dns_module_expands_placeholders(string value, bool ok) => Assert.Equal(ok, ProxyValidator.IsCustomerNumber(value));

    [Theory]
    [InlineData("me@example.com", true)] [InlineData("a.b+c@sub.example.org", true)] [InlineData("{env.X}@example.com", false)] [InlineData("me@example.com{x}", false)] [InlineData("me example@example.com", false)] [InlineData("me@@example.com", false)] [InlineData("me@example", false)]
    public void An_email_is_strict_and_has_no_braces(string value, bool ok) => Assert.Equal(ok, ProxyValidator.IsEmail(value));

    [Theory]
    [InlineData("/run/caddy/admin/admin.sock", true)] [InlineData("/a/../b", false)] [InlineData("/a/{env.X}", false)] [InlineData("relative/x", false)] [InlineData("/a b", false)] [InlineData("/", false)]
    public void A_path_setting_is_a_plain_absolute_path(string value, bool ok) => Assert.Equal(ok, ProxyValidator.IsPlainPath(value));

    [Fact]
    public void Settings_that_caddy_would_expand_or_dial_are_checked_again_by_the_builder()
    {
        var d = WildcardDomain();
        var snap = Snap([d], Proxy(d));
        Assert.False(ConfigBuilder.Build(snap, new ProxySettings(AcmeEmail: "{env.X}@example.com")).Ok);
        Assert.False(ConfigBuilder.Build(snap, new ProxySettings(AppUpstream: "unix//run/caddy/admin/admin.sock")).Ok);
        Assert.False(ConfigBuilder.Build(snap, new ProxySettings(AppUpstream: "{http.request.header.X}:80")).Ok);
        Assert.True(ConfigBuilder.Build(snap, new ProxySettings(AppUpstream: "app:8080")).Ok);
    }

    [Fact]
    public void A_plain_http_provider_address_is_only_allowed_in_the_development_setup_of_the_host()
    {
        var d = WildcardDomain();
        var snap = new Snapshot([Prov() with { Endpoint = "http://fake-dns:8053/" }], [d], [Proxy(d)]);
        var real = ConfigBuilder.Build(snap, new ProxySettings());
        Assert.False(real.Ok); Assert.Equal("provider.endpoint_insecure", real.Error!.Fields!.Single().Value);
        // what is stored in the database loosens nothing: only the development setup of the host does
        Assert.False(ConfigBuilder.Build(snap, new ProxySettings(AcmeIssuer: "internal")).Ok);
        Assert.False(ConfigBuilder.Build(snap, new ProxySettings(AcmeDirectory: "http://localhost:1/directory")).Ok);
        Assert.True(ConfigBuilder.Build(snap, new ProxySettings(DevSetup: true)).Ok);
        Assert.True(ConfigBuilder.Build(new Snapshot([Prov() with { Endpoint = "https://dns.example.com/api" }], [d], [Proxy(d)]), new ProxySettings()).Ok);
        Assert.False(ConfigBuilder.Build(new Snapshot([Prov() with { CustomerNumber = "{env.X}" }], [d], [Proxy(d)]), new ProxySettings()).Ok);
    }

    [Fact]
    public void A_stored_custom_route_is_judged_by_todays_rules_at_every_build()
    {
        var d = WildcardDomain();
        var old = JsonNode.Parse("""[{"handle":[{"handler":"file_server","root":"/srv"}]}]""");   // saved when the owner had opened file_server
        var route = Route(d, "c", "/", "custom") with { CustomText = "file_server", CustomAdapted = old };
        var snap = Snap([d], route);
        Assert.True(ConfigBuilder.Build(snap, new ProxySettings(CustomHandlers: ["file_server"])).Ok);
        var closed = ConfigBuilder.Build(snap, new ProxySettings());   // the name left the setting: the old text no longer builds
        Assert.False(closed.Ok); Assert.Equal("custom.handler", closed.Error!.Fields!.Single().Value);
        var lb = JsonNode.Parse("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"load_balancing":{"retry_match":[{"expression":"true"}]}}]}]""");
        Assert.False(ConfigBuilder.Build(Snap([d], route with { CustomAdapted = lb }), new ProxySettings()).Ok);   // a stricter rule reaches an old route
    }
}

public class GuardConfigTests
{
    private static System.Text.Json.Nodes.JsonNode Doc(ProxySettings s)
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var r = ConfigBuilder.Build(new Snapshot([], [d], []), s);
        Assert.True(r.Ok, r.Error?.Code); return System.Text.Json.Nodes.JsonNode.Parse(r.Value.Json)!;
    }
    private static System.Text.Json.Nodes.JsonNode First(System.Text.Json.Nodes.JsonNode doc) => doc["apps"]!["http"]!["servers"]!["main"]!["routes"]![0]!;
    private static System.Text.Json.Nodes.JsonNode Guard(System.Text.Json.Nodes.JsonNode doc) => First(doc)["handle"]!.AsArray()[^1]!;

    [Fact]
    public void The_guard_is_the_first_route_with_the_limits_the_allow_list_and_the_two_files()
    {
        var g = Guard(Doc(new ProxySettings(GuardRequests: 150, GuardWindow: "5m", GuardBurst: 35, GuardBlock: "1h", GuardAllowlist: ["203.0.113.5", "198.51.100.0/24"], GuardTrustedProxy: ["192.0.2.0/24"])));
        Assert.Equal("caddy_ui_guard", (string)g["handler"]!);
        Assert.Equal((150, "5m", 35, "1h"), ((int)g["requests"]!, (string)g["window"]!, (int)g["burst"]!, (string)g["block"]!));
        Assert.Equal(["203.0.113.5", "198.51.100.0/24"], g["allowlist"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal("/run/caddy/guard/blocklist.txt", (string)g["blocklist_file"]!); Assert.Equal("/run/caddy/guard/events.json", (string)g["event_log"]!);
        Assert.Null(Guard(Doc(new ProxySettings()))["allowlist"]);                      // no empty list in the document
        Assert.Null(First(Doc(new ProxySettings()))["terminal"]);                                      // it never ends the request: the other routes follow
    }

    [Fact]
    public void The_guard_can_be_switched_off_and_a_bad_address_list_is_refused()
    {
        // "off" keeps the handler (the block list and the allow-list live in it) and only raises the limit out of reach
        var off = Guard(Doc(new ProxySettings(GuardEnabled: false, GuardAllowlist: ["203.0.113.5"])));
        Assert.Equal("caddy_ui_guard", (string)off["handler"]!); Assert.Equal(ConfigBuilder.OffRequests, (int)off["requests"]!); Assert.Equal(0, (int)off["burst"]!);
        Assert.Equal(["203.0.113.5"], off["allowlist"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.NotNull(off["blocklist_file"]);
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        Assert.False(ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardAllowlist: ["{env.X}"])).Ok);
        Assert.False(ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardAllowlist: ["999.1.1.1"])).Ok);
    }

    [Fact]
    public void The_access_log_file_is_group_readable_so_that_the_app_can_read_it()
    {
        Assert.Equal("0640", (string)Doc(new ProxySettings())["logging"]!["logs"]!["access"]!["writer"]!["mode"]!);
    }

    [Theory]
    [InlineData("30s", "10m", false)] [InlineData("30s", "5m", true)] [InlineData("30s", "1m", true)] [InlineData("1m", "15m", true)] [InlineData("1m", "1h", false)] [InlineData("5m", "1h", true)] [InlineData("x", "1m", false)]
    public void A_block_may_last_at_most_twenty_windows(string window, string block, bool ok) => Assert.Equal(ok, Caddy.Protection.ProtectionSettings.PairOk(window, block));

    [Fact]
    public void The_limiter_cannot_be_set_below_its_floors_or_to_a_pair_that_escalates()
    {
        var d = new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        Assert.Equal("guard.floor", ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardRequests: 100)).Error!.Code);
        Assert.Equal("guard.floor", ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardBurst: 10)).Error!.Code);
        Assert.Equal("guard.pair", ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardWindow: "30s", GuardBlock: "1h")).Error!.Code);
        Assert.True(ConfigBuilder.Build(new Snapshot([], [d], []), new ProxySettings(GuardRequests: 120, GuardBurst: 30)).Ok);
        // the stored values are floored too, whatever the database holds
        Assert.Equal((120, 30), (ProxySettingRules.Read(new Dictionary<string, string> { ["guard.requests"] = "5", ["guard.burst"] = "0" }).GuardRequests, ProxySettingRules.Read(new Dictionary<string, string> { ["guard.requests"] = "5", ["guard.burst"] = "0" }).GuardBurst));
    }

    [Fact]
    public void With_front_proxies_named_the_server_believes_the_forwarded_address_only_from_them()
    {
        var server = Doc(new ProxySettings(GuardTrustedProxy: ["192.0.2.0/24"]))["apps"]!["http"]!["servers"]!["main"]!;
        Assert.Equal("static", (string)server["trusted_proxies"]!["source"]!);
        Assert.Equal(["192.0.2.0/24"], server["trusted_proxies"]!["ranges"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal(1, (int)server["trusted_proxies_strict"]!); Assert.Equal("X-Forwarded-For", (string)server["client_ip_headers"]![0]!);
        Assert.Null(Doc(new ProxySettings())["apps"]!["http"]!["servers"]!["main"]!["trusted_proxies"]);     // none named: the log's client is the peer, as before
    }
}
