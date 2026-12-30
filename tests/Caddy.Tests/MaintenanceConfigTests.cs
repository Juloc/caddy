using System.Text.Json.Nodes;
using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The wait page in the configuration and the pure rules of its mark (ARCHITECTURE.md, section 15; TEST-01): no clock, no database.</summary>
public sealed class MaintenanceConfigTests
{
    private static readonly Guid Dom = Guid.Parse("00000000-0000-7000-8000-0000000000d1");
    private static readonly ProxySettings Settings = new(AppUrl: "https://caddy.example.com");

    private static RouteData Proxy(int n, string label, bool mark = false, string? details = null, bool prot = false, bool home = false) =>
        new(Guid.Parse($"00000000-0000-7000-8000-00000000010{n}"), Dom, label, "/", "proxy", n, true, "inherit", "up" + n, 9000 + n, false, false, false, null, false, null, null, null, null,
            Protected: prot, HomeOnly: home, Maintenance: mark, MaintenanceDetails: details);

    private static Snapshot Snap(params RouteData[] routes) => new([], [new DomainData(Dom, "example.com", "single", true, "http", null, true)], routes);

    private static RouteData[] Usual(bool markFirst = false, string? details = null) =>
    [
        Proxy(1, "app", markFirst, details), Proxy(2, "other"), Proxy(3, "secret", prot: true), Proxy(4, "home", home: true),
        new(Guid.Parse("00000000-0000-7000-8000-000000000105"), Dom, "go", "/", "redirect", 5, true, "inherit", null, null, false, false, false, "https://example.org/{uri}", true, null, null, null, null),
        new(Guid.Parse("00000000-0000-7000-8000-000000000106"), Dom, "hi", "/", "answer", 6, true, "inherit", null, null, false, false, false, null, false, null, null, 200, "hello"),
    ];

    private static JsonObject Config(Snapshot data) => (JsonObject)JsonNode.Parse(ConfigBuilder.Build(data, Settings).Value.Json)!;
    private static JsonObject MainServer(JsonObject config) => (JsonObject)config["apps"]!["http"]!["servers"]!["main"]!;

    /// <summary>The digest of this fixture's document made by the code before the wait page existed (measured on the parent commit of this slice; since then the closed door of the ACME challenge is the one route more at the start, the logs are written without headers, and a host with a sign-in is cleaned of identity headers).</summary>
    private const string DigestBefore = "0b1f1a94a00ac7ba99f5b72c64cb67afd78a3c915e7ef28ba56429b011df531c";

    [Fact]
    public void Without_a_mark_the_document_is_byte_identical_to_the_one_before_the_wait_page()
    {
        var built = ConfigBuilder.Build(Snap(Usual()), Settings);
        Assert.True(built.Ok);
        Assert.True(DigestBefore == built.Value.Digest, built.Value.Digest);
        Assert.DoesNotContain("\"errors\"", built.Value.Json);
    }

    [Fact]
    public void A_marked_host_gets_an_errors_route_and_a_handle_response_and_no_other_host_does()
    {
        var plain = ConfigBuilder.Build(Snap(Usual()), Settings).Value;
        var marked = ConfigBuilder.Build(Snap(Usual(markFirst: true)), Settings).Value;
        Assert.NotEqual(plain.Digest, marked.Digest);
        var main = MainServer(JsonNode.Parse(marked.Json)!.AsObject());
        var errors = Assert.IsType<JsonArray>(main["errors"]!["routes"]);
        var one = Assert.IsType<JsonObject>(Assert.Single(errors));
        var match = one["match"]![0]!;
        Assert.Equal("app.example.com", (string)match["host"]![0]!);
        Assert.Equal(["502", "503", "504"], match["vars"]!["{http.error.status_code}"]!.AsArray().Select(x => (string)x!).ToArray());
        var answer = one["handle"]![0]!;
        Assert.Equal("static_response", (string)answer["handler"]!);
        Assert.Equal(503, (int)answer["status_code"]!);
        Assert.Equal("10", (string)answer["headers"]!["Retry-After"]![0]!);
        Assert.Equal("no-store", (string)answer["headers"]!["Cache-Control"]![0]!);
        Assert.Equal("text/html; charset=utf-8", (string)answer["headers"]!["Content-Type"]![0]!);

        // the routes of the server: only the marked host's reverse_proxy has handle_response (the gate's check of the protected route has its own, for 2xx)
        var routes = main["routes"]!.AsArray().OfType<JsonObject>().ToList();
        JsonObject Proxied(string host) => routes.Single(r => r["match"]?[0]?["host"]?[0]?.ToString() == host && r["handle"]!.AsArray().Any(IsUpstream))["handle"]!.AsArray().Single(IsUpstream)!.AsObject();
        static bool IsUpstream(JsonNode? h) => (string?)h?["handler"] == "reverse_proxy" && h["upstreams"]![0]!["dial"]!.ToString().StartsWith("up", StringComparison.Ordinal);
        var rp = Proxied("app.example.com");
        var hr = Assert.Single(rp["handle_response"]!.AsArray());
        Assert.Equal([502, 503, 504], hr!["match"]!["status_code"]!.AsArray().Select(x => (int)x!).ToArray());
        Assert.Equal(503, (int)hr["routes"]![0]!["handle"]![0]!["status_code"]!);
        Assert.Null(Proxied("other.example.com")["handle_response"]);
        Assert.Null(Proxied("home.example.com")["handle_response"]);
        Assert.Null(Proxied("secret.example.com")["handle_response"]);
        Assert.Contains("\"headers\":{\"response\":{\"delete\":[\"X-Caddy-Refused\"]}}", marked.Json);   // the marker is still taken out of an upstream's answer
    }

    [Fact]
    public void The_page_is_generic_small_and_without_outside_resources()
    {
        var page = ConfigBuilder.WaitPage(null);
        Assert.Contains("Update läuft, gleich wieder da.", page);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"10\">", page);
        Assert.Contains("prefers-color-scheme:dark", page);
        Assert.Contains("name=\"viewport\"", page);
        Assert.DoesNotContain("<a ", page);                       // no link without details
        Assert.DoesNotContain("http:", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https:", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", page);
        Assert.True(page.Length < 1500);
    }

    [Fact]
    public void Details_are_one_escaped_link_that_opens_without_a_referrer_and_braces_never_reach_caddys_placeholders()
    {
        var page = ConfigBuilder.WaitPage("https://progress.example.com/u?a=1&b=\"><i>{x}");
        Assert.Contains("<a href=\"https://progress.example.com/u?a=1&amp;b=&quot;&gt;&lt;i&gt;{x}\" rel=\"noopener noreferrer\" referrerpolicy=\"no-referrer\">Details</a>", page);
        Assert.DoesNotContain("<i>", page);
        var config = ConfigBuilder.Build(Snap(Usual(markFirst: true, details: "https://progress.example.com/{x}")), Settings).Value.Json;
        var body = (string)MainServer(JsonNode.Parse(config)!.AsObject())["errors"]!["routes"]![0]!["handle"]![0]!["body"]!;
        Assert.Contains("\\{x}", body);
        Assert.DoesNotContain("{", body.Replace("\\{", ""));      // every "{" of the body, the CSS included, is escaped
    }

    [Fact]
    public void The_errors_routes_are_sorted_and_two_routes_of_one_host_make_one_page()
    {
        var a = Proxy(1, "zeta", true); var b = Proxy(2, "alpha", true); var c = Proxy(3, "alpha", true) with { PathPrefix = "/x" };
        var errors = MainServer(Config(Snap(a, b, c)))["errors"]!["routes"]!.AsArray();
        Assert.Equal(["alpha.example.com", "zeta.example.com"], errors.Select(e => (string)e!["match"]![0]!["host"]![0]!).ToArray());
    }

    [Fact]
    public void An_owners_preview_and_apply_do_not_disagree_over_a_mark()
    {
        var without = ConfigBuilder.Build(Snap(Usual()), Settings).Value.Digest;
        Assert.Equal(without, ConfigBuilder.ExpectDigest(Snap(Usual(markFirst: true, details: "https://p.example.com/")), Settings, "fallback"));
        Assert.Equal("fallback", ConfigBuilder.ExpectDigest(Snap(Usual()), Settings, "fallback"));
    }

    [Fact]
    public void A_mark_alone_is_no_change_of_the_route_and_back_to_a_revision_keeps_the_marks_of_now()
    {
        Assert.Empty(Changes.Compute(Snap(Usual()), Snap(Usual(markFirst: true, details: "https://p.example.com/"))));
        var now = Snap(Usual(markFirst: true, details: "https://p.example.com/"));
        var back = ProxyStore.BackTo(now, Snap(Usual()), new HashSet<Guid>()).Value;
        Assert.True(back.Routes.Single(r => r.Label == "app").Maintenance);
        Assert.Equal("https://p.example.com/", back.Routes.Single(r => r.Label == "app").MaintenanceDetails);
        // a mark in an old revision never comes back
        var cleared = ProxyStore.BackTo(Snap(Usual()), Snap(Usual(markFirst: true)), new HashSet<Guid>()).Value;
        Assert.DoesNotContain(cleared.Routes, r => r.Maintenance);
    }

    // ---------- the rules of the mark

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-16T10:00:00Z");

    [Theory]
    [InlineData(null, 15)]
    [InlineData("2026-12-16T10:05:00Z", 5)]
    [InlineData("2026-12-16T10:30:00Z", 30)]
    [InlineData("2026-12-16T10:31:00Z", 30)]
    [InlineData("2027-01-01T00:00:00Z", 30)]
    [InlineData("2026-12-16T12:05:00+02:00", 5)]
    [InlineData("2026-12-16T10:20:00", 20)]       // no zone: UTC
    public void The_end_of_the_mark_defaults_to_fifteen_minutes_and_is_capped_at_thirty(string? raw, int minutes) =>
        Assert.Equal(Now.AddMinutes(minutes), MaintenanceRules.Until(raw, Now));

    [Theory]
    [InlineData("2026-12-16T10:00:00Z")]
    [InlineData("2026-12-16T09:59:59Z")]
    [InlineData("yesterday")]
    [InlineData("")]
    public void A_time_that_is_not_ahead_or_not_a_time_is_refused(string raw) => Assert.Null(MaintenanceRules.Until(raw, Now));

    [Fact]
    public void The_label_is_cut_at_sixty_characters_and_has_no_control_characters()
    {
        Assert.Null(MaintenanceRules.Label(null)); Assert.Null(MaintenanceRules.Label("  \n ")); Assert.Equal("Todo", MaintenanceRules.Label("Todo"));
        Assert.Equal(60, MaintenanceRules.Label(new string('a', 200))!.Length);
        Assert.Equal("a b", MaintenanceRules.Label("a\nb"));
        Assert.Equal(59, MaintenanceRules.Label(new string('a', 59) + "\U0001F600\U0001F600")!.Length);   // never half a surrogate pair
    }

    private static readonly string[] Served = ["app.example.com", "progress.example.com", "*.wild.example.com", "example.org"];

    [Theory]
    [InlineData("https://progress.example.com/job/7?x=1", "https://progress.example.com/job/7?x=1")]
    [InlineData("https://PROGRESS.example.com", "https://progress.example.com/")]
    [InlineData("https://a.wild.example.com/p", "https://a.wild.example.com/p")]
    [InlineData("https://example.org/", "https://example.org/")]
    [InlineData("http://progress.example.com/", null)]                 // not https
    [InlineData("https://unknown.example.com/", null)]                 // a host Caddy does not serve
    [InlineData("https://a.b.wild.example.com/", null)]                // a wildcard covers one label
    [InlineData("https://progress.example.com:8443/", null)]           // not the usual port
    [InlineData("https://user:pw@progress.example.com/", null)]
    [InlineData("//progress.example.com/", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://progress.example.com/a b", null)]
    [InlineData("progress.example.com", null)]
    [InlineData("", null)]
    public void Details_are_an_https_address_on_a_host_caddy_serves(string raw, string? expected)
    {
        Assert.Equal(expected, MaintenanceRules.Details(raw, Served, out var given));
        Assert.True(given);
    }

    [Fact]
    public void Details_missing_are_fine_and_too_long_are_not()
    {
        Assert.Null(MaintenanceRules.Details(null, Served, out var given)); Assert.False(given);
        Assert.Null(MaintenanceRules.Details("https://progress.example.com/" + new string('a', 300), Served, out _));
    }
}
