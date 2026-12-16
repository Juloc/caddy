using System.Net;
using System.Text.Json;
using Caddy.Apps;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The pure rules of the first setup (ARCHITECTURE.md, section 16; TEST-01): the body of the door, the entry of install.json, the three states of a step, the variables of the first start and the boot configuration.</summary>
public sealed class SetupRuleTests
{
    private static SetupBody Body(string json) => JsonSerializer.Deserialize<SetupBody>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    private const string Netcup = """{"kind":"netcup","token":{"customer_number":"12345","api_key":"key-1","api_password":"pass-1"}}""";
    private const string One = """[{"label":"os","upstream":"julos:8080"}]""";

    private static string? Code(string json, bool dev = false) => SetupRules.Check(Body(json), dev).Error?.Code;

    [Fact]
    public void A_valid_names_body_is_taken_as_it_is()
    {
        var (plan, error) = SetupRules.Check(Body("""{"domain":"Example.COM","mode":"names","names":[{"label":"os","upstream":"julos:8080","protected":true},{"label":"app-2","upstream":"192.0.2.10:9000"}]}"""), false);
        Assert.Null(error);
        Assert.Equal(("example.com", "names", null), (plan!.Domain, plan.Mode, plan.Provider));
        Assert.Equal([("os", "julos", 8080, true), ("app-2", "192.0.2.10", 9000, false)], plan.Names.Select(n => (n.Label, n.UpstreamHost, n.UpstreamPort, n.Protected)));
    }

    [Theory]
    [InlineData("""{"domain":"nodot","mode":"names","names":[{"label":"os","upstream":"a:1"}]}""", "invalid_domain")]
    [InlineData("""{"domain":"","mode":"names","names":[{"label":"os","upstream":"a:1"}]}""", "invalid_domain")]
    [InlineData("""{"domain":"example.com","names":[{"label":"os","upstream":"a:1"}]}""", "invalid_mode")]
    [InlineData("""{"domain":"example.com","mode":"both","names":[{"label":"os","upstream":"a:1"}]}""", "invalid_mode")]
    [InlineData("""{"domain":"example.com","mode":"wildcard","names":[{"label":"os","upstream":"a:1"}]}""", "provider_required")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names"}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"a.b","upstream":"a:1"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"*","upstream":"a:1"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"OS","upstream":"a:1"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"os","upstream":"a"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"os","upstream":"a:0"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"os","upstream":"a:70000"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"os","upstream":"http://a:80"}]}""", "invalid_names")]
    [InlineData("""{"domain":"example.com","mode":"names","names":[{"label":"os","upstream":"a:1"},{"label":"os","upstream":"b:2"}]}""", "invalid_names")]
    public void A_body_that_is_not_valid_is_refused_with_its_code(string json, string code) => Assert.Equal(code, Code(json));

    [Fact]
    public void One_to_ten_names_and_no_more()
    {
        string Names(int n) => "[" + string.Join(",", Enumerable.Range(0, n).Select(i => $$"""{"label":"n{{i}}","upstream":"a:{{i + 1}}"}""")) + "]";
        Assert.Null(Code($$"""{"domain":"example.com","mode":"names","names":{{Names(10)}}}"""));
        Assert.Equal("invalid_names", Code($$"""{"domain":"example.com","mode":"names","names":{{Names(11)}}}"""));
    }

    [Theory]
    [InlineData("""{"kind":"cloudflare","token":{"api_token":"x"}}""", "provider_unsupported")]
    [InlineData("""{"kind":"desec","token":{"token":"x"}}""", "provider_unsupported")]
    [InlineData("""{"kind":"hetzner","token":{"token":"x"}}""", "provider_unsupported")]
    [InlineData("""{"kind":"ionos","token":{"token":"x"}}""", "provider_unsupported")]
    [InlineData("""{"kind":"route53","token":{}}""", "invalid_provider")]
    [InlineData("""{"token":{}}""", "invalid_provider")]
    [InlineData("""{"kind":"netcup"}""", "invalid_token")]
    [InlineData("""{"kind":"netcup","token":{"customer_number":"12a","api_key":"k","api_password":"p"}}""", "invalid_token")]
    [InlineData("""{"kind":"netcup","token":{"customer_number":"1","api_key":"","api_password":"p"}}""", "invalid_token")]
    [InlineData("""{"kind":"netcup","token":{"customer_number":"1","api_key":"k","api_password":"p","endpoint":"http://192.0.2.5/x"}}""", "invalid_token")]
    public void A_provider_must_be_known_supported_and_complete(string provider, string code)
    {
        Assert.Equal(code, Code($$"""{"domain":"example.com","mode":"wildcard","provider":{{provider}},"names":{{One}}}"""));
        // the same in names mode: a provider that is given is judged the same
        Assert.Equal(code, Code($$"""{"domain":"example.com","mode":"names","provider":{{provider}},"names":{{One}}}"""));
    }

    [Fact]
    public void Netcup_keys_are_taken_and_a_plain_http_endpoint_only_in_development()
    {
        var wildcard = SetupRules.Check(Body($$"""{"domain":"example.com","mode":"wildcard","provider":{{Netcup}},"names":{{One}}}"""), false).Plan!;
        Assert.Equal(("netcup", "12345", "key-1", "pass-1", ""), (wildcard.Provider!.Kind, wildcard.Provider.CustomerNumber, wildcard.Provider.ApiKey, wildcard.Provider.ApiPassword, wildcard.Provider.Endpoint));
        var http = """{"kind":"netcup","token":{"customer_number":"1","api_key":"k","api_password":"p","endpoint":"http://fake-dns:8053/x"}}""";
        Assert.Equal("invalid_token", Code($$"""{"domain":"example.com","mode":"wildcard","provider":{{http}},"names":{{One}}}""", dev: false));
        Assert.Null(Code($$"""{"domain":"example.com","mode":"wildcard","provider":{{http}},"names":{{One}}}""", dev: true));
    }

    [Fact]
    public void The_entry_of_install_json_is_a_name_and_a_key_hash_in_hex_or_base64()
    {
        var hash = AppKeys.Hash("a-made-up-key-for-the-test");
        JsonElement E(string json) => JsonDocument.Parse(json).RootElement;
        var hex = SetupRules.ParseEntry(E($$"""{"name":"julos-setup","key_hash":"{{Convert.ToHexStringLower(hash)}}"}"""));
        Assert.Equal("julos-setup", hex!.Value.Name);
        Assert.Equal(hash, hex.Value.KeyHash);
        Assert.Equal(hash, SetupRules.ParseEntry(E($$"""{"name":"x","key_hash":"{{Convert.ToHexString(hash)}}"}"""))!.Value.KeyHash);
        Assert.Equal(hash, SetupRules.ParseEntry(E($$"""{"name":"x","keyHash":"{{Convert.ToBase64String(hash)}}"}"""))!.Value.KeyHash);
        foreach (var bad in new[] { """{"name":"x"}""", """{"key_hash":"00"}""", """{"name":"X Y","key_hash":"%HASH%"}""", """{"name":"x","key_hash":"abc"}""", """{"name":"x","key_hash":"%HASH%","more":"1"}""", """{"name":1,"key_hash":"%HASH%"}""", "[]" })
            Assert.Null(SetupRules.ParseEntry(E(bad.Replace("%HASH%", Convert.ToHexStringLower(hash)))));
    }

    [Fact]
    public void The_key_id_of_a_setup_grant_is_ten_hex_digits_of_the_hash_so_the_door_can_name_it()
    {
        var id = SetupRules.KeyIdOf(AppKeys.Hash("k"));
        Assert.Equal(10, id.Length);
        Assert.All(id, c => Assert.True(char.IsAsciiHexDigitLower(c)));
    }

    private static readonly IPAddress S4 = IPAddress.Parse("192.0.2.10"), S6 = IPAddress.Parse("2001:db8::10");

    [Fact]
    public void A_name_is_waiting_seen_or_at_the_wrong_address()
    {
        Assert.Equal("waiting", SetupRules.Dns([], S4, S6));
        Assert.Equal("seen", SetupRules.Dns([S4], S4, null));
        Assert.Equal("seen", SetupRules.Dns([IPAddress.Parse("192.0.2.99"), S4], S4, S6));
        Assert.Equal("seen", SetupRules.Dns([S6], null, S6));
        Assert.Equal("wrong_address", SetupRules.Dns([IPAddress.Parse("192.0.2.99")], S4, S6));
        Assert.Equal("wrong_address", SetupRules.Dns([IPAddress.Parse("192.0.2.99")], S4, null));   // only IPv4 is looked at: the name has no IPv6
        // the server's address is not known: no claim either way
        Assert.Equal("waiting", SetupRules.Dns([IPAddress.Parse("192.0.2.99")], null, null));
        Assert.Equal("waiting", SetupRules.Dns([IPAddress.Parse("192.0.2.99"), IPAddress.Parse("2001:db8::99")], S4, null));
    }

    [Fact]
    public void A_certificate_is_issued_failed_since_the_start_or_waiting()
    {
        var start = DateTimeOffset.Parse("2026-12-16T10:00:00Z");
        var failed = new CertificateAttempt(start.AddMinutes(1), false, "no");
        Assert.Equal("issued", SetupRules.Cert(CertificateRules.Ok, null, start));
        Assert.Equal("issued", SetupRules.Cert(CertificateRules.Warning, failed, start));
        Assert.Equal("failed", SetupRules.Cert(CertificateRules.Missing, failed, start));
        Assert.Equal("waiting", SetupRules.Cert(CertificateRules.Missing, failed with { At = start.AddMinutes(-5) }, start));   // an old failure is not this setup's
        Assert.Equal("waiting", SetupRules.Cert(CertificateRules.Missing, new CertificateAttempt(start.AddMinutes(1), true, null), start));
        Assert.Equal("waiting", SetupRules.Cert(CertificateRules.Expired, null, start));
    }

    [Fact]
    public void The_variables_of_the_first_start_become_settings_and_a_bad_value_is_ignored()
    {
        var refused = new List<string>();
        var env = new Dictionary<string, string> { ["CADDY_BOOT_UPSTREAM"] = " julos:8080 ", ["CADDY_ACME_ISSUER"] = "INTERNAL" };
        var wanted = FirstStartSettings.Wanted(k => env.GetValueOrDefault(k), refused.Add);
        Assert.Equal([("proxy.bootUpstream", "\"julos:8080\""), ("acme.issuer", "\"internal\"")], wanted.Select(w => (w.Key, w.Json)));
        Assert.Empty(refused);
        Assert.Empty(FirstStartSettings.Wanted(_ => null, refused.Add));
        env = new() { ["CADDY_BOOT_UPSTREAM"] = "http://julos:8080", ["CADDY_ACME_ISSUER"] = "letsencrypt" };
        Assert.Empty(FirstStartSettings.Wanted(k => env.GetValueOrDefault(k), refused.Add));
        Assert.Equal(["CADDY_BOOT_UPSTREAM", "CADDY_ACME_ISSUER"], refused);
    }

    // ---------- the boot configuration

    private static readonly Snapshot Empty = new([], [], []);
    private static readonly DomainData Example = new(Guid.NewGuid(), "example.com", "single", true, "http", null, true);

    [Fact]
    public void Without_a_boot_upstream_the_document_is_what_it_was()
    {
        var json = ConfigBuilder.Build(Empty, new ProxySettings()).Value.Json;
        Assert.DoesNotContain("reverse_proxy", json);
        Assert.DoesNotContain("on_demand", json);
        Assert.Contains("Not found", json);
    }

    [Fact]
    public void While_no_domain_exists_a_visit_by_address_goes_to_the_boot_upstream_over_the_internal_issuer()
    {
        var json = ConfigBuilder.Build(Empty, new ProxySettings(BootUpstream: "julos:8080")).Value.Json;
        var doc = JsonDocument.Parse(json).RootElement.GetProperty("apps");
        var routes = doc.GetProperty("http").GetProperty("servers").GetProperty("main").GetProperty("routes");
        var last = routes[routes.GetArrayLength() - 1].GetProperty("handle")[0];
        Assert.Equal("reverse_proxy", last.GetProperty("handler").GetString());
        Assert.Equal("julos:8080", last.GetProperty("upstreams")[0].GetProperty("dial").GetString());
        var policy = doc.GetProperty("tls").GetProperty("automation").GetProperty("policies")[0];
        Assert.Equal("internal", policy.GetProperty("issuers")[0].GetProperty("module").GetString());
        Assert.True(policy.GetProperty("on_demand").GetBoolean());
        // a certificate on demand only after the app said yes: Caddy's permission of type http, at the app's alias on the internal network
        var permission = doc.GetProperty("tls").GetProperty("automation").GetProperty("on_demand").GetProperty("permission");
        Assert.Equal(("http", "http://caddy-app:8080/api/tls/ask"), (permission.GetProperty("module").GetString(), permission.GetProperty("endpoint").GetString()));
        // the main server listens on 443; Caddy's own redirect from port 80 to https stays (the document does not switch it off)
        Assert.DoesNotContain("\"automatic_https\":{\"disable\":true,\"", json[..json.IndexOf("\"canary\"", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Once_a_domain_exists_the_boot_upstream_is_gone_from_the_document()
    {
        var plain = ConfigBuilder.Build(new Snapshot([], [Example], []), new ProxySettings());
        var withBoot = ConfigBuilder.Build(new Snapshot([], [Example], []), new ProxySettings(BootUpstream: "julos:8080"));
        Assert.Equal(plain.Value.Digest, withBoot.Value.Digest);   // not a byte of it
        Assert.DoesNotContain("julos:8080", withBoot.Value.Json);
        // even a domain that is switched off counts: the owner has one
        var off = ConfigBuilder.Build(new Snapshot([], [Example with { Enabled = false }], []), new ProxySettings(BootUpstream: "julos:8080"));
        Assert.DoesNotContain("julos:8080", off.Value.Json);
    }

    [Fact]
    public void The_boot_upstream_is_a_setting_that_reads_back_and_a_bad_stored_value_reads_as_none()
    {
        Assert.Equal("julos:8080", ProxySettingRules.Read(new Dictionary<string, string> { ["proxy.bootUpstream"] = "\"julos:8080\"" }).BootUpstream);
        Assert.Null(ProxySettingRules.Read(new Dictionary<string, string> { ["proxy.bootUpstream"] = "\"a b\"" }).BootUpstream);
        Assert.Null(ProxySettingRules.Read(new Dictionary<string, string>()).BootUpstream);
    }

    // ---------- CADDY_BOOT_ROUTES

    [Fact]
    public void The_boot_routes_keep_the_good_entries_in_order_and_skip_the_bad_ones()
    {
        var skipped = new List<string>();
        var routes = SetupRules.ParseBootRoutes(" julos.local=julos:8080, caddy.julos.local=caddy-app:8080 ,docker.julos.local=docker-app:8080,Bad.local=a:1,nodot=a:1,x.local=a,y.local=a:0,z.local,julos.local=other:1,,w.local=http://a:1", skipped.Add);
        Assert.Equal([("julos.local", "julos:8080"), ("caddy.julos.local", "caddy-app:8080"), ("docker.julos.local", "docker-app:8080")], routes);
        Assert.Equal(["Bad.local", "nodot", "x.local", "y.local", "z.local", "julos.local", "w.local"], skipped);   // the host only, never an upstream
        Assert.Empty(SetupRules.ParseBootRoutes(null, skipped.Add));
        Assert.Equal(SetupRules.MaxBootRoutes, SetupRules.ParseBootRoutes(string.Join(",", Enumerable.Range(0, 30).Select(i => $"h{i}.julos.local=a:1")), _ => { }).Count);
    }

    [Fact]
    public void The_boot_routes_variable_becomes_one_setting_of_the_good_entries()
    {
        var refused = new List<string>();
        var env = new Dictionary<string, string> { ["CADDY_BOOT_ROUTES"] = "julos.local=julos:8080,bad,caddy.julos.local=caddy-app:8080" };
        var wanted = FirstStartSettings.Wanted(k => env.GetValueOrDefault(k), refused.Add);
        Assert.Equal(("proxy.bootRoutes", """["julos.local=julos:8080","caddy.julos.local=caddy-app:8080"]"""), (wanted[0].Key, wanted[0].Json));
        Assert.Single(refused);
        env["CADDY_BOOT_ROUTES"] = "bad,worse";
        Assert.Empty(FirstStartSettings.Wanted(k => env.GetValueOrDefault(k), _ => { }));
    }

    private static readonly DomainData Julos = new(Guid.NewGuid(), "julos.local", "single", true, "http", null, true);

    private static RouteData Route(string label, int port) => new(Guid.NewGuid(), Julos.Id, label, "/", "proxy", 0, true, "inherit", "julos", port, false, false, true, null, false, null, null, null, null);

    [Fact]
    public void A_local_domain_is_served_by_the_internal_issuer_and_the_catch_all_stays_while_only_local_domains_exist()
    {
        var data = new Snapshot([], [Julos], [Route("", 8080), Route("caddy", 8081)]);
        var json = ConfigBuilder.Build(data, new ProxySettings(BootUpstream: "julos:9000")).Value.Json;
        var doc = JsonDocument.Parse(json).RootElement.GetProperty("apps");
        var policies = doc.GetProperty("tls").GetProperty("automation").GetProperty("policies");
        Assert.Equal(["caddy.julos.local", "julos.local"], policies[0].GetProperty("subjects").EnumerateArray().Select(x => x.GetString()).Order());
        Assert.Equal("internal", policies[0].GetProperty("issuers")[0].GetProperty("module").GetString());
        Assert.True(policies[1].GetProperty("on_demand").GetBoolean());   // the catch-all for the bare address
        Assert.Contains("\"dial\":\"julos:9000\"", json);
        // with a domain of the owner's the catch-all is gone and the local names keep the internal issuer
        var real = ConfigBuilder.Build(new Snapshot([], [Julos, Example], data.Routes), new ProxySettings(BootUpstream: "julos:9000")).Value.Json;
        Assert.DoesNotContain("julos:9000", real);
        Assert.DoesNotContain("on_demand", real);
        Assert.DoesNotContain("permission", real);
        Assert.Contains("\"internal\"", real);
    }

    [Fact]
    public void A_domain_that_is_not_local_builds_as_before()
    {
        // a domain that is not .local builds exactly as before
        var data = new Snapshot([], [Example], []);
        Assert.DoesNotContain("internal", ConfigBuilder.Build(data, new ProxySettings()).Value.Json);
    }
}

/// <summary>The first apply for the boot configuration (section 16): once, only on a proxy nothing was applied to, and never with a domain of the owner's.</summary>
public sealed class BootApplyTests
{
    private readonly FakeGateway _gw = new();
    private readonly MemoryRevisions _rev = new();
    private readonly FakeData _data = new();

    private ProxyBackground Make() => new(new ApplyEngine(_gw, new FakeLock(), _data, _data, _data, _rev), Microsoft.Extensions.Logging.Abstractions.NullLogger<ProxyBackground>.Instance, _rev, null, _data, null, _data);

    [Fact]
    public async Task The_empty_tables_are_applied_once_with_the_boot_upstream()
    {
        _data.Settings = new ProxySettings(BootUpstream: "julos:8080");
        Assert.True(await Make().ApplyBootAsync(default));
        Assert.Contains("julos:8080", _gw.Running);
        Assert.False(await Make().ApplyBootAsync(default));   // something is live now
        Assert.Single(_gw.Loads);
    }

    [Fact]
    public async Task Nothing_is_applied_without_a_boot_upstream_or_with_a_domain_of_the_owners()
    {
        Assert.False(await Make().ApplyBootAsync(default));
        _data.Settings = new ProxySettings(BootUpstream: "julos:8080");
        _data.Data = new Snapshot([], [new DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true)], []);
        Assert.False(await Make().ApplyBootAsync(default));
        Assert.Empty(_gw.Loads);
    }

    [Fact]
    public async Task The_local_names_alone_are_applied_even_without_a_catch_all()
    {
        _data.Data = new Snapshot([], [new DomainData(Guid.NewGuid(), "julos.local", "single", true, "http", null, true)], []);
        Assert.True(await Make().ApplyBootAsync(default));
    }
}

public sealed class TlsAskTests
{
    private static readonly string[] Boot = ["julos.local=julos:8080", "caddy.julos.local=caddy-app:8080"];

    [Theory]
    [InlineData("192.0.2.10", true)]
    [InlineData("203.0.113.7", true)]
    [InlineData("2001:db8::10", true)]
    [InlineData("[2001:db8::10]", true)]
    [InlineData("::1", true)]
    [InlineData("julos.local", true)]
    [InlineData("Caddy.Julos.Local", true)]
    [InlineData("example.com", false)]
    [InlineData("evil.julos.local", false)]
    [InlineData("local", false)]
    [InlineData("1", false)]               // a number is no address here (the parser would read it as 0.0.0.1)
    [InlineData("192.0.2", false)]
    [InlineData("fe80::1%eth0", false)]
    [InlineData("192.0.2.0/24", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_an_address_or_a_boot_host_may_have_a_certificate_made_on_demand(string? name, bool allowed) => Assert.Equal(allowed, TlsAsk.Allowed(name, Boot));

    [Fact]
    public void Without_boot_routes_only_addresses_pass()
    {
        Assert.True(TlsAsk.Allowed("192.0.2.10", null));
        Assert.False(TlsAsk.Allowed("julos.local", null));
        Assert.False(TlsAsk.Allowed("julos.local", []));
    }

    [Fact]
    public void The_boot_routes_read_back_from_their_setting()
    {
        var s = ProxySettingRules.Read(new Dictionary<string, string> { ["proxy.bootRoutes"] = "[\"julos.local=julos:8080\"]" });
        Assert.Equal(["julos.local=julos:8080"], s.BootRoutes);
        Assert.Null(ProxySettingRules.Read(new Dictionary<string, string>()).BootRoutes);
    }
}
