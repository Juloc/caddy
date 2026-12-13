using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Caddy.Tests;

/// <summary>Where the groups of pages meet: the links from the domains to the routes and from the routes to the domains and the apply page lead to pages that exist, and the hook of the base notes an administrator's address.</summary>
public partial class MergedPagesTests
{
    [GeneratedRegex("href=\"(/(?:routes|domains|apply|ddns|providers)[^\"#]*)\"")]
    private static partial Regex Links();

    [Fact]
    public async Task Every_link_between_the_pages_of_the_routes_the_domains_and_the_apply_answers()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var domain = await kit.DomainAsync("example.com");
        var route = await kit.RouteAsync(domain, "tools");
        var start = new[] { "/routes", "/routes?f=wait", "/domains", $"/domains/{domain}/routes", $"/domains/{domain}/certs", $"/routes/{route}", "/routes/new?domain=" + domain, "/routes/history" };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in start)
            foreach (Match m in Links().Matches((await kit.VisitAsync(page, admin)).Html))
                seen.Add(WebUtility.HtmlDecode(m.Groups[1].Value));
        Assert.Contains($"/routes/{route}", seen);                 // a domain's routes tab and the list lead to the route's page
        Assert.Contains("/routes/new?domain=" + domain, seen);     // and the tab and the list's "add" lead to the new-route form of that domain
        Assert.Contains($"/domains/{domain}", seen);               // the list's domain menu leads to the domain's page
        foreach (var link in seen.Where(l => !l.Contains('{')))     // the row menu of a table is a template: its "{id}" is filled in by script
        {
            var r = (await kit.VisitAsync(link, admin)).Response;
            Assert.True(r.StatusCode is HttpStatusCode.OK || (r.StatusCode == HttpStatusCode.SeeOther && r.Headers.Location!.OriginalString.StartsWith('/')), $"{link} answered {(int)r.StatusCode}");
        }
    }

    [GeneratedRegex("<a [^>]*href=\"(/[^\"#]*)\"")]
    private static partial Regex AnyLink();

    [Fact]
    public async Task Root_and_the_start_lead_to_the_overview_and_the_overviews_protection_tile_to_the_protection_page()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var root = (await kit.VisitAsync("/", admin)).Response;
        Assert.Equal(HttpStatusCode.SeeOther, root.StatusCode);
        Assert.Equal("/overview", root.Headers.Location!.OriginalString);
        var overview = (await kit.VisitAsync("/overview", admin)).Html;
        Assert.Matches("<a[^>]*href=\"/protection\"[^>]*ov-tile|<a[^>]*ov-tile[^>]*href=\"/protection\"", overview);   // the tile is a link now
        Assert.Contains("href=\"/statistics", overview);
    }

    [Fact]
    public async Task Every_link_on_the_pages_of_the_groups_C_D_and_E_answers()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var domain = await kit.DomainAsync("example.com");
        await kit.RouteAsync(domain, "tools");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in new[] { "/overview", "/protection", "/protection/lists", "/protection/countries", "/protection/events", "/protection/rules", "/protection/exceptions", "/statistics", "/apps", "/apps/new", "/settings", "/settings/proxy", "/settings/appearance", "/routes", "/domains" })
            foreach (Match m in AnyLink().Matches((await kit.VisitAsync(page, admin)).Html))
            {
                var href = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (!href.StartsWith("/sign-out") && !href.StartsWith("/api/") && !href.StartsWith("/base/") && !href.StartsWith("/assets")) seen.Add(href);
            }
        foreach (var must in new[] { "/protection", "/statistics", "/apps", "/settings", "/routes", "/domains", "/overview" }) Assert.Contains(seen, l => l == must || l.StartsWith(must + "?") || l.StartsWith(must + "/"));
        foreach (var link in seen.Where(l => !l.Contains('{')))     // the row menu of a table is a template: its "{id}" is filled in by script
        {
            var r = (await kit.VisitAsync(link, admin)).Response;
            Assert.True(r.StatusCode is HttpStatusCode.OK || (r.StatusCode == HttpStatusCode.SeeOther && r.Headers.Location!.OriginalString.StartsWith('/')), $"{link} answered {(int)r.StatusCode}");
        }
    }

    [Fact]
    public async Task The_pending_bar_of_the_routes_is_on_the_domain_pages_and_leads_to_the_apply_page()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        var domain = await kit.DomainAsync("example.com");
        await kit.RouteAsync(domain, "tools");
        foreach (var page in new[] { "/domains", "/certificates" })
            Assert.Contains("href=\"/routes/pending\"", (await kit.VisitAsync(page, admin)).Html);   // the deferred part's plain link
        Assert.DoesNotContain("href=\"/routes/pending\"", (await kit.VisitAsync($"/domains/{domain}", admin)).Html);   // slice 3: the page of one domain is shorter, without the bar
        var bar = (await kit.PartAsync("/routes/pending", admin)).Html;
        Assert.Contains("href=\"/apply\"", bar);
        Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync("/apply", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task The_address_of_an_administrators_request_is_noted_by_the_hook_and_that_of_another_role_is_not()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.VisitAsync("/routes", admin);
        for (var i = 0; i < 50 && await kit.CountAsync("owner_addresses") == 0; i++) await Task.Delay(100);   // the hook runs after the answer, in the background of the host
        Assert.Equal(1L, await kit.CountAsync("owner_addresses"));
        Assert.Equal("192.0.2.7", await kit.Data.ScalarAsync<string>("select key from owner_addresses", default));
        await kit.Data.ExecAsync("truncate owner_addresses", default);
        var other = await kit.OtherAsync();
        await kit.VisitAsync("/account", other);
        await Task.Delay(700);
        Assert.Equal(0L, await kit.CountAsync("owner_addresses"));
    }
}
