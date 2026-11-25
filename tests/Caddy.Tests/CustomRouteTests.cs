using System.Text.Json.Nodes;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>
/// The check of a custom route (TEST-01), with the shapes Caddy's adapter really returned (recorded by dev/confirm.sh): what leaves the route is refused,
/// what is usual passes and is embedded as data.
/// </summary>
public class CustomRouteTests
{
    // /adapt of the wrap: server -> route -> subroute -> route -> subroute, whose "routes" hold the text's routes
    private static JsonNode Doc(string? innerRoutes, string extraServerJson = "", string extraAppsJson = "", string extraRootJson = "")
    {
        var inner = innerRoutes is null ? "" : ",\"routes\":" + innerRoutes;
        return JsonNode.Parse("{" + extraRootJson + "\"apps\":{\"http\":{\"servers\":{\"srv0\":{\"listen\":[\":443\"]," + extraServerJson +
            "\"routes\":[{\"match\":[{\"host\":[\"route.invalid\"]}],\"handle\":[{\"handler\":\"subroute\",\"routes\":[{\"handle\":[{\"handler\":\"subroute\"" + inner + "}]}]}],\"terminal\":true}]}}}" + extraAppsJson + "}}")!;
    }

    private static readonly JsonNode Empty = Doc(null);
    private static string Rp(string dial) => """[{"handle":[{"handler":"headers","response":{"set":{"X-Test":["1"]}}},{"handler":"reverse_proxy","upstreams":[{"dial":"DIAL"}]}]}]""".Replace("DIAL", dial);
    private static void Ok(JsonNode real, string[]? extra = null) => Assert.True(CustomRoutes.Inspect(Empty, real, extra ?? []).Ok);
    private static string Code(JsonNode real, string[]? extra = null) { var r = CustomRoutes.Inspect(Empty, real, extra ?? []); Assert.False(r.Ok); return r.Error!.Code; }

    [Fact]
    public void A_plain_text_passes_and_its_routes_are_what_gets_embedded()
    {
        var r = CustomRoutes.Inspect(Empty, Doc(Rp("upstream-a:9000")), []);
        Assert.True(r.Ok);
        Assert.Equal("headers", (string)r.Value[0]!["handle"]![0]!["handler"]!);
        Assert.Equal("upstream-a:9000", (string)r.Value[0]!["handle"]![1]!["upstreams"]![0]!["dial"]!);
    }

    [Theory]
    [InlineData("\"logs\":{\"default_logger_name\":\"x\"},")]
    [InlineData("\"tls_connection_policies\":[{}],")]
    [InlineData("\"automatic_https\":{\"disable\":true},")]
    [InlineData("\"strict_sni_host\":false,")]
    [InlineData("\"max_header_bytes\":1,")]
    public void Any_other_key_of_the_server_rejects_the_text(string extra) =>
        Assert.Equal("custom.outside", Code(Doc(Rp("a:1"), extraServerJson: extra)));

    [Theory]
    [InlineData(",\"tls\":{\"automation\":{}}")]
    [InlineData(",\"pki\":{}")]
    [InlineData(",\"http_extra\":{}")]
    public void Another_app_rejects_the_text(string extra) => Assert.Equal("custom.outside", Code(Doc(Rp("a:1"), extraAppsJson: extra)));

    [Fact]
    public void A_second_site_a_second_listener_or_a_second_route_rejects_the_text()
    {
        var two = JsonNode.Parse("""{"apps":{"http":{"servers":{"srv0":{"listen":[":443"],"routes":[]},"srv1":{"listen":[":443"],"routes":[]}}}}}""")!;
        Assert.Equal("custom.outside", Code(two));
        var secondRoute = Doc(Rp("a:1"));
        secondRoute["apps"]!["http"]!["servers"]!["srv0"]!["routes"]!.AsArray().Add(JsonNode.Parse("""{"handle":[{"handler":"static_response","body":"y"}]}"""));
        Assert.Equal("custom.outside", Code(secondRoute));
        Assert.Equal("custom.outside", Code(Doc(Rp("a:1"), extraRootJson: "\"admin\":{\"listen\":\"x\"},")));
        Assert.Equal("custom.outside", Code(JsonNode.Parse("{}")!));
    }

    [Fact]
    public void A_handler_off_the_list_is_refused_at_every_depth_unless_the_owner_adds_it()
    {
        var top = Doc("""[{"handle":[{"handler":"file_server"}]}]""");
        Assert.Equal("custom.handler", Code(top));
        Ok(top, ["file_server"]);
        var nested = Doc("""[{"handle":[{"handler":"subroute","routes":[{"handle":[{"handler":"templates"}]}]}]}]""");
        Assert.Equal("custom.handler", Code(nested));
        var inResponse = Doc("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"handle_response":[{"match":{"status_code":[2]},"routes":[{"handle":[{"handler":"file_server"}]}]}]}]}]""");
        Assert.Equal("custom.handler", Code(inResponse));
        Ok(Doc("""[{"handle":[{"handler":"error","status_code":418}]},{"handle":[{"handler":"encode"},{"handler":"rewrite","uri":"/x"},{"handler":"vars"},{"handler":"request_body"},{"handler":"static_response","body":"x"}]}]"""));
    }

    [Fact]
    public void The_forward_auth_shape_that_caddy_makes_passes()
    {
        Ok(Doc("""[{"handle":[{"handler":"subroute","routes":[{"handle":[{"handle_response":[{"match":{"status_code":[2]},"routes":[{"handle":[{"handler":"vars"}]},{"handle":[{"handler":"headers","request":{"delete":["Remote-User"]}}]}]}],"handler":"reverse_proxy","rewrite":{"method":"GET","uri":"/api/gate/check"},"upstreams":[{"dial":"app:8080"}]}]}]}]}]"""));
    }

    [Theory]
    [InlineData("""[{"match":[{"file":{"try_files":["/etc/passwd"]}}],"handle":[{"handler":"vars"}]}]""", "file")]
    [InlineData("""[{"match":[{"expression":"true"}],"handle":[{"handler":"vars"}]}]""", "expression")]
    [InlineData("""[{"match":[{"not":[{"file":{}}]}],"handle":[{"handler":"vars"}]}]""", "file")]
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"handle_response":[{"match":{"expression":"x"},"routes":[]}]}]}]""", "expression")]
    public void A_matcher_off_the_list_is_refused_the_file_matcher_included(string routes, string detail)
    {
        var r = CustomRoutes.Inspect(Empty, Doc(routes), []);
        Assert.False(r.Ok); Assert.Equal("custom.matcher", r.Error!.Code); Assert.Equal(detail, r.Error.Message);
    }

    [Fact]
    public void The_usual_matchers_pass_including_not_and_nested_sets()
    {
        Ok(Doc("""[{"match":[{"path":["/a/*"],"method":["GET"],"not":[{"header":{"X-A":["1"]}},{"remote_ip":{"ranges":["192.0.2.0/24"]}}]},{"query":{"a":["1"]}}],"handle":[{"handler":"vars"}]}]"""));
    }

    [Theory]
    [InlineData("unix//run/caddy-admin/admin.sock")] [InlineData("unix+h2c//x")] [InlineData("/run/x.sock")] [InlineData("http://a:1")] [InlineData("{http.request.header.X-Up}:80")] [InlineData("fd/3")] [InlineData("a b:80")] [InlineData("a/b:80")]
    public void An_upstream_that_is_not_host_and_port_is_refused_most_of_all_a_unix_socket(string dial) =>
        Assert.Equal("custom.upstream", Code(Doc(Rp(dial))));

    [Theory]
    [InlineData("a:9000")] [InlineData("upstream-a:9000")] [InlineData("192.0.2.5:80")] [InlineData("[::1]:80")] [InlineData("tcp/host:80")] [InlineData("host")]
    public void A_host_and_port_pass(string dial) => Ok(Doc(Rp(dial)));

    [Fact]
    public void Only_the_http_transport_passes_and_dynamic_upstreams_are_refused()
    {
        Ok(Doc("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"transport":{"protocol":"http","tls":{}}}]}]"""));
        Assert.Equal("custom.transport", Code(Doc("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"transport":{"protocol":"fastcgi"}}]}]""")));
        Assert.Equal("custom.upstream", Code(Doc("""[{"handle":[{"handler":"reverse_proxy","dynamic_upstreams":{"source":"srv"}}]}]""")));
    }

    [Fact]
    public void A_placeholder_that_reads_the_environment_or_a_file_in_the_adapted_result_is_refused()
    {
        Assert.Equal("custom.placeholder", Code(Doc("""[{"handle":[{"handler":"static_response","body":"{env.SECRET}"}]}]""")));
        Assert.Equal("custom.placeholder", Code(Doc("""[{"handle":[{"handler":"headers","response":{"set":{"X-A":["x{file.secret}y"]}}}]}]""")));
        Ok(Doc("""[{"handle":[{"handler":"headers","response":{"set":{"X-A":["{http.request.host}"]}}}]}]"""));
    }

    [Theory]
    [InlineData("import /etc/hostname")] [InlineData("  import snippet")] [InlineData("respond ok\nimport x")] [InlineData("route { import x }")] [InlineData("IMPORT x")]
    [InlineData("\"import\" /etc/hostname")] [InlineData("`import` /etc/hostname")] [InlineData("'import' x")] [InlineData("import\\\n/etc/hostname")] [InlineData("route {\n\"import\" x\n}")] [InlineData("header X-A import")] [InlineData("respond /etc/import.txt")]
    public void Import_is_refused_before_the_adapter_is_asked(string text) => Assert.Equal("custom.import", CustomRoutes.Refuse(text)!.Code);

    [Theory]
    [InlineData("respond \"{$HOME}\"")] [InlineData("respond {$HOME:default}")] [InlineData("respond {env.HOME}")] [InlineData("respond {ENV.HOME}")] [InlineData("respond {file.secret}")] [InlineData("respond { env.X }")]
    public void Environment_and_file_placeholders_are_refused_before_the_adapter_is_asked(string text) => Assert.Equal("custom.placeholder", CustomRoutes.Refuse(text)!.Code);

    [Theory]
    [InlineData("respond a\\\nb")] [InlineData("imp\\\nort x")] [InlineData("respond a\\\r\nb")]
    public void A_line_that_ends_in_a_backslash_is_refused(string text) => Assert.Equal("custom.continuation", CustomRoutes.Refuse(text)!.Code);

    [Fact]
    public void An_ordinary_text_is_not_refused_by_text()
    {
        Assert.Null(CustomRoutes.Refuse("header X-A yes\nreverse_proxy upstream-a:9000\nrespond \"{http.request.host}\""));   
        Assert.Equal("custom.empty", CustomRoutes.Refuse("  ")!.Code);
        Assert.Equal("custom.too_long", CustomRoutes.Refuse(new string('a', 16385))!.Code);
        Assert.Equal("custom.control", CustomRoutes.Refuse("respond \u0000")!.Code);
    }

    [Fact]
    public void The_wrap_is_a_one_site_mini_caddyfile_with_a_fixed_host()
    {
        var w = CustomRoutes.Wrap("respond ok");
        Assert.StartsWith("https://route.invalid {\n\troute {\n", w);
        Assert.EndsWith("\n\t}\n}\n", w);
    }

    [Theory]
    // lb_retry_match becomes load_balancing.retry_match: a CEL expression there can read a file or the environment through ph(req, "file.…"), a yes/no oracle on secrets
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"load_balancing":{"retry_match":[{"expression":"ph(req, 'file./run/caddy-ui-secrets/GATE_SECRET') == 'x'"}]}}]}]""", "reverse_proxy: load_balancing")]
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"load_balancing":{"retry_match":[{"file":{"try_files":["/etc/passwd"]}}]}}]}]""", "reverse_proxy: load_balancing")]
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"health_checks":{"active":{"uri":"/x"}}}]}]""", "reverse_proxy: health_checks")]
    [InlineData("""[{"handle":[{"handler":"headers","response":{"require":{"status_code":[200]}}}]}]""", "headers.response: require")]
    [InlineData("""[{"handle":[{"handler":"encode","match":{"status_code":[200]}}]}]""", "encode: match")]
    [InlineData("""[{"handle":[{"handler":"static_response","body":"x","unknown_key":1}]}]""", "static_response: unknown_key")]
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"transport":{"protocol":"http","tls":{"root_ca_pem_files":["/etc/passwd"]}}}]}]""", "transport.tls: root_ca_pem_files")]
    [InlineData("""[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"a:1"}],"transport":{"protocol":"http","forward_proxy_url":"http://x"}}]}]""", "transport: forward_proxy_url")]
    [InlineData("""[{"handle":[{"handler":"subroute","routes":[],"errors":{"routes":[{"handle":[{"handler":"vars"}],"x":1}]}}]}]""", "route: x")]
    [InlineData("""[{"foo":1,"handle":[{"handler":"vars"}]}]""", "route: foo")]
    public void A_key_that_nobody_listed_is_refused_at_every_place(string routes, string detail)
    {
        var r = CustomRoutes.Inspect(Empty, Doc(routes), []);
        Assert.False(r.Ok); Assert.Equal("custom.key", r.Error!.Code); Assert.Equal(detail, r.Error.Message);
    }

    [Fact]
    public void A_handler_the_owner_added_is_not_restricted_by_keys_but_still_by_name()
    {
        var routes = Doc("""[{"handle":[{"handler":"file_server","root":"/srv"}]}]""");
        Assert.Equal("custom.handler", Code(routes));
        Ok(routes, ["file_server"]);
    }

    [Fact]
    public void A_route_level_match_must_be_a_list_of_matcher_sets()
    {
        Assert.False(CustomRoutes.Inspect(Empty, Doc("""[{"match":{"path":["/a"]},"handle":[{"handler":"vars"}]}]"""), []).Ok);
    }
}
