using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Caddy.Pages;
using Caddy.Proxy;
using Caddy.Statistics;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The overview on 1.0 (the 0.x overview was a script that painted a stream): the start page, its parts and its post, everything at load without script (nothing arrives later), the rows of what needs the person, the badges of the menu from the page's own read, and the live streams' guard.
/// </summary>
public class OverviewPageTests
{
    private static readonly string[] Pages = ["/overview", "/overview/head", "/overview/chart", "/overview/requests", "/overview/recent", "/overview/tiles"];
    private static readonly string[] Streams = ["/api/live/overview", "/api/live/log", "/api/live/log-all"];

    private static AccessEvent Ev(string host, int status, DateTimeOffset at) => new(at, "198.51.100.7", host, "GET", "/p", "/p", status, 100, 12, "Mozilla/5.0", "text/html");

    private static async Task<AppKit> StartAsync() => (await ProxyKit.StartAsync()).Kit;

    [Fact]
    public async Task Every_page_part_post_and_stream_of_the_overview_demands_the_permission_and_a_session()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var other = await kit.OtherAsync();
        foreach (var url in Pages)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);                  // another role: nothing is shown
            var anon = (await kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
            Assert.Equal(HttpStatusCode.OK, (await kit.VisitAsync(url, admin)).Response.StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync("/overview/recheck", other)).Response.StatusCode);
        var none = (await kit.PostAsync("/overview/recheck", null)).Response.StatusCode;
        Assert.True(none is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther);
        foreach (var url in Streams)
        {
            using var asOther = kit.Get(url, other.Token);
            using var refused = await kit.Client.SendAsync(asOther, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using var asNone = new HttpRequestMessage(HttpMethod.Get, url);
            using var unknown = await kit.Client.SendAsync(asNone, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task The_address_of_the_app_leads_to_the_overview_and_the_menu_names_it_first_and_the_statistics()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var (start, _) = await kit.VisitAsync("/", admin);
        Assert.Equal("/overview", PageKit.Location(start));
        var (_, html) = await kit.VisitAsync("/overview", admin);
        var links = System.Text.RegularExpressions.Regex.Matches(html, "<a class=\"nav-item[^>]*href=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal("/overview", links[0]);
        Assert.Contains("/statistics", links);
    }

    [Fact]
    public async Task Without_script_the_page_shows_the_state_at_load_the_numbers_of_today_the_tiles_and_the_last_changes()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var reader = kit.App.Services.GetRequiredService<AccessLogReader>();
        var now = DateTimeOffset.UtcNow;
        reader.Today.Load([]);
        reader.Today.Add([Ev("a.example.com", 200, now), Ev("a.example.com", 200, now), Ev("a.example.com", 500, now), Ev("b.example.com", 200, now)]);
        var d = await kit.DomainAsync("example.com");
        // a block, an event that turned a request away, a certificate that runs out, a DDNS job in trouble and a revision
        await kit.Data.ExecAsync("insert into blocks (id, address, reason, source, expires_at, created_at) values ($1, '198.51.100.9', 'Scanning', 'manual', now() + interval '2 hours', now())", default, Guid.CreateVersion7());
        await kit.Data.ExecAsync("insert into security_events (at, kind, address, host, reason) values (now(), 'rate_limit', '198.51.100.10', 'a.example.com', 'too fast'), (now(), 'blocked', '198.51.100.9', 'a.example.com', 'blocked'), (now(), 'list_block', '198.51.100.9', 'a.example.com', 'listed')", default);
        await kit.Data.ExecAsync("insert into refused_counts (hour, rule, key, requests) values (date_trunc('hour', now()), 'list', 'drop', 3), (date_trunc('hour', now()), 'country', 'CN', 2)", default);
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('www.example.com', 'www.example.com', 'Test CA', now() - interval '80 days', now() + interval '5 days', '{www.example.com}', null, now()), ('api.example.com', 'api.example.com', 'Test CA', now(), now() + interval '60 days', '{api.example.com}', null, now())", default);
        await kit.Data.ExecAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ('00000000-0000-7000-8000-0000000000b1', 'netcup', 'Main', '1', '', '\\x00')", default);
        await kit.Data.ExecAsync("update domains set dns_provider_id = '00000000-0000-7000-8000-0000000000b1', challenge = 'dns' where id = $1", default, d);
        await kit.Data.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, enabled, keep_on_my_address, state, last_value, last_run_at, next_run_at) values ($1, $2, '00000000-0000-7000-8000-0000000000b1', 'home', 'A', 300, true, false, 'flapping', '203.0.113.5', now() - interval '3 minutes', now())", default, Guid.CreateVersion7(), d);
        await kit.Data.ExecAsync("insert into revisions (id, actor_name, reason, kind, data, config, digest, state, applied_at, changes) values ($1, 'Test Admin', 'Moved the wiki', 'apply', '{}', '{}', 'd1', 'applied', now(), '[]')", default, Guid.CreateVersion7());

        var (response, html) = await kit.VisitAsync("/overview", admin);
        PageKit.Dump("overview", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = PageKit.Plain(html);
        Assert.Contains("Requests today", text); Assert.Contains("4", text); Assert.Contains("25 % errors", text);               // 1 of 4 is a server error
        Assert.Contains("a.example.com", text); Assert.Contains("b.example.com", text);
        Assert.Contains("198.51.100.9", text); Assert.Contains("refused today", text); Assert.Contains("1 active block", text);   // the one block; 1 rate limit + 2 of the guard + 5 of the lists and countries: what Protection shows as 7 refused (blocked) and 1 over the rate limit
        Assert.Contains("1 running out", text); Assert.Contains("www.example.com", text);
        Assert.Contains("1 in trouble", text); Assert.Contains("home.example.com", text); Assert.Contains("203.0.113.5", text);
        Assert.Contains("Moved the wiki", text);
        // the regions are named for the script, and what they ask for is a part of this server; the page asks for nothing else on its own
        foreach (var region in new[] { "head", "requests", "tiles" }) Assert.Contains($"data-region=\"{region}\"", html);
        Assert.Equal(5, Regex.Matches(html, "data-stream=\"/api/live/overview\"").Count);                                    // five regions name the same stream: the base opens one connection for it
        Assert.DoesNotContain("<b-deferred", html);
        // the rows of what needs the person, with their places: the certificate and the job
        Assert.Contains("href=\"/certificates\"", html); Assert.Contains("/ddns\"", html); Assert.Contains("Needs you", text);
        // the menu's badges come from the page's own read: the certificate that runs out marks Domains with a number
        Assert.Matches("href=\"/domains\"[^>]*>.*?nav-badge", html.Replace("\n", ""));
    }

    [Fact]
    public async Task The_ddns_tile_says_what_its_tone_says_a_job_in_trouble_is_the_headline_even_when_a_job_that_is_fine_comes_first_by_name()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.Data.ExecAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ('00000000-0000-7000-8000-0000000000b1', 'netcup', 'Main', '1', '', '\\x00')", default);
        await kit.Data.ExecAsync("update domains set dns_provider_id = '00000000-0000-7000-8000-0000000000b1', challenge = 'dns' where id = $1", default, d);
        foreach (var (name, state) in new[] { ("aaa", "ok"), ("zzz", "stopped") })
            await kit.Data.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, enabled, keep_on_my_address, state, last_value, last_run_at, next_run_at) values ($1, $2, '00000000-0000-7000-8000-0000000000b1', $3, 'A', 300, true, false, $4, '203.0.113.5', now(), now())", default, Guid.CreateVersion7(), d, name, state);
        var (_, tile) = await kit.PartAsync("/overview/tiles", admin);
        // the head of the card says that one is in trouble, never "Up to date", and that job is the first row; which trouble it is stands on the page its row leads to
        var card = PageKit.Plain(tile[tile.IndexOf("aria-label=\"Own address\"", StringComparison.Ordinal)..]);
        int trouble = card.IndexOf("1 in trouble", StringComparison.Ordinal), bad = card.IndexOf("zzz.example.com", StringComparison.Ordinal), good = card.IndexOf("aaa.example.com", StringComparison.Ordinal);
        Assert.True(trouble >= 0 && trouble < bad && bad < good, card);
        Assert.Single(Regex.Matches(card, "Up to date"));                   // the job that is fine, not the head
        Assert.Contains($"href=\"/domains/{d}/ddns\"", tile);
    }

    [Fact]
    public async Task The_head_is_in_the_page_and_the_proxy_is_asked_only_when_something_changed()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        kit.App.Services.GetRequiredService<AccessLogReader>().Today.Load([]);
        var first = (await kit.VisitAsync("/overview", admin)).Html;
        Assert.DoesNotContain("<b-deferred", first);
        Assert.Single(Regex.Matches(first, "class=\"notice[^\"]*notice-state"));                                              // the state is one line, and nothing of it is a tag or an address
        Assert.DoesNotContain("class=\"big-head", first);
        Assert.Equal(1, proxy.Reads);
        await kit.VisitAsync("/overview", admin);
        Assert.Equal(1, proxy.Reads);                                                                                           // the view is good in memory
        kit.App.Services.GetRequiredService<ProxyLive>().Touch();
        await kit.VisitAsync("/overview", admin);
        Assert.Equal(2, proxy.Reads);
    }

    [Fact]
    public async Task A_route_that_does_not_answer_is_the_headline_and_the_first_row_with_the_way_to_it()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        kit.App.Services.GetRequiredService<AccessLogReader>().Today.Load([]);
        var id = Guid.CreateVersion7();
        var probes = kit.App.Services.GetRequiredService<TargetProbes>();
        probes.SetRoutes([new ProbedRoute(id, "photos.example.com", "192.0.2.21:2283")]);
        var now = DateTimeOffset.UtcNow;
        probes.Record("192.0.2.21:2283", ProbeResult.Failed, 0, now.AddMinutes(-5));
        probes.Record("192.0.2.21:2283", ProbeResult.Failed, 0, now);
        var (_, html) = await kit.VisitAsync("/overview", admin);
        var text = PageKit.Plain(html);
        Assert.Contains("1 route does not answer", text); Assert.Contains("photos.example.com", text); Assert.Contains("192.0.2.21:2283", text);
        Assert.Contains($"href=\"/routes/{id}\"", html); Assert.Contains("action=\"/overview/recheck\"", html);
    }

    [Fact]
    public async Task What_needs_the_person_is_a_list_whose_rows_are_the_links_and_no_table_and_there_is_none_when_nothing_does()
    {
        var (kit, _) = await ProxyKit.StartAsync();
        await using var _k = kit;
        var admin = await kit.AdminAsync();
        var (_, calm) = await kit.PartAsync("/overview/head", admin);
        Assert.DoesNotContain("Needs you", calm); Assert.DoesNotContain("<ul", calm);
        // more routes than rows: the way to all of them stands under the list
        var probes = kit.App.Services.GetRequiredService<TargetProbes>();
        var routes = Enumerable.Range(1, AttentionTray.MaxRoutes + 1).Select(i => new ProbedRoute(Guid.CreateVersion7(), $"h{i}.example.com", $"192.0.2.{i}:80")).ToList();
        probes.SetRoutes([.. routes]);
        var now = DateTimeOffset.UtcNow;
        foreach (var r in routes) { probes.Record(r.Target, ProbeResult.Failed, 0, now.AddMinutes(-23)); probes.Record(r.Target, ProbeResult.Failed, 0, now); }
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('www.example.com', 'www.example.com', 'Test CA', now() - interval '80 days', now() + interval '7 days 1 hour', '{www.example.com}', null, now())", default);
        var (_, html) = await kit.PartAsync("/overview/head", admin);
        Assert.DoesNotContain("<table", html);
        var rows = Regex.Matches(html, "<li>(.*?)</li>", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(AttentionTray.MaxRoutes + 1, rows.Count);
        Assert.All(rows, r => { Assert.StartsWith("<a class=\"row", r); Assert.Single(Regex.Matches(r, "<a ")); Assert.DoesNotContain("<button", r); Assert.Contains("class=\"badge", r); });
        for (var i = 0; i < AttentionTray.MaxRoutes; i++) Assert.Contains($"href=\"/routes/{routes[i].Id}\"", rows[i]);
        Assert.Contains("href=\"/certificates\"", rows[^1]); Assert.Contains("7 days left", PageKit.Plain(rows[^1]));
        // the target is on a wide screen only; the time stands at both widths
        var phone = rows[0][rows[0].IndexOf("only-phone", StringComparison.Ordinal)..];
        Assert.Contains("only-wide", rows[0]); Assert.Contains("192.0.2.1:80", rows[0]); Assert.DoesNotContain("192.0.2.1:80", phone); Assert.Contains("<time", phone);
        Assert.Contains("href=\"/routes?f=down\"", html);
    }

    [Fact]
    public async Task The_state_line_has_no_tag_and_no_address_and_the_page_says_the_state_once()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.Data.ExecAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ('00000000-0000-7000-8000-0000000000b1', 'netcup', 'Main', '1', '', '\\x00')", default);
        await kit.Data.ExecAsync("insert into ddns_jobs (id, domain_id, provider_id, name, record_type, interval_seconds, enabled, keep_on_my_address, state, last_value, last_run_at, next_run_at) values ($1, $2, '00000000-0000-7000-8000-0000000000b1', 'home', 'A', 300, true, false, 'ok', '203.0.113.5', now(), now())", default, Guid.CreateVersion7(), d);
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('www.example.com', 'www.example.com', 'Test CA', now(), now() + interval '60 days', '{www.example.com}', null, now())", default);
        var (_, head) = await kit.PartAsync("/overview/head", admin);
        Assert.Contains("notice-state", head); Assert.Contains("1 certificate valid", PageKit.Plain(head));
        Assert.DoesNotContain("class=\"badge", head); Assert.DoesNotContain("203.0.113.5", head);
        var (_, page) = await kit.VisitAsync("/overview", admin);
        Assert.Contains("203.0.113.5", page);                                // in its card
        Assert.Single(Regex.Matches(page, "notice-state"));
    }

    [Fact]
    public async Task The_head_says_what_the_proxy_does_and_offers_the_one_step_that_belongs_to_it()
    {
        var (kit, proxy) = await ProxyKit.StartAsync();
        await using var _ = kit;
        var admin = await kit.AdminAsync();
        kit.App.Services.GetRequiredService<AccessLogReader>().Today.Load([]);
        // nothing applied, nothing to apply: ready
        var (_, ready) = await kit.PartAsync("/overview/head", admin);
        Assert.Contains("Ready", ready); Assert.DoesNotContain("class=\"btn", ready);
        // a route that waits for an apply: "1 change waiting" and a link to the apply page
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "www", host: "web");
        kit.App.Services.GetRequiredService<ProxyLive>().Touch();
        var (_, waiting) = await kit.PartAsync("/overview/head", admin);
        Assert.Matches("(change|changes) waiting", waiting); Assert.Contains("href=\"/apply\"", waiting);
        // the proxy does not answer: a fault, "check again" is a post, no rollback while there is no live revision
        proxy.Fake.Reachable = false;
        kit.App.Services.GetRequiredService<ProxyLive>().Touch();
        var (_, fault) = await kit.PartAsync("/overview/head", admin);
        Assert.Contains("Proxy does not answer", fault); Assert.Contains("action=\"/overview/recheck\"", fault); Assert.Contains("name=\"_token\"", fault);
        Assert.DoesNotContain("Roll back", fault);
        // "check again" throws the view away: the next look asks the proxy again
        var reads = proxy.Reads;
        var (post, _) = await kit.PostAsync("/overview/recheck", admin);
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode); Assert.Equal("/overview", PageKit.Location(post));
        await kit.PartAsync("/overview/head", admin);
        Assert.True(proxy.Reads > reads);
    }

    [Fact]
    public async Task What_the_page_names_for_the_script_exists_every_region_asks_a_part_that_answers_and_the_stream_is_mapped()
    {
        await using var kit = await StartAsync();
        var admin = await kit.AdminAsync();
        kit.App.Services.GetRequiredService<AccessLogReader>().Today.Load([]);
        var (_, html) = await kit.VisitAsync("/overview", admin);
        var mapped = kit.App.Services.GetRequiredService<Base.Web.LiveStreams>().Mapped.Select(m => m.Path).ToList();
        Assert.Contains("/api/live/overview", mapped); Assert.Contains("/api/live/log", mapped); Assert.Contains("/api/live/log-all", mapped);
        Assert.Contains(Base.Ui.NotifyHost.Stream, mapped);                                                 // the base maps the stream of the bell for every app
        Assert.Contains("/api/live/proxylog", mapped);                                                         // the log tab's stream (one address, a chip in the query)
        Assert.Contains("/api/live/catalog-jobs", mapped);                                                     // the base maps it for every app (base decision 995)
        Assert.Equal(6, mapped.Count);                                                                          // the one list of the streams the app maps (SEC-03)
        var stream = Regex.Match(html, "data-stream=\"([^\"]+)\"").Groups[1].Value;
        Assert.Contains(stream, mapped);
        var regions = Regex.Matches(html, "data-region=\"([a-z]+)\" data-src=\"([^\"]+)\"").Select(m => (Name: m.Groups[1].Value, Src: m.Groups[2].Value)).ToList();
        Assert.Equal(["head", "requests", "tiles", "requests", "tiles"], regions.Select(r => r.Name).ToArray());  // the names are the names of the events LiveBeat sends
        foreach (var (_, src) in regions) Assert.Equal(HttpStatusCode.OK, (await kit.PartAsync(src, admin)).Response.StatusCode);
        // the script of the page is a file of the app, and the regions never hold more than the part brings: a part answer is the markup of the region and nothing around it
        Assert.Contains("c/LiveRegion.js", html);
        var (_, head) = await kit.PartAsync("/overview/head", admin);
        Assert.StartsWith("<div class=\"notice", head);
        var (_, tiles) = await kit.PartAsync("/overview/tiles", admin);
        Assert.Equal(3, Regex.Matches(tiles, "<section class=\"card").Count);                                   // three cards; the fourth (requests) is its own region
    }

    [Fact]
    public async Task The_menus_badges_are_on_every_page_from_counts_in_memory_none_before_they_are_known_and_a_read_of_the_overview_keeps_them_current()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.DomainAsync("example.com");
        await kit.Data.ExecAsync("insert into blocks (id, address, reason, source, expires_at, created_at) values ($1, '198.51.100.9', 'Scanning', 'manual', now() + interval '2 hours', now())", default, Guid.CreateVersion7());
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('www.example.com', 'www.example.com', 'Test CA', now() - interval '80 days', now() + interval '2 days', '{www.example.com}', null, now())", default);
        var menu = kit.App.Services.GetRequiredService<Caddy.Live.MenuCounts>();
        // until the counts are read there is no badge (never a wrong one), on any page
        Assert.False(menu.Known);
        var (_, before) = await kit.VisitAsync("/routes", admin);
        Assert.DoesNotContain("nav-badge", before);
        // the start of the app reads them (the background service calls this); then a page that reads nothing of the kind shows them
        await menu.RefreshAsync(default);
        var (_, routes) = await kit.VisitAsync("/routes", admin);
        Assert.Matches("href=\"/domains\"[^>]*>.*?nav-badge count", routes.Replace("\n", ""));          // the certificate in trouble: a mark
        Assert.Matches("href=\"/protection\"[^>]*>.*?nav-badge count glyph", routes.Replace("\n", ""));          // the block of the last day: the small info icon
        // the numbers of a read of the overview are the newest: the block is released, the overview is read, and the icon is gone on the next page
        await kit.Data.ExecAsync("update blocks set released_at = now()", default);
        await kit.VisitAsync("/overview", admin);
        var (_, after) = await kit.VisitAsync("/routes", admin);
        Assert.DoesNotContain("nav-badge count glyph", after);
        Assert.Contains("nav-badge count", after);
    }
}
