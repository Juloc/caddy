using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Caddy.Dns;

namespace Caddy.Tests;

/// <summary>A stand-in for a provider's server: it answers by method and path and writes down every request it got (method, path, body, the two auth headers).</summary>
internal sealed class StubProvider : HttpMessageHandler
{
    public sealed record Seen(string Method, string Path, string Body, string? Authorization, string? ApiKey);
    public sealed record Rule(string Method, string PathStart, int Status, string Body, string? Link = null);

    public List<Seen> Requests { get; } = [];
    private readonly List<Rule> _rules = [];

    public StubProvider On(string method, string pathStart, string body, int status = 200, string? link = null) { _rules.Add(new(method, pathStart, status, body, link)); return this; }

    public Func<bool, HttpClient> Factory => _ => new HttpClient(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var path = request.RequestUri!.PathAndQuery;
        Requests.Add(new(request.Method.Method, path, body, request.Headers.Authorization?.ToString(), request.Headers.TryGetValues("X-API-Key", out var k) ? k.Single() : null));
        var rule = _rules.FirstOrDefault(r => r.Method == request.Method.Method && path.StartsWith(r.PathStart, StringComparison.Ordinal));
        var res = new HttpResponseMessage((HttpStatusCode)(rule?.Status ?? 404)) { Content = new StringContent(rule?.Body ?? "{}", Encoding.UTF8, "application/json") };
        if (rule?.Link is { } link) res.Headers.TryAddWithoutValidation("Link", link);
        return res;
    }

    public Seen Only(string method) => Requests.Single(r => r.Method == method);
    public Seen[] All(string method) => [.. Requests.Where(r => r.Method == method)];
}

/// <summary>The clients of the token providers against a stub (TEST-01): the zone lookup, the list as DnsRecord, the requests of a create, an update and a delete (method, path, body, auth header), an rrset keeps its other values, and an error never carries the token.</summary>
public class TokenProviderTests
{
    private const string Token = "tok-made-up-1234567890";
    private static DnsAccount Account(string kind, string endpoint = "") => new(Guid.NewGuid(), "", endpoint, Token, "", false, kind);
    private static DnsRecord Rec(string? id, string name, string type, string dest, int? prio = null) => new(id, name, type, prio, dest);
    private static JsonNode Json(string s) => JsonNode.Parse(s)!;

    // ---------- Cloudflare

    private const string CfZones = """{"success":true,"result":[{"id":"zone1","name":"example.com"}]}""";

    [Fact]
    public async Task Cloudflare_finds_the_zone_by_name_with_a_bearer_token()
    {
        var stub = new StubProvider().On("GET", "/client/v4/zones?", CfZones);
        var zone = await new CloudflareClient(stub.Factory).ZoneAsync(Account("cloudflare"), "example.com", default);
        Assert.True(zone.Ok); Assert.Equal("example.com", zone.Value.Name);
        var seen = stub.Only("GET");
        Assert.Equal("/client/v4/zones?per_page=5&name=example.com", seen.Path);
        Assert.Equal("Bearer " + Token, seen.Authorization);
    }

    [Fact]
    public async Task Cloudflare_says_zone_not_found_when_the_name_is_not_in_the_account()
    {
        var stub = new StubProvider().On("GET", "/client/v4/zones?", """{"success":true,"result":[]}""");
        Assert.Equal("dns.zone_not_found", (await new CloudflareClient(stub.Factory).ZoneAsync(Account("cloudflare"), "example.com", default)).Error!.Code);
    }

    [Fact]
    public async Task Cloudflare_lists_records_with_relative_names_and_the_page_after_the_first()
    {
        var stub = new StubProvider().On("GET", "/client/v4/zones?", CfZones)
            .On("GET", "/client/v4/zones/zone1/dns_records?per_page=1000&page=1", """{"success":true,"result_info":{"total_pages":2},"result":[{"id":"r1","name":"example.com","type":"A","content":"192.0.2.10","ttl":1,"proxied":true},{"id":"r2","name":"app.example.com","type":"CNAME","content":"example.net"}]}""")
            .On("GET", "/client/v4/zones/zone1/dns_records?per_page=1000&page=2", """{"success":true,"result_info":{"total_pages":2},"result":[{"id":"r3","name":"example.com","type":"MX","content":"mail.example.net","priority":10},{"id":"r4","name":"_dmarc.example.com","type":"TXT","content":"\"v=DMARC1; p=none\""}]}""");
        var list = await new CloudflareClient(stub.Factory).RecordsAsync(Account("cloudflare"), "example.com", default);
        Assert.Equal([Rec("r1", "@", "A", "192.0.2.10"), Rec("r2", "app", "CNAME", "example.net"), Rec("r3", "@", "MX", "mail.example.net", 10), Rec("r4", "_dmarc", "TXT", "v=DMARC1; p=none")], list.Value);
    }

    [Fact]
    public async Task Cloudflare_create_update_and_delete_are_a_post_a_patch_and_a_delete_of_the_one_record()
    {
        var stub = new StubProvider().On("GET", "/client/v4/zones?", CfZones).On("GET", "/client/v4/zones/zone1/dns_records", """{"success":true,"result":[]}""")
            .On("POST", "/client/v4/zones/zone1/dns_records", """{"success":true,"result":{"id":"n1"}}""").On("PATCH", "/client/v4/zones/zone1/dns_records/r2", """{"success":true,"result":{}}""").On("DELETE", "/client/v4/zones/zone1/dns_records/r3", """{"success":true,"result":{"id":"r3"}}""");
        var ops = new[]
        {
            new RecordOp(RecordOpKind.Create, null, Rec(null, "blog", "A", "192.0.2.20")),
            new RecordOp(RecordOpKind.Update, Rec("r2", "app", "A", "192.0.2.1"), Rec("r2", "app", "A", "192.0.2.2")),
            new RecordOp(RecordOpKind.Delete, Rec("r3", "@", "TXT", "x"), null),
        };
        var done = await new CloudflareClient(stub.Factory).UpdateAsync(Account("cloudflare"), "example.com", ops, default);
        Assert.True(done.Ok);
        var post = stub.Only("POST"); Assert.Equal("Bearer " + Token, post.Authorization);
        Assert.Equal(Json("""{"type":"A","name":"blog.example.com","content":"192.0.2.20","ttl":1}""").ToJsonString(), Json(post.Body).ToJsonString());
        var patch = stub.Only("PATCH");                                                                        // a PATCH, so what the app does not show (proxied, comment) stays
        Assert.Equal(Json("""{"type":"A","name":"app.example.com","content":"192.0.2.2"}""").ToJsonString(), Json(patch.Body).ToJsonString());
        Assert.Equal("", stub.Only("DELETE").Body);
    }

    [Theory]
    [InlineData(403, "dns.login_failed")]
    [InlineData(429, "dns.rate_limited")]
    [InlineData(500, "dns.provider_error")]
    public async Task Cloudflare_errors_are_codes_and_never_carry_the_token(int status, string code)
    {
        var stub = new StubProvider().On("GET", "/client/v4/zones?", $$"""{"success":false,"errors":[{"code":10000,"message":"bad token {{Token}}"}]}""", status);
        var r = await new CloudflareClient(stub.Factory).ZoneAsync(Account("cloudflare"), "example.com", default);
        Assert.Equal(code, r.Error!.Code); NoToken(r.Error);
    }

    private static void NoToken(Base.Core.Error e) { Assert.DoesNotContain(Token, e.Code); Assert.DoesNotContain(Token, e.Message); Assert.DoesNotContain(Token, e.ToString()); }

    // ---------- deSEC

    [Fact]
    public async Task Desec_checks_the_domain_with_a_token_header_and_says_zone_not_found_for_a_404()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/", """{"name":"example.com"}""");
        Assert.True((await new DesecClient(stub.Factory).ZoneAsync(Account("desec"), "example.com", default)).Ok);
        Assert.Equal("Token " + Token, stub.Only("GET").Authorization);
        var missing = new StubProvider();
        Assert.Equal("dns.zone_not_found", (await new DesecClient(missing.Factory).ZoneAsync(Account("desec"), "example.com", default)).Error!.Code);
    }

    private const string DesecLive = """
        [{"subname":"","type":"A","ttl":3600,"records":["192.0.2.10","192.0.2.11"]},{"subname":"www","type":"CNAME","ttl":3600,"records":["example.com."]},
         {"subname":"","type":"MX","ttl":3600,"records":["10 mail.example.net."]},{"subname":"_dmarc","type":"TXT","ttl":3600,"records":["\"v=DMARC1; p=none\""]}]
        """;

    [Fact]
    public async Task Desec_lists_every_value_of_every_rrset_as_one_record_and_follows_the_cursor_of_the_link_header()
    {
        var stub = new StubProvider()
            .On("GET", "/api/v1/domains/example.com/rrsets/?cursor=next-1", """[{"subname":"www","type":"CNAME","ttl":3600,"records":["example.com."]}]""")
            .On("GET", "/api/v1/domains/example.com/rrsets/?cursor=", """[{"subname":"","type":"A","ttl":3600,"records":["192.0.2.10","192.0.2.11"]}]""", link: "<https://other.example.net/api/v1/domains/example.com/rrsets/?cursor=next-1>; rel=\"next\"");
        var list = await new DesecClient(stub.Factory).RecordsAsync(Account("desec"), "example.com", default);
        Assert.Equal(["@/A/192.0.2.10", "@/A/192.0.2.11", "www/CNAME/example.com."], list.Value.Select(r => r.Id));
        Assert.Equal(["@", "@", "www"], list.Value.Select(r => r.Name)); Assert.Equal("example.com", list.Value[2].Destination);
        Assert.All(stub.Requests, r => Assert.StartsWith("/api/v1/domains/example.com/rrsets/", r.Path));        // only the cursor of the Link header is used, never its address
    }

    [Fact]
    public async Task Desec_maps_an_mx_and_a_quoted_txt_to_priority_and_plain_text()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive);
        var list = (await new DesecClient(stub.Factory).RecordsAsync(Account("desec"), "example.com", default)).Value;
        Assert.Contains(Rec("@/MX/10 mail.example.net.", "@", "MX", "mail.example.net", 10), list);
        Assert.Contains(list, r => r.Name == "_dmarc" && r.Destination == "v=DMARC1; p=none");
    }

    [Fact]
    public async Task Desec_a_create_in_an_existing_rrset_sends_the_whole_set_so_the_other_values_stay()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive).On("PATCH", "/api/v1/domains/example.com/rrsets/", "[]");
        await new DesecClient(stub.Factory).UpdateAsync(Account("desec"), "example.com", [new RecordOp(RecordOpKind.Create, null, Rec(null, "@", "A", "192.0.2.12"))], default);
        var patch = stub.Only("PATCH");
        Assert.Equal("Token " + Token, patch.Authorization);
        Assert.Equal(Json("""[{"subname":"","type":"A","records":["192.0.2.10","192.0.2.11","192.0.2.12"]}]""").ToJsonString(), Json(patch.Body).ToJsonString());   // no ttl: the set exists
    }

    [Fact]
    public async Task Desec_a_create_of_a_new_rrset_carries_a_ttl_and_a_txt_is_quoted()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive).On("PATCH", "/api/v1/domains/example.com/rrsets/", "[]");
        await new DesecClient(stub.Factory).UpdateAsync(Account("desec"), "example.com", [new RecordOp(RecordOpKind.Create, null, Rec(null, "_caddy-write-test", "TXT", "caddy \"x\""))], default);
        Assert.Equal(Json("""[{"subname":"_caddy-write-test","type":"TXT","records":["\"caddy \\\"x\\\"\""],"ttl":3600}]""").ToJsonString(), Json(stub.Only("PATCH").Body).ToJsonString());
    }

    [Fact]
    public async Task Desec_an_update_changes_one_value_and_a_delete_of_one_value_leaves_the_other()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive).On("PATCH", "/api/v1/domains/example.com/rrsets/", "[]");
        var ops = new[]
        {
            new RecordOp(RecordOpKind.Update, Rec("@/A/192.0.2.10", "@", "A", "192.0.2.10"), Rec("@/A/192.0.2.10", "@", "A", "192.0.2.99")),
            new RecordOp(RecordOpKind.Delete, Rec("@/A/192.0.2.11", "@", "A", "192.0.2.11"), null),
        };
        await new DesecClient(stub.Factory).UpdateAsync(Account("desec"), "example.com", ops, default);
        Assert.Equal(Json("""[{"subname":"","type":"A","records":["192.0.2.99"]}]""").ToJsonString(), Json(stub.Only("PATCH").Body).ToJsonString());
    }

    [Fact]
    public async Task Desec_taking_out_the_last_value_sends_no_records_which_deletes_the_set()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive).On("PATCH", "/api/v1/domains/example.com/rrsets/", "[]");
        await new DesecClient(stub.Factory).UpdateAsync(Account("desec"), "example.com", [new RecordOp(RecordOpKind.Delete, Rec("www/CNAME/example.com.", "www", "CNAME", "example.com"), null)], default);
        Assert.Equal(Json("""[{"subname":"www","type":"CNAME","records":[]}]""").ToJsonString(), Json(stub.Only("PATCH").Body).ToJsonString());
    }

    [Fact]
    public async Task Desec_an_update_of_a_value_that_is_no_longer_there_is_a_conflict_and_sends_nothing()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", DesecLive);
        var r = await new DesecClient(stub.Factory).UpdateAsync(Account("desec"), "example.com", [new RecordOp(RecordOpKind.Update, Rec("x", "@", "A", "192.0.2.50"), Rec("x", "@", "A", "192.0.2.51"))], default);
        Assert.Equal("dns.changed_elsewhere", r.Error!.Code);
        Assert.Empty(stub.All("PATCH"));
    }

    [Fact]
    public async Task Desec_an_error_is_a_code_without_the_token()
    {
        var stub = new StubProvider().On("GET", "/api/v1/domains/example.com/rrsets/", $$"""{"detail":"Invalid token {{Token}}"}""", 401);
        var r = await new DesecClient(stub.Factory).RecordsAsync(Account("desec"), "example.com", default);
        Assert.Equal("dns.login_failed", r.Error!.Code); NoToken(r.Error);
    }

    // ---------- Hetzner

    private const string HzLive = """
        {"rrsets":[{"name":"@","type":"A","ttl":300,"records":[{"value":"192.0.2.10","comment":"main"},{"value":"192.0.2.11"}]},{"name":"www","type":"CNAME","ttl":null,"records":[{"value":"example.com."}]},
                   {"name":"@","type":"TXT","ttl":300,"records":[{"value":"\"v=spf1 -all\""}]}],"meta":{"pagination":{"page":1,"next_page":null}}}
        """;

    [Fact]
    public async Task Hetzner_looks_up_the_zone_by_name_and_reads_its_ttl()
    {
        var stub = new StubProvider().On("GET", "/v1/zones/example.com", """{"zone":{"id":42,"name":"example.com","ttl":3600}}""");
        var zone = await new HetznerClient(stub.Factory).ZoneAsync(Account("hetzner"), "example.com", default);
        Assert.Equal(3600, zone.Value.Ttl);
        Assert.Equal("Bearer " + Token, stub.Only("GET").Authorization);
        Assert.Equal("dns.zone_not_found", (await new HetznerClient(new StubProvider().Factory).ZoneAsync(Account("hetzner"), "example.com", default)).Error!.Code);
    }

    [Fact]
    public async Task Hetzner_lists_the_rrsets_page_by_page_as_records_with_relative_names()
    {
        var stub = new StubProvider()
            .On("GET", "/v1/zones/example.com/rrsets?per_page=50&page=2", """{"rrsets":[{"name":"www","type":"CNAME","ttl":300,"records":[{"value":"example.com."}]}],"meta":{"pagination":{"next_page":null}}}""")
            .On("GET", "/v1/zones/example.com/rrsets?per_page=50&page=1", """{"rrsets":[{"name":"@","type":"TXT","ttl":300,"records":[{"value":"\"v=spf1 -all\""}]}],"meta":{"pagination":{"next_page":2}}}""");
        var list = (await new HetznerClient(stub.Factory).RecordsAsync(Account("hetzner"), "example.com", default)).Value;
        Assert.Equal([Rec("@/TXT/\"v=spf1 -all\"", "@", "TXT", "v=spf1 -all"), Rec("www/CNAME/example.com.", "www", "CNAME", "example.com")], list);
    }

    [Fact]
    public async Task Hetzner_a_create_in_an_existing_rrset_writes_the_whole_set_with_the_comments_of_the_others()
    {
        var stub = new StubProvider().On("GET", "/v1/zones/example.com/rrsets?", HzLive).On("POST", "/v1/zones/example.com/rrsets/@/A/actions/set_records", """{"action":{"id":1,"status":"running"}}""");
        await new HetznerClient(stub.Factory).UpdateAsync(Account("hetzner"), "example.com", [new RecordOp(RecordOpKind.Create, null, Rec(null, "@", "A", "192.0.2.12"))], default);
        var post = stub.Only("POST");
        Assert.Equal("Bearer " + Token, post.Authorization);
        Assert.Equal(Json("""{"records":[{"value":"192.0.2.10","comment":"main"},{"value":"192.0.2.11"},{"value":"192.0.2.12"}]}""").ToJsonString(), Json(post.Body).ToJsonString());
    }

    [Fact]
    public async Task Hetzner_a_new_name_is_a_new_rrset_and_the_last_value_taken_out_deletes_the_set()
    {
        var stub = new StubProvider().On("GET", "/v1/zones/example.com/rrsets?", HzLive).On("POST", "/v1/zones/example.com/rrsets", "{}").On("DELETE", "/v1/zones/example.com/rrsets/www/CNAME", "{}");
        var ops = new[]
        {
            new RecordOp(RecordOpKind.Create, null, Rec(null, "blog", "TXT", "hello")),
            new RecordOp(RecordOpKind.Delete, Rec("www/CNAME/example.com.", "www", "CNAME", "example.com"), null),
        };
        Assert.True((await new HetznerClient(stub.Factory).UpdateAsync(Account("hetzner"), "example.com", ops, default)).Ok);
        Assert.Equal(Json("""{"name":"blog","type":"TXT","records":[{"value":"\"hello\""}]}""").ToJsonString(), Json(stub.Only("POST").Body).ToJsonString());
        Assert.Equal("/v1/zones/example.com/rrsets/www/CNAME", stub.Only("DELETE").Path);
    }

    [Fact]
    public async Task Hetzner_an_update_changes_one_value_and_keeps_the_other_untouched()
    {
        var stub = new StubProvider().On("GET", "/v1/zones/example.com/rrsets?", HzLive).On("POST", "/v1/zones/example.com/rrsets/@/A/actions/set_records", "{}");
        await new HetznerClient(stub.Factory).UpdateAsync(Account("hetzner"), "example.com",
            [new RecordOp(RecordOpKind.Update, Rec("@/A/192.0.2.11", "@", "A", "192.0.2.11"), Rec("@/A/192.0.2.11", "@", "A", "192.0.2.77"))], default);
        Assert.Equal(Json("""{"records":[{"value":"192.0.2.10","comment":"main"},{"value":"192.0.2.77"}]}""").ToJsonString(), Json(stub.Only("POST").Body).ToJsonString());
    }

    [Fact]
    public async Task Hetzner_an_error_is_a_code_without_the_token()
    {
        var stub = new StubProvider().On("GET", "/v1/zones/example.com", $$$"""{"error":{"code":"unauthorized","message":"token {{{Token}}} is wrong"}}""", 401);
        var r = await new HetznerClient(stub.Factory).ZoneAsync(Account("hetzner"), "example.com", default);
        Assert.Equal("dns.login_failed", r.Error!.Code); NoToken(r.Error);
    }

    // ---------- IONOS

    private const string IonosZones = """[{"id":"z-1","name":"example.com","type":"NATIVE"},{"id":"z-2","name":"example.net","type":"NATIVE"}]""";
    private const string IonosZone = """{"id":"z-1","name":"example.com","type":"NATIVE","records":[{"id":"a1","name":"example.com","rootName":"example.com","type":"A","content":"192.0.2.10","ttl":600,"prio":0,"disabled":false},{"id":"a2","name":"app.example.com","rootName":"example.com","type":"CNAME","content":"example.net","ttl":3600,"prio":0},{"id":"a3","name":"_dmarc.example.com","rootName":"example.com","type":"TXT","content":"\"v=DMARC1\"","ttl":300}]}""";

    [Fact]
    public async Task Ionos_finds_the_zone_in_the_list_and_sends_the_key_in_its_header()
    {
        var stub = new StubProvider().On("GET", "/dns/v1/zones", IonosZones);
        Assert.True((await new IonosClient(stub.Factory).ZoneAsync(Account("ionos"), "example.com", default)).Ok);
        Assert.Equal(Token, stub.Only("GET").ApiKey); Assert.Null(stub.Only("GET").Authorization);
        Assert.Equal("dns.zone_not_found", (await new IonosClient(stub.Factory).ZoneAsync(Account("ionos"), "example.org", default)).Error!.Code);
    }

    [Fact]
    public async Task Ionos_lists_the_records_of_the_zone_with_relative_names()
    {
        var stub = new StubProvider().On("GET", "/dns/v1/zones/z-1", IonosZone).On("GET", "/dns/v1/zones", IonosZones);
        var list = (await new IonosClient(stub.Factory).RecordsAsync(Account("ionos"), "example.com", default)).Value;
        Assert.Equal([Rec("a1", "@", "A", "192.0.2.10"), Rec("a2", "app", "CNAME", "example.net"), Rec("a3", "_dmarc", "TXT", "v=DMARC1")], list);
    }

    [Fact]
    public async Task Ionos_create_update_and_delete_are_a_post_of_an_array_a_put_with_the_ttl_it_has_and_a_delete()
    {
        var stub = new StubProvider().On("GET", "/dns/v1/zones/z-1", IonosZone).On("GET", "/dns/v1/zones", IonosZones)
            .On("POST", "/dns/v1/zones/z-1/records", "[]").On("PUT", "/dns/v1/zones/z-1/records/a2", "{}").On("DELETE", "/dns/v1/zones/z-1/records/a3", "{}");
        var ops = new[]
        {
            new RecordOp(RecordOpKind.Create, null, Rec(null, "blog", "A", "192.0.2.20")),
            new RecordOp(RecordOpKind.Update, Rec("a2", "app", "CNAME", "example.net"), Rec("a2", "app", "CNAME", "example.org")),
            new RecordOp(RecordOpKind.Delete, Rec("a3", "_dmarc", "TXT", "v=DMARC1"), null),
        };
        Assert.True((await new IonosClient(stub.Factory).UpdateAsync(Account("ionos"), "example.com", ops, default)).Ok);
        Assert.Equal(Json("""[{"name":"blog.example.com","type":"A","content":"192.0.2.20","ttl":300}]""").ToJsonString(), Json(stub.Only("POST").Body).ToJsonString());
        Assert.Equal(Json("""{"name":"app.example.com","type":"CNAME","content":"example.org","ttl":3600}""").ToJsonString(), Json(stub.Only("PUT").Body).ToJsonString());
        Assert.Equal(Token, stub.Only("DELETE").ApiKey);
    }

    [Fact]
    public async Task Ionos_an_error_is_a_code_without_the_token()
    {
        var stub = new StubProvider().On("GET", "/dns/v1/zones", $$"""{"message":"key {{Token}} unknown"}""", 401);
        var r = await new IonosClient(stub.Factory).RecordsAsync(Account("ionos"), "example.com", default);
        Assert.Equal("dns.login_failed", r.Error!.Code); NoToken(r.Error);
    }

    // ---------- all of them

    [Theory]
    [InlineData("cloudflare")]
    [InlineData("desec")]
    [InlineData("hetzner")]
    [InlineData("ionos")]
    public async Task A_provider_address_that_is_not_https_is_refused_and_a_dead_provider_is_unreachable(string kind)
    {
        var client = new DnsClientRouter();
        Assert.Equal("dns.endpoint_insecure", (await client.RecordsAsync(Account(kind, "http://provider.example.com") with { AllowPlainHttp = false }, "example.com", default)).Error!.Code);
        var down = new StubProvider(); var failing = new HttpClient(new Throwing()); 
        Func<bool, HttpClient> factory = _ => failing;
        IDnsClient one = kind switch { "cloudflare" => new CloudflareClient(factory), "desec" => new DesecClient(factory), "hetzner" => new HetznerClient(factory), _ => new IonosClient(factory) };
        var r = await one.RecordsAsync(Account(kind), "example.com", default);
        Assert.Equal("dns.unreachable", r.Error!.Code); NoToken(r.Error);
        _ = down;
    }

    private sealed class Throwing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new HttpRequestException("boom " + request.Headers.Authorization);
    }

    [Fact]
    public async Task One_operation_at_a_time_per_account_the_second_waits_for_the_first()
    {
        var gate = new TaskCompletionSource(); var running = 0; var most = 0;
        var slow = new Slow(async () => { var n = Interlocked.Increment(ref running); most = Math.Max(most, n); await gate.Task; Interlocked.Decrement(ref running); });
        var client = new DesecClient(_ => new HttpClient(slow, disposeHandler: false));
        var account = Account("desec");
        var a = client.ZoneAsync(account, "example.com", default); var b = client.ZoneAsync(account, "example.com", default);
        await Task.Delay(100); gate.SetResult(); await Task.WhenAll(a, b);
        Assert.Equal(1, most);
    }

    private sealed class Slow(Func<Task> work) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { await work(); return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }; }
    }
}
