using System.Net;
using Base.Core;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The kinds of DNS provider account (TEST-01): the input rules per kind, the router that picks the client by kind, and that an account never prints its token.</summary>
public class ProviderKindTests
{
    private const string Token = "tok-made-up-1234567890";

    private static Dictionary<string, string> Check(string? kind, string? customer, string? key, string? password, string? label = "Main", bool required = true)
    {
        var (k, _, _, _, v) = ProviderInput.Fields(kind, label, customer, "");
        ProviderInput.Secret(v, k, key, password, required);
        return v.Error?.Fields?.ToDictionary(x => x.Key, x => x.Value) ?? [];
    }

    [Fact]
    public void Netcup_is_the_default_and_needs_a_customer_number_a_key_and_a_password()
    {
        Assert.Empty(Check(null, "12345", "key", "password"));
        Assert.Empty(Check("netcup", "12345", "key", "password"));
        var none = Check("netcup", "", "", "");
        Assert.Contains("customerNumber", none.Keys); Assert.Contains("apiKey", none.Keys); Assert.Contains("apiPassword", none.Keys);
        Assert.Contains("customerNumber", Check("netcup", "12a", "key", "password").Keys);
    }

    [Theory]
    [InlineData("cloudflare")]
    [InlineData("desec")]
    [InlineData("hetzner")]
    public void A_token_kind_needs_a_token_and_has_no_customer_number_and_no_password(string kind)
    {
        Assert.Empty(Check(kind, "", Token, ""));
        Assert.Contains("apiKey", Check(kind, "", "", "").Keys);                                  // the token is required
        Assert.Contains("customerNumber", Check(kind, "12345", Token, "").Keys);                  // a token account has no customer number
        Assert.Contains("apiPassword", Check(kind, "", Token, "pw").Keys);                        // and no password
    }

    [Theory]
    [InlineData("has space 12345678")]
    [InlineData("line\nbreak-12345678")]
    [InlineData("short")]
    [InlineData("quote\"12345678")]
    public void A_token_that_could_not_be_a_header_value_is_refused(string token) => Assert.Contains("apiKey", Check("cloudflare", "", token, "").Keys);

    [Fact]
    public void An_ionos_key_is_prefix_dot_secret()
    {
        Assert.Empty(Check("ionos", "", "prefix1234.secret5678", ""));
        Assert.Contains("apiKey", Check("ionos", "", "nodothere12345", "").Keys);
    }

    [Fact]
    public void An_unknown_kind_is_refused_and_the_label_is_still_checked()
    {
        var r = Check("godaddy", "", Token, "", label: "");
        Assert.Contains("kind", r.Keys); Assert.Contains("label", r.Keys);
    }

    [Fact]
    public void The_apply_check_wants_a_customer_number_for_netcup_only()
    {
        Base.Core.Validator Run(string kind, string customer) { var v = new Base.Core.Validator(); ProxyValidator.CheckProvider(new ProviderData(Guid.NewGuid(), kind, "p", customer, "", true), v); return v; }
        Assert.Null(Run("netcup", "12345").Error); Assert.NotNull(Run("netcup", "").Error);
        Assert.Null(Run("cloudflare", "").Error); Assert.NotNull(Run("cloudflare", "12345").Error);
    }

    [Fact]
    public void An_account_never_prints_its_token_its_key_or_its_password()
    {
        var text = new DnsAccount(Guid.NewGuid(), "", "https://p.example.com", Token, "pw-made-up-5678", false, "cloudflare").ToString();
        Assert.DoesNotContain(Token, text); Assert.DoesNotContain("pw-made-up-5678", text); Assert.Contains("cloudflare", text);
        Assert.DoesNotContain(Token, new NewProvider("x", "", "", Token, "", "cloudflare").ToString());
        Assert.DoesNotContain(Token, new ProviderKeysChange(Guid.NewGuid(), "x", "", "", Token, "", "cloudflare").ToString());
    }

    private sealed class Probe(string name, List<string> log) : IDnsClient
    {
        public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) { log.Add(name + ":zone"); return Task.FromResult<Result<ZoneInfo>>(new ZoneInfo(domain, null, null)); }
        public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) { log.Add(name + ":records"); return Task.FromResult<Result<DnsRecord[]>>(Array.Empty<DnsRecord>()); }
        public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) { log.Add(name + ":update"); return Task.FromResult<Result<DnsRecord[]>>(Array.Empty<DnsRecord>()); }
        public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) { log.Add(name + ":exclusive"); return work(this); }
    }

    [Fact]
    public async Task The_router_hands_every_call_to_the_client_of_the_accounts_kind()
    {
        var log = new List<string>();
        var router = new DnsClientRouter(DnsKinds.All.ToDictionary(k => k, k => (IDnsClient)new Probe(k, log)));
        foreach (var kind in DnsKinds.All)
        {
            var account = new DnsAccount(Guid.NewGuid(), "", "", "k", "", false, kind);
            await router.ZoneAsync(account, "example.com", default); await router.RecordsAsync(account, "example.com", default);
            await router.UpdateAsync(account, "example.com", [], default);
            await router.ExclusiveAsync<int>(account, async c => { await c.RecordsAsync(account, "example.com", default); return 1; }, default);
        }
        foreach (var kind in DnsKinds.All) Assert.Equal([$"{kind}:zone", $"{kind}:records", $"{kind}:update", $"{kind}:exclusive", $"{kind}:records"], log.Where(l => l.StartsWith(kind + ":")));
    }

    [Fact]
    public async Task The_router_refuses_a_kind_it_has_no_client_for_and_an_account_without_a_kind_is_netcup()
    {
        var log = new List<string>();
        var router = new DnsClientRouter(new Dictionary<string, IDnsClient> { [DnsKinds.Netcup] = new Probe("netcup", log) });
        var unknown = new DnsAccount(Guid.NewGuid(), "", "", "k", "", false, "godaddy");
        Assert.Equal("dns.unknown_kind", (await router.RecordsAsync(unknown, "example.com", default)).Error!.Code);
        Assert.Equal("dns.unknown_kind", (await router.ExclusiveAsync<int>(unknown, _ => Task.FromResult<Result<int>>(1), default)).Error!.Code);
        await router.RecordsAsync(new DnsAccount(Guid.NewGuid(), "1", "", "k", "p", false), "example.com", default);
        Assert.Equal(["netcup:records"], log);
    }

    [Fact]
    public void The_default_router_has_a_client_for_every_kind_and_the_kinds_are_the_ones_of_the_database_check()
    {
        var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Caddy/Migrations/035_dns_provider_kinds.sql"));
        foreach (var kind in DnsKinds.All) Assert.Contains($"'{kind}'", sql);
        var log = new List<string>();
        Assert.All(DnsKinds.All, k => Assert.True(new DnsClientRouter().ZoneAsync(new DnsAccount(Guid.NewGuid(), "1", "http://x.example.com", "k", "p", false, k), "example.com", default).Result.Error!.Code is "dns.endpoint_insecure"));
    }
}

/// <summary>A provider of a token kind through the pages and the database: the kind and the sealed token are stored, the form shows one token field, a kind cannot be changed.</summary>
public sealed class ProviderKindPageTests
{
    private const string Press = "_confirms";

    [Fact]
    public async Task A_new_cloudflare_account_is_saved_with_its_kind_and_the_token_sealed_in_the_key_place()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var done = await kit.SendAsync("/providers/new", admin, ("kind", "cloudflare"), ("label", "CF"), ("endpoint", ""), ("apiKey", "tok-made-up-1234567890"), (Press, "dns.provider"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("cloudflare", await kit.ScalarAsync<string>("select kind from dns_providers where label = 'CF'"));
        Assert.Equal("", await kit.ScalarAsync<string>("select customer_number from dns_providers where label = 'CF'"));
        var stored = await kit.Store.FindProviderAsync(await kit.ScalarAsync<Guid>("select id from dns_providers where label = 'CF'"));
        var secret = await kit.Store.SecretAsync(stored!.Id);
        Assert.Equal(("tok-made-up-1234567890", ""), secret);
    }

    [Fact]
    public async Task A_token_account_with_a_customer_number_or_a_password_is_refused_and_writes_nothing()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await kit.SendAsync("/providers/new", admin, ("kind", "desec"), ("label", "D1"), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", "tok-made-up-1234567890"), (Press, "dns.provider"));
        await kit.SendAsync("/providers/new", admin, ("kind", "desec"), ("label", "D2"), ("endpoint", ""), ("apiKey", "tok-made-up-1234567890"), ("apiPassword", "pw"), (Press, "dns.provider"));
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_providers"));
    }

    [Fact]
    public async Task The_form_shows_the_choice_of_kind_and_one_token_field_for_a_token_kind_and_the_three_fields_for_netcup()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var netcup = await kit.PageAsync("/providers/new", admin);
        Assert.Contains("name=\"customerNumber\"", netcup); Assert.Contains("name=\"apiPassword\"", netcup); Assert.Contains("href=\"/providers/new?kind=hetzner\"", netcup);
        var token = await kit.PageAsync("/providers/new?kind=hetzner", admin);
        Assert.Contains("name=\"apiKey\"", token); Assert.Contains("name=\"kind\" value=\"hetzner\"", token);
        Assert.DoesNotContain("name=\"customerNumber\"", token); Assert.DoesNotContain("name=\"apiPassword\"", token);
    }

    [Fact]
    public async Task The_question_Really_over_a_token_form_keeps_the_token_fields_because_the_form_posts_to_the_address_with_its_kind()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var form = await kit.PageAsync("/providers/new?kind=cloudflare", admin);
        var action = System.Text.RegularExpressions.Regex.Match(form, "<form[^>]*action=\"([^\"]*providers/new[^\"]*)\"").Groups[1].Value.Replace("&amp;", "&");
        Assert.Equal("/providers/new?kind=cloudflare", action);
        var asked = await PagesKit.Text(await kit.SendAsync(action, admin, ("kind", "cloudflare"), ("label", "CF"), ("endpoint", ""), ("apiKey", "tok-made-up-1234567890")));   // no press: the page asks "Really?" over the form
        Assert.Contains("id=\"really-form\"", asked);
        Assert.DoesNotContain("name=\"customerNumber\"", asked); Assert.Contains("API token", asked);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_providers"));
    }

    [Fact]
    public async Task The_kind_of_an_account_cannot_be_changed_by_a_post_of_the_edit_page()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await kit.SendAsync("/providers/new", admin, ("kind", "ionos"), ("label", "IO"), ("endpoint", ""), ("apiKey", "prefix1234.secret5678"), (Press, "dns.provider"));
        var id = await kit.ScalarAsync<Guid>("select id from dns_providers where label = 'IO'");
        var sealedBefore = await kit.ScalarAsync<string>("select encode(secret_box, 'hex') from dns_providers where id = $1", id);
        await kit.SendAsync($"/providers/{id}/edit", admin, ("kind", "netcup"), ("label", "IO"), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", "k"), ("apiPassword", "p"), (Press, "dns.provider"));
        Assert.Equal("ionos", await kit.ScalarAsync<string>("select kind from dns_providers where id = $1", id));
        Assert.Equal(sealedBefore, await kit.ScalarAsync<string>("select encode(secret_box, 'hex') from dns_providers where id = $1", id));
    }
}
