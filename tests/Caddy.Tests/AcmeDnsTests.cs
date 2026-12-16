using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The door the proxy's module "caddyapp" calls to set and remove an ACME DNS-01 record (ARCHITECTURE.md, section 5): the token, what a call may be, what a removal may take, the cap, and the document the builder writes for it.
/// All tokens, names and values are made up.
/// </summary>
public sealed class AcmeDnsTests
{
    private static readonly Guid Provider = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), NetcupProvider = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly Guid Wild = Guid.Parse("00000000-0000-7000-8000-0000000000b1"), Sub = Guid.Parse("00000000-0000-7000-8000-0000000000b2"), Plain = Guid.Parse("00000000-0000-7000-8000-0000000000b3"), OnNetcup = Guid.Parse("00000000-0000-7000-8000-0000000000b4"), Off = Guid.Parse("00000000-0000-7000-8000-0000000000b5");
    private const string Apex = "_acme-challenge.example.com", SubName = "_acme-challenge.www.os.example.com";
    private const string ValueA = "aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcde", ValueB = "ZyXwVuTsRqPoNmLkJiHgFeDcBa9876543210-_ZYXWV";
    private static int _n;

    private sealed class Clock(DateTimeOffset start) : TimeProvider { public DateTimeOffset Now = start; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Snap(Snapshot data) : ISnapshotSource { public Snapshot Data = data; public Task<Snapshot> ReadAsync(CancellationToken ct) => Task.FromResult(Data); }

    private static RouteData Route(DomainData d, string label) =>
        new(Guid.Parse($"00000000-0000-7000-8000-{++_n:000000000000}"), d.Id, label, "/", "proxy", 0, true, "inherit", "upstream-a", 9000, false, false, false, null, false, null, null, null, null);

    private static readonly DomainData WildDomain = new(Wild, "example.com", "wildcard", true, "dns", Provider, true);
    // a domain that lies inside the zone of example.com: its records are the parent's
    private static readonly DomainData SubDomain = new(Sub, "os.example.com", "single", true, "dns", Provider, true);
    private static readonly DomainData HttpDomain = new(Plain, "example.org", "single", true, "http", null, true);
    private static readonly DomainData NetcupDomain = new(OnNetcup, "example.net", "wildcard", true, "dns", NetcupProvider, true);
    private static readonly DomainData SwitchedOff = new(Off, "example.info", "wildcard", true, "dns", Provider, false);

    private static Snapshot Data() => new(
        [new(Provider, "cloudflare", "main", "", "", true), new(NetcupProvider, "netcup", "old", "12345", "", true)],
        [WildDomain, SubDomain, HttpDomain, NetcupDomain, SwitchedOff],
        [Route(WildDomain, "app"), Route(SubDomain, "www"), Route(HttpDomain, "www"), Route(NetcupDomain, "app")]);

    private sealed class Kit
    {
        public readonly FakeDns Dns = new() { Zone = [new("1", "@", "A", null, "203.0.113.200"), new("2", "_acme-challenge", "TXT", null, "someone-elses-value")] };
        public readonly Clock Time = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        public readonly List<Guid> Asked = [];
        public string? PurposeSeen;
        public readonly AcmeDnsService Service;
        public Kit(Snapshot? data = null)
        {
            var snapshot = new Snap(data ?? Data());
            Service = new AcmeDnsService(snapshot, (id, ct) =>
            {
                Asked.Add(id);
                var d = snapshot.Data.Domains.First(x => x.Id == id);
                return Task.FromResult<Result<(DnsAccount, DomainData)>>((new DnsAccount(d.DnsProviderId ?? Guid.Empty, "12345", "", "key", "pass", false), d));
            }, Dns, Time);
            Dns.OnList = () => { PurposeSeen = ProviderCallLog.Purpose.Value; return Task.CompletedTask; };
        }
        public Task<Result> Set(string? name, string? value = ValueA, string? type = "TXT") => Service.SetAsync(new AcmeDnsCall(name, type, value), default);
        public Task<Result> Remove(string? name, string? value = ValueA, string? type = "TXT") => Service.RemoveAsync(new AcmeDnsCall(name, type, value), default);
    }

    // ---------- the token

    [Fact]
    public void The_token_is_64_hex_characters_from_32_random_bytes_and_every_start_makes_a_new_one()
    {
        var a = new AcmeDnsToken(); var b = new AcmeDnsToken();
        Assert.Matches("^[0-9a-f]{64}$", a.Value);
        Assert.NotEqual(a.Value, b.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer ")]
    [InlineData("Bearer wrong-made-up-token")]
    [InlineData("Basic YTpi")]
    [InlineData("made-up-token-without-the-scheme")]
    public void A_missing_or_wrong_token_is_refused(string? header)
    {
        Assert.False(new AcmeDnsToken().Matches(header));
    }

    [Fact]
    public void The_right_token_passes_and_a_token_with_a_character_more_or_less_does_not()
    {
        var t = new AcmeDnsToken();
        Assert.True(t.Matches("Bearer " + t.Value));
        Assert.True(t.Matches("bearer " + t.Value));
        Assert.False(t.Matches("Bearer " + t.Value + "0"));
        Assert.False(t.Matches("Bearer " + t.Value[..^1]));
        Assert.False(t.Matches("Bearer " + new AcmeDnsToken().Value));
        Assert.False(t.Matches("Bearer " + new string('a', 5000)));
    }

    [Fact]
    public void The_token_file_is_written_like_the_other_secrets_and_replaced_at_the_next_start()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caddy-acme-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new AcmeDnsToken(); first.Write(dir);
            var path = Path.Combine(dir, AcmeDnsRules.TokenFile);
            Assert.Equal(first.Value, File.ReadAllText(path));
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupRead, File.GetUnixFileMode(path));   // 0440, as the files of SecretFiles
            var second = new AcmeDnsToken(); second.Write(dir);
            Assert.Equal(second.Value, File.ReadAllText(path));
            Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ---------- what a call may be

    [Theory]
    [InlineData("_acme-challenge.example.com", "example.com")]
    [InlineData("_ACME-Challenge.App.Example.com.", "app.example.com")]
    [InlineData("_acme-challenge.a-b.os.example.com", "a-b.os.example.com")]
    [InlineData("acme-challenge.example.com", null)]
    [InlineData("_acme-challenge", null)]
    [InlineData("_acme-challenge.", null)]
    [InlineData("x._acme-challenge.example.com", null)]
    [InlineData("_acme-challenge._acme-challenge.example.com", null)]
    [InlineData("_acme-challenge.*.example.com", null)]
    [InlineData("_acme-challenge.example.com/x", null)]
    [InlineData("_acme-challenge.example com", null)]
    [InlineData("_acme-challenge.localhost", null)]
    [InlineData("_acme-challenge.com", null)]
    [InlineData(null, null)]
    public void Only_the_challenge_name_of_a_name_is_taken(string? name, string? target)
    {
        Assert.Equal(target, AcmeDnsRules.TargetOf(name));
    }

    [Theory]
    [InlineData(ValueA, true)]
    [InlineData("short", false)]
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcdef", false)]   // 44
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcd=", false)]    // padding
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abc d", false)]
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abc\"d", false)]
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789+/abcde", false)]    // base64, not base64url
    [InlineData(null, false)]
    public void Only_a_value_of_the_acme_shape_is_taken(string? value, bool ok)
    {
        Assert.Equal(ok, AcmeDnsRules.ValidValue(value));
    }

    [Fact]
    public async Task A_challenge_of_a_managed_name_is_set_at_the_provider_through_the_account_of_its_domain()
    {
        var k = new Kit();
        var r = await k.Set(Apex);
        Assert.True(r.Ok, r.Error?.Code);
        var op = Assert.Single(k.Dns.Sent);
        Assert.Equal(RecordOpKind.Create, op.Kind);
        Assert.Equal(new DnsRecord(null, "_acme-challenge", "TXT", null, ValueA), op.After! with { Id = null });
        Assert.Equal([Wild], k.Asked);
        Assert.Equal("acme", k.PurposeSeen);   // the call is made as "acme": the provider call log says so
    }

    [Fact]
    public async Task The_wildcard_and_the_apex_ask_at_the_same_name_and_both_values_are_kept()
    {
        var k = new Kit();
        Assert.True((await k.Set("_acme-challenge.example.com", ValueA)).Ok);   // "*.example.com" asks here, so does "example.com" of the plan (CoverApex)
        Assert.True((await k.Set("_acme-challenge.example.com", ValueB)).Ok);
        Assert.Equal(["_acme-challenge", "_acme-challenge"], k.Dns.Sent.Select(o => o.After!.Name));
        Assert.Contains(k.Dns.Zone, z => z.Name == "_acme-challenge" && z.Destination == ValueA);
        Assert.Contains(k.Dns.Zone, z => z.Name == "_acme-challenge" && z.Destination == ValueB);
    }

    [Fact]
    public async Task A_name_under_another_domain_of_the_app_is_set_in_the_zone_above_it()
    {
        var k = new Kit();
        Assert.True((await k.Set(SubName)).Ok);
        Assert.Equal([Wild], k.Asked);                                                                 // the account of example.com, where the records are
        Assert.Equal("_acme-challenge.www.os", k.Dns.Sent.Single().After!.Name);
    }

    [Fact]
    public async Task The_same_call_twice_writes_once()
    {
        var k = new Kit();
        Assert.True((await k.Set(Apex)).Ok);
        Assert.True((await k.Set(Apex)).Ok);
        Assert.Single(k.Dns.Sent);
    }

    [Fact]
    public async Task The_call_purpose_is_put_back_after_the_call()
    {
        var k = new Kit();
        ProviderCallLog.Purpose.Value = "records";
        try { await k.Set(Apex); Assert.Equal("records", ProviderCallLog.Purpose.Value); }
        finally { ProviderCallLog.Purpose.Value = null; }
    }

    [Theory]
    [InlineData("_acme-challenge.app.example.com", "A")]
    [InlineData("_acme-challenge.app.example.com", "CNAME")]
    [InlineData("_acme-challenge.app.example.com", "")]
    [InlineData("_acme-challenge.app.example.com", null)]
    public async Task A_record_that_is_not_TXT_is_refused(string name, string? type)
    {
        var k = new Kit();
        Assert.Equal("acme.invalid", (await k.Set(name, type: type)).Error?.Code);
        Assert.Equal("acme.invalid", (await k.Remove(name, type: type)).Error?.Code);
        Assert.Equal(0, k.Dns.Lists + k.Dns.Updates);
    }

    [Theory]
    [InlineData("app.example.com")]                       // no prefix
    [InlineData("_acme.app.example.com")]
    [InlineData("www._acme-challenge.example.com")]       // the prefix is not first
    [InlineData("_acme-challenge")]
    [InlineData("_acme-challenge.")]
    [InlineData("_acme-challenge.*.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_name_that_is_not_exactly_the_challenge_name_is_refused(string? name)
    {
        var k = new Kit();
        Assert.Equal("acme.invalid", (await k.Set(name)).Error?.Code);
        Assert.Equal(0, k.Dns.Lists + k.Dns.Updates);
    }

    [Theory]
    [InlineData("_acme-challenge.example.org")]           // a domain proven over http: no DNS challenge
    [InlineData("_acme-challenge.www.example.org")]
    [InlineData("_acme-challenge.app.example.net")]       // Netcup keeps its own module, this door never touches it
    [InlineData("_acme-challenge.example.net")]
    [InlineData("_acme-challenge.example.info")]          // a switched-off domain
    [InlineData("_acme-challenge.other.example.com")]     // a name no route and no plan asks a certificate for
    [InlineData("_acme-challenge.app.example.com")]       // covered by the wildcard: asked at the name of the wildcard
    [InlineData("_acme-challenge.deep.app.example.com")]  // the wildcard covers one label
    [InlineData("_acme-challenge.example.io")]            // a domain this app does not manage
    [InlineData("_acme-challenge.evil.example")]
    public async Task A_name_the_proxy_gets_no_certificate_for_through_a_provider_of_the_app_is_refused(string name)
    {
        var k = new Kit();
        var r = await k.Set(name);
        Assert.Equal("acme.not_managed", r.Error?.Code);
        Assert.Empty(k.Asked);
        Assert.Equal(0, k.Dns.Lists + k.Dns.Updates);
    }

    [Fact]
    public async Task A_single_certificate_asks_only_for_the_names_of_its_routes()
    {
        var single = WildDomain with { CertPlan = "single" };   // no wildcard: the apex has no certificate unless a route names it
        var k = new Kit(new Snapshot(Data().Providers, [single], [Route(single, "app")]));
        Assert.True((await k.Set("_acme-challenge.app.example.com")).Ok);
        Assert.Equal("acme.not_managed", (await k.Set(Apex)).Error?.Code);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcdef")]
    [InlineData("aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789_-abcd=")]
    [InlineData("hello world, this is not a digest at all!!!!!")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_value_that_is_not_an_acme_value_is_refused(string? value)
    {
        var k = new Kit();
        Assert.Equal("acme.invalid", (await k.Set(Apex, value)).Error?.Code);
        Assert.Equal(0, k.Dns.Lists + k.Dns.Updates);
    }

    // ---------- the removal

    [Fact]
    public async Task A_value_that_was_set_here_is_removed_and_only_that_one()
    {
        var k = new Kit();
        await k.Set("_acme-challenge.example.com", ValueA); await k.Set("_acme-challenge.example.com", ValueB);
        var r = await k.Remove("_acme-challenge.example.com", ValueA);
        Assert.True(r.Ok, r.Error?.Code);
        Assert.DoesNotContain(k.Dns.Zone, z => z.Destination == ValueA);
        Assert.Contains(k.Dns.Zone, z => z.Destination == ValueB);                  // the other value of the same name stays
        Assert.Contains(k.Dns.Zone, z => z.Destination == "someone-elses-value");   // a record of the zone that this door never set stays
        Assert.Equal("acme", k.PurposeSeen);
    }

    [Fact]
    public async Task A_value_this_door_did_not_set_is_not_removed_even_when_it_is_in_the_zone()
    {
        var k = new Kit();
        k.Dns.Zone.Add(new("9", "_acme-challenge", "TXT", null, ValueA));            // a record that came from elsewhere, with a value of the right shape
        var r = await k.Remove("_acme-challenge.example.com", ValueA);
        Assert.Equal("acme.not_set", r.Error?.Code);
        Assert.Equal(0, k.Dns.Updates);
        Assert.Contains(k.Dns.Zone, z => z.Id == "9");
    }

    [Fact]
    public async Task A_removal_of_a_value_set_at_another_name_is_refused()
    {
        var k = new Kit();
        await k.Set(SubName, ValueA);
        Assert.Equal("acme.not_set", (await k.Remove(Apex, ValueA)).Error?.Code);
        Assert.Equal("acme.not_set", (await k.Remove(Apex, ValueB)).Error?.Code);
    }

    [Fact]
    public async Task A_removal_is_only_for_a_name_the_proxy_still_asks_for_and_is_done_once()
    {
        var k = new Kit();
        await k.Set(Apex);
        Assert.True((await k.Remove(Apex)).Ok);
        Assert.Equal("acme.not_set", (await k.Remove(Apex)).Error?.Code);   // forgotten after the removal
        Assert.Equal("acme.invalid", (await k.Remove(Apex, "short")).Error?.Code);
    }

    [Fact]
    public async Task A_record_that_is_already_gone_makes_the_removal_succeed()
    {
        var k = new Kit();
        await k.Set(Apex);
        k.Dns.Zone.RemoveAll(z => z.Destination == ValueA);
        Assert.True((await k.Remove(Apex)).Ok);
    }

    [Fact]
    public async Task A_removal_finds_the_record_when_the_provider_hands_the_value_back_in_quotes()
    {
        var k = new Kit();
        await k.Set(Apex);
        var at = k.Dns.Zone.FindIndex(z => z.Destination == ValueA);
        k.Dns.Zone[at] = k.Dns.Zone[at] with { Destination = "\"" + ValueA + "\"" };
        Assert.True((await k.Remove(Apex)).Ok);
        Assert.DoesNotContain(k.Dns.Zone, z => z.Name == "_acme-challenge.app");
    }

    [Fact]
    public async Task A_provider_that_does_not_keep_the_record_or_fails_is_an_error_and_the_account_failure_is_passed_on()
    {
        var dropped = new Kit(); dropped.Dns.DropWrites = true;
        Assert.Equal("dns.provider_error", (await dropped.Set(Apex)).Error?.Code);
        var down = new Kit(); down.Dns.Failure = new Error(ErrorKind.Failed, "dns.unreachable", "x");
        Assert.Equal("dns.unreachable", (await down.Set(Apex)).Error?.Code);
        var keeps = new Kit(); await keeps.Set(Apex); keeps.Dns.RefuseDeletes = true;
        Assert.Equal("dns.provider_error", (await keeps.Remove(Apex)).Error?.Code);
        Assert.Contains(keeps.Dns.Zone, z => z.Destination == ValueA);
        keeps.Dns.RefuseDeletes = false;
        Assert.True((await keeps.Remove(Apex)).Ok);   // it is still known as set here: the next try removes it
    }

    // ---------- the cap

    [Fact]
    public async Task The_cap_stops_the_calls_of_an_hour_and_opens_again_when_the_hour_is_over()
    {
        var k = new Kit();
        for (var i = 0; i < AcmeDnsService.PerHour; i++) Assert.True((await k.Set(Apex)).Ok);
        var over = await k.Set(Apex);
        Assert.Equal(ErrorKind.TooMany, over.Error!.Kind);
        Assert.InRange(over.Error.RetryAfter, 1, 3600);
        Assert.Equal(ErrorKind.TooMany, (await k.Remove(Apex)).Error!.Kind);
        k.Time.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(ErrorKind.TooMany, (await k.Set(Apex)).Error!.Kind);
        k.Time.Now += TimeSpan.FromMinutes(2);
        Assert.True((await k.Set(Apex)).Ok);
    }

    [Fact]
    public async Task A_refused_call_counts_against_the_cap_too()
    {
        var k = new Kit();
        for (var i = 0; i < AcmeDnsService.PerHour; i++) Assert.Equal("acme.invalid", (await k.Set(Apex, "bad")).Error?.Code);
        Assert.Equal(ErrorKind.TooMany, (await k.Set(Apex)).Error!.Kind);
    }

    // ---------- the document

    private static JsonObject Challenge(Snapshot s, ProxySettings? settings = null)
    {
        var built = ConfigBuilder.Build(s, settings ?? new ProxySettings());
        Assert.True(built.Ok, built.Error?.Code);
        return (JsonObject)JsonNode.Parse(built.Value.Json)!["apps"]!["tls"]!["automation"]!["policies"]![0]!["issuers"]![0]!["challenges"]!["dns"]!;
    }

    private static Snapshot One(string kind) => new([new(Provider, kind, "main", kind == "netcup" ? "12345" : "", "", true)], [WildDomain], [Route(WildDomain, "app")]);

    [Fact]
    public void Netcup_gets_its_own_module_with_the_placeholders_exactly_as_before()
    {
        var c = Challenge(One("netcup"));
        const string expected = """{"propagation_delay":"10m","propagation_timeout":"15m","provider":{"api_key":"{env.DNSP_PID_KEY}","api_password":"{env.DNSP_PID_PASS}","customer_number":"12345","name":"netcup"}}""";
        Assert.Equal(expected.Replace("PID", Provider.ToString("N")), c.ToJsonString());
        var dev = Challenge(One("netcup"), new ProxySettings(AcmeDirectory: "https://acme.test/dir"));
        Assert.Equal("""{"provider":{"api_key":"{env.DNSP_PID_KEY}","api_password":"{env.DNSP_PID_PASS}","customer_number":"12345","name":"netcup"}}""".Replace("PID", Provider.ToString("N")), dev.ToJsonString());
    }

    [Fact]
    public void A_netcup_only_document_has_no_door_to_close_and_stays_as_it_was()
    {
        var json = ConfigBuilder.Build(One("netcup"), new ProxySettings()).Value.Json;
        Assert.DoesNotContain("/api/acme", json);
    }

    [Theory]
    [InlineData("cloudflare")]
    [InlineData("desec")]
    [InlineData("hetzner")]
    [InlineData("ionos")]
    public void Every_other_kind_gets_the_caddyapp_module_and_no_key_or_secret_in_the_document(string kind)
    {
        var snapshot = One(kind) with { Providers = [new(Provider, kind, "main", "", "https://dns.example.com/api", true)] };
        var json = ConfigBuilder.Build(snapshot, new ProxySettings()).Value.Json;
        var c = Challenge(snapshot);
        Assert.Equal("""{"propagation_delay":"20s","propagation_timeout":"3m","provider":{"endpoint":"http://caddy-app:8080/api/acme/dns","name":"caddyapp","secret_directory":"/run/caddy/secrets"}}""", c.ToJsonString());
        foreach (var word in new[] { "api_key", "api_password", "customer_number", "DNSP_", "99999", "dns.example.com", "token\"" }) Assert.DoesNotContain(word, json);
        Assert.DoesNotContain(kind, c.ToJsonString());
    }

    [Fact]
    public void The_endpoint_follows_the_address_of_the_app_and_a_development_authority_gets_no_wait()
    {
        var c = Challenge(One("hetzner"), new ProxySettings(AppUpstream: "app.internal:9090", ProxySecretDirectory: "/run/other", AcmeDirectory: "https://acme.test/dir"));
        Assert.Equal("""{"provider":{"endpoint":"http://app.internal:9090/api/acme/dns","name":"caddyapp","secret_directory":"/run/other"}}""", c.ToJsonString());
    }

    [Fact]
    public void The_proxy_answers_404_for_the_door_on_every_host_only_when_a_provider_needs_it()
    {
        var routes = (JsonArray)JsonNode.Parse(ConfigBuilder.Build(One("hetzner"), new ProxySettings()).Value.Json)!["apps"]!["http"]!["servers"]!["main"]!["routes"]!;
        var closed = routes.Single(r => r!["match"]?[0]?["path"]?.AsArray().Any(p => (string?)p == "/api/acme/*") == true)!;
        Assert.Equal(["/api/acme", "/api/acme/*"], closed["match"]![0]!["path"]!.AsArray().Select(p => (string)p!).ToArray());
        Assert.Null(closed["match"]![0]!["host"]);                        // every host
        Assert.Equal(404, (int)closed["handle"]![0]!["status_code"]!);
        Assert.True((bool)closed["terminal"]!);
    }

    [Fact]
    public void The_names_that_go_through_the_app_are_those_of_a_dns_domain_with_a_provider_other_than_netcup()
    {
        var names = ConfigBuilder.AppDnsNames(Data()).Select(x => $"{x.Domain.Name}|{x.Name}").Order().ToArray();
        Assert.Equal(["example.com|example.com", "os.example.com|www.os.example.com"], names);   // "*.example.com" asks at "example.com"
    }

    [Fact]
    public void The_keys_of_a_provider_other_than_netcup_never_get_to_the_folder_the_proxy_reads()
    {
        // SecretFiles writes the files of the providers a domain uses: only Netcup's (the checks of the files themselves are in SecretFilesTests)
        var source = File.ReadAllText(Path.Combine(Root(), "src", "Caddy", "Logic", "Proxy", "SecretFiles.cs"));
        Assert.Contains("p.Kind == ConfigBuilder.NetcupKind", source);
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Caddy.slnx"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("the root of the repository was not found");
    }

    // ---------- the door of the real app

    private static HttpRequestMessage Call(HttpMethod method, string? token, string json)
    {
        var request = new HttpRequestMessage(method, AcmeDnsRules.Path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    [Fact]
    public async Task The_door_of_the_app_refuses_a_call_without_the_token_or_with_a_wrong_one_and_answers_the_right_one()
    {
        await using var kit = await AppKit.StartAsync(background: false, configure: b => b.Configuration["CADDY_DNS_CHECK"] = "off");
        var token = kit.App.Services.GetRequiredService<AcmeDnsToken>().Value;
        var body = $$"""{"name":"{{Apex}}","type":"TXT","value":"{{ValueA}}"}""";
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(method, null, body))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(method, "wrong-made-up-token", body))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(Call(method, token + "0", body))).StatusCode);
        }
        // the right token reaches the service: no domain here, so it says so; a body that is no call is a 400; and no other address or method lives under the door
        var refused = await kit.Client.SendAsync(Call(HttpMethod.Post, token, body));
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        Assert.Contains("acme.not_managed", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Call(HttpMethod.Post, token, "not json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await kit.Client.SendAsync(Call(HttpMethod.Post, token, body.Replace("TXT", "A")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(Call(HttpMethod.Delete, token, body))).StatusCode);
        foreach (var other in new[] { "/api/acme", "/api/acme/other", "/api/acme/dns/x" })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, other); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var status = (await kit.Client.SendAsync(request)).StatusCode;
            Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, other + " " + status);
        }
    }
}
