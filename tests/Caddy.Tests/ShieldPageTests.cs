using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Web.Settings;
using Caddy.Proxy;
using Caddy.Shield;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Caddy.Tests;

/// <summary>
/// The two pages of the block lists and the countries on 1.0 (the 0.x tests of the shield below the page stay: ShieldTests, ShieldDbTests): the lists with their states, the switches and "Fetch now" through a fetcher that never opens a connection, the countries as one plain form
/// (what the list does, continents, the chosen countries to untick, one to add), what is stored and what is not, and the country names that every code of the table has in the texts.
/// </summary>
public class ShieldPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-shpage-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Interlocked.Increment(ref Seen); return Task.FromResult(answer(request)); }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    /// <summary>The app with a shield that fetches from a fake handler and keeps its country file in a folder of its own: nothing leaves the machine and nothing is left behind.</summary>
    private Task<AppKit> StartAsync(Fake fake) => AppKit.StartAsync(services =>
    {
        services.AddSingleton(_ => new ShieldFetcher(false, null, () => fake));
        services.AddSingleton(sp => new ShieldService(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<Caddy.Protection.OwnerAddresses>(), sp.GetRequiredService<ShieldFetcher>(),
            sp.GetRequiredService<IRevisionStore>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), sp.GetRequiredService<ILogger<ShieldService>>()) { DataDir = Path.Combine(_dir, "shield") });
    }, background: false);

    private static async Task<string?> StoredAsync(AppKit kit, string key) => await kit.Data.ScalarAsync<string>("select value::text from instance_settings where key = $1", default, key);

    [Fact]
    public async Task The_page_of_the_numbers_has_one_card_of_what_each_list_and_each_country_refused_in_its_span_and_the_rules_page_links_to_it()
    {
        await using var kit = await StartAsync(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var admin = await kit.AdminAsync();
        var now = DateTimeOffset.UtcNow; var hour = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.UtcDateTime.Hour), TimeSpan.Zero);
        await kit.Data.ExecAsync("insert into refused_counts (hour, rule, key, requests) values ($1, 'list', 'drop', 40), ($2, 'list', 'drop', 2), ($1, 'list', 'firehol', 3), ($1, 'country', 'CN', 5), ($2, 'country', 'CN', 6), ($1, 'country', 'RU', 9), ($1, 'country', '??', 1), ($3, 'country', 'FR', 100)", default, hour, hour.AddDays(-3), hour.AddDays(-40));
        var lists = Flat((await kit.VisitAsync("/statistics", admin)).Html);
        Assert.Matches(@"Spamhaus DROP\s*40\b", lists.Substring(lists.IndexOf("Turned away", StringComparison.Ordinal))); Assert.Matches(@"FireHOL Level 1\s*3\b", lists.Substring(lists.IndexOf("Turned away", StringComparison.Ordinal)));
        var week = Flat((await kit.VisitAsync("/statistics?span=7d", admin)).Html);
        Assert.Matches(@"Spamhaus DROP\s*42\b", week.Substring(week.IndexOf("Turned away", StringComparison.Ordinal)));
        var countries = (await kit.VisitAsync("/statistics", admin)).Html; var plain = Flat(countries);
        var table = plain.Substring(plain.IndexOf("Turned away", StringComparison.Ordinal));
        Assert.True(table.IndexOf("RU", StringComparison.Ordinal) < table.IndexOf("CN", StringComparison.Ordinal));          // the most first
        Assert.Contains("Country unknown", table); Assert.DoesNotContain("FR", table.Replace("Refused", "").Replace("FREE", ""));
        Assert.Matches(@"CN\s*(China\s*)?5\b", table);
        Assert.Matches(@"CN\s*(China\s*)?11\b", Flat((await kit.VisitAsync("/statistics?span=7d", admin)).Html));
        Assert.Contains("href=\"/statistics?span=30d\"", countries);                                                       // the chooser of the page of the numbers
        Assert.Contains("<details", countries);                                                                            // one closed card
        Assert.DoesNotContain("<details class=\"panel fold-card\" open", countries);
        // the rules page has no table of it any more, only the way to it
        var rules = (await kit.VisitAsync("/protection/rules", admin)).Html;
        Assert.DoesNotContain("Spamhaus DROP 40", Flat(rules)); Assert.Contains("href=\"/statistics\"", rules);
    }

    [Fact]
    public async Task The_lists_show_their_state_and_the_switches_are_saved_with_the_button()
    {
        await using var kit = await StartAsync(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/protection/rules", admin);
        PageKit.Dump("protection-lists", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plain = Flat(html);
        Assert.Contains("Spamhaus DROP", plain); Assert.Contains("FireHOL Level 1", plain);
        Assert.Contains("Not fetched yet", plain);                                                       // both are on by default and have no data yet
        Assert.Equal(2, Regex.Matches(html, "name=\"shield\\.(drop|firehol)\\.enabled\"[^>]*checked").Count);
        Assert.Contains("action=\"/protection/lists\"", html); Assert.Contains("action=\"/protection/lists/refresh\"", html);
        Assert.Contains("href=\"https://www.spamhaus.org/drop/\"", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);

        // the form: a switch that is not posted is off
        var (saved, _) = await kit.PostAsync("/protection/lists", admin, ("shield.drop.enabled", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode); Assert.Equal("/protection/rules#lists", PageKit.Location(saved));
        Assert.Equal("true", await StoredAsync(kit, "shield.drop.enabled")); Assert.Equal("false", await StoredAsync(kit, "shield.firehol.enabled"));
        var after = (await kit.VisitAsync("/protection/rules", admin)).Html;
        Assert.Matches("name=\"shield\\.drop\\.enabled\"[^>]*checked", after); Assert.DoesNotMatch("name=\"shield\\.firehol\\.enabled\"[^>]*checked", after);
        Assert.Contains("Off", Flat(after));
        // the page writes the settings of the shield only: another key in the form changes nothing
        await kit.PostAsync("/protection/lists", admin, ("shield.drop.enabled", "1"), ("protection.allowlist", "[\"203.0.113.1\"]"), ("guard.enabled", "false"));
        Assert.Null(await StoredAsync(kit, "protection.allowlist")); Assert.Null(await StoredAsync(kit, "guard.enabled"));
    }

    [Fact]
    public async Task Fetch_now_takes_what_the_sources_give_says_what_failed_and_never_asks_for_more_than_one_fetch_per_source()
    {
        var fake = new Fake(r => r.RequestUri!.AbsolutePath.EndsWith("firehol_level1.netset") ? Ok("# firehol\n198.51.100.0/24\n203.0.113.0/24\n") : new HttpResponseMessage(HttpStatusCode.NotFound));
        await using var kit = await StartAsync(fake);
        var admin = await kit.AdminAsync();
        var (post, _) = await kit.PostAsync("/protection/lists/refresh", admin, ("go", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode); Assert.Equal("/protection/rules#lists", PageKit.Location(post));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.VisitAsync("/protection/lists/refresh", admin)).Response.StatusCode);
        var plain = Flat((await kit.VisitAsync("/protection/rules", admin)).Html);
        // the compact rows (00a1f8b) say when a list was fetched, not how many networks it holds; the count is kept and counted here
        Assert.Equal(2, await kit.Data.ScalarAsync<int>("select network_count from shield_lists where source = 'firehol'", default));
        Assert.DoesNotContain("Not fetched yet", plain);                                                 // FireHOL was fetched, DROP failed: neither is "never"
        Assert.Contains("Fetching failed: the file is not there.", plain);                               // DROP: the source answered 404
        Assert.Equal("ok", await kit.Data.ScalarAsync<string>("select state from shield_lists where source = 'firehol'", default));
        var asked = fake.Seen;
        await kit.PostAsync("/protection/lists/refresh", admin, ("go", "1"));
        Assert.Equal(asked, fake.Seen);                                                                  // within the hour: no new fetch (the shield's own rule)
    }

    [Fact]
    public async Task The_countries_are_one_form_the_chosen_ones_to_untick_and_one_to_add_and_what_is_stored_is_what_the_servers_rules_accept()
    {
        await using var kit = await StartAsync(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var admin = await kit.AdminAsync();
        var (response, html) = await kit.VisitAsync("/protection/rules", admin);
        PageKit.Dump("protection-countries", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Continents.AllCountries.Count + 1, Regex.Matches(html, "<option value=\"[A-Z]{0,2}\"").Count);     // every country of the table has its name in the texts (the page would fail without one), and the first line says "choose"
        Assert.Contains("Germany", html); Assert.Contains("name=\"continents\" value=\"EU\"", html);
        Assert.Contains("The country data has not been fetched yet.", Flat(html));
        Assert.Equal(7, Regex.Matches(html, "name=\"continents\" value=\"[A-Z]{2}\"").Count);
        Assert.Matches("name=\"mode\" value=\"off\"[^>]*checked|checked[^>]*name=\"mode\" value=\"off\"", html);   // three tiles of a radio group

        // save: block, two continents, a country to add
        var (ok, _) = await kit.PostAsync("/protection/countries", admin, ("mode", "block"), ("continents", "AF"), ("continents", "AS"), ("add", "FR"));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode); Assert.Equal("/protection/rules#countries", PageKit.Location(ok));
        Assert.Equal("\"block\"", await StoredAsync(kit, "shield.country.mode"));
        Assert.Equal(["FR"], System.Text.Json.JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "shield.country.codes") ?? "[]"))!);
        Assert.Equal(["AF", "AS"], System.Text.Json.JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "shield.country.continents") ?? "[]"))!);
        var chosen = (await kit.VisitAsync("/protection/rules", admin)).Html;
        Assert.Matches("name=\"countries\" value=\"FR\"[^>]*checked", chosen);                                          // the chosen country is a box to untick
        Assert.Matches("name=\"continents\" value=\"AS\"[^>]*checked", chosen);
        Assert.DoesNotContain("<option value=\"FR\"", chosen);                                            // and is no longer offered to add
        Assert.Contains("France", chosen);
        // untick one, add another, the rest stays
        await kit.PostAsync("/protection/countries", admin, ("mode", "allow"), ("countries", "FR"), ("add", "DE"), ("continents", "AF"));
        Assert.Equal(["DE", "FR"], System.Text.Json.JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "shield.country.codes") ?? "[]"))!);
        Assert.Equal("\"allow\"", await StoredAsync(kit, "shield.country.mode"));
        Assert.Contains("every address that is not in a chosen country is refused", Flat((await kit.VisitAsync("/protection/rules", admin)).Html));   // the warning of "allow only"
        await kit.PostAsync("/protection/countries", admin, ("mode", "allow"), ("countries", "DE"));
        Assert.Equal(["DE"], System.Text.Json.JsonSerializer.Deserialize<string[]>((await StoredAsync(kit, "shield.country.codes") ?? "[]"))!);
        Assert.Null(await StoredAsync(kit, "shield.country.continents"));                                 // none chosen takes the setting away
        // a code the table does not know is not stored; a mode that is none is refused and nothing changes
        await kit.PostAsync("/protection/countries", admin, ("mode", "block"), ("add", "XX"));
        Assert.Null(await StoredAsync(kit, "shield.country.codes"));
        // a box value the form never offered is a forged form: named at its field, nothing is saved
        var (forged, forgedHtml) = await kit.PostAsync("/protection/countries", admin, ("mode", "block"), ("countries", "QQ"), ("continents", "ZZ"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.StatusCode);
        Assert.Contains("id=\"f-countries-error\"", forgedHtml); Assert.Contains("id=\"f-continents-error\"", forgedHtml);
        Assert.Null(await StoredAsync(kit, "shield.country.codes"));
        var (bad, _) = await kit.PostAsync("/protection/countries", admin, ("mode", "sideways"), ("countries", "DE"));
        Assert.True((int)bad.StatusCode >= 400, bad.StatusCode.ToString());
        Assert.Equal("\"block\"", await StoredAsync(kit, "shield.country.mode"));
        // off takes the choice back to its default
        await kit.PostAsync("/protection/countries", admin, ("mode", "off"));
        Assert.Null(await StoredAsync(kit, "shield.country.mode"));
    }

    [Fact]
    public async Task The_two_pages_and_their_posts_demand_the_shield_permission_and_the_credit_is_named_next_to_the_countries()
    {
        await using var kit = await StartAsync(new Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var admin = await kit.AdminAsync(); var other = await kit.OtherAsync();
        foreach (var url in new[] { "/protection/lists", "/protection/countries" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, admin)).Response.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync(url, other, ("mode", "block"), ("shield.drop.enabled", "1"))).Response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/protection/lists/refresh", other, ("go", "1"))).Response.StatusCode);
        Assert.Null(await StoredAsync(kit, "shield.country.mode")); Assert.Null(await StoredAsync(kit, "shield.drop.enabled"));
        Assert.Contains("href=\"https://db-ip.com\"", (await kit.VisitAsync("/protection/rules", admin)).Html);   // CC BY 4.0: the credit stands next to the feature
    }

    private static string Flat(string html) => Regex.Replace(PageKit.Plain(html), @"\s+", " ");
}
