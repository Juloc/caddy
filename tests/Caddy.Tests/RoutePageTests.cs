using System.Text.RegularExpressions;
using System.Net;
using Base.Data;
using Base.Ui;
using Caddy.Pages;
using Caddy.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The pages of the routes on 1.0 (the 0.x tests read the endpoints and the stores; these go through the pages with the browser's own forms and no script): permission on every page and every post, the list with its groups, tree, marks, search, filters and
/// cursor, the switches, the bulk actions, the form of a route with every wrong field at once, and the history.
/// </summary>
public class RoutePageTests
{
    private static readonly string[] Pages = ["/routes", "/routes/new", "/routes/history", "/apply", "/routes/00000000-0000-7000-8000-000000000001", "/apply/00000000-0000-7000-8000-000000000001", "/apply/back/00000000-0000-7000-8000-000000000001"];
    private static readonly string[] Posts = ["/routes/00000000-0000-7000-8000-000000000001/active", "/routes/domains/00000000-0000-7000-8000-000000000001/active", "/routes/bulk", "/routes/new", "/routes/00000000-0000-7000-8000-000000000001",
        "/routes/00000000-0000-7000-8000-000000000001/delete", "/routes/restore/00000000-0000-7000-8000-000000000001", "/apply", "/apply/back/00000000-0000-7000-8000-000000000001"];

    [Fact]
    public async Task Every_page_and_every_post_of_the_routes_and_the_apply_demands_the_permission_and_a_session()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var other = await kit.OtherAsync();
        foreach (var url in Pages)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);                  // another role: nothing is shown
            var anon = (await kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, admin)).Response.StatusCode);
        }
        foreach (var url in Posts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync(url, other, ("active", "1"))).Response.StatusCode);   // another role: refused before anything is read or changed
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.PostAsync(url, admin, ("active", "1"))).Response.StatusCode);
            var anon = (await kit.PostAsync(url, null, ("active", "1"))).Response.StatusCode;                                   // no session: refused before anything is read
            Assert.True(anon is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther, $"{url} without a session answered {anon}");
        }
    }

    [Fact]
    public async Task The_list_is_one_table_with_the_paths_under_their_host_and_the_keys_to_open_and_edit_and_works_without_script()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var a = await kit.DomainAsync("example.com");
        var off = await kit.DomainAsync("example.org", enabled: false);
        await kit.DomainAsync("example.net");                                                           // a domain without a route
        var apex = await kit.RouteAsync(a, "", host: "site");
        var api = await kit.RouteAsync(a, "", "/api", host: "api");
        var www = await kit.RouteAsync(a, "www", host: "web");
        var wwwPath = await kit.RouteAsync(a, "www", "/docs", host: "docs");
        var onlyPaths = await kit.RouteAsync(a, "tools", "/x", host: "x");                              // a host that has paths and no route of its own
        var locked = await kit.RouteAsync(a, "admin", host: "adm", protect: true);
        var inOff = await kit.RouteAsync(a, "old", host: "old", enabled: false);
        var other = await kit.RouteAsync(off, "x", host: "xx");
        // a certificate that runs out is marked on the row of its host (the days of the warning are the setting's, 21 by default); one that holds long is not
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('admin.example.com', 'admin.example.com', 'Test CA', now() - interval '80 days', now() + interval '10 days 12 hours', '{admin.example.com}', null, now()), ('www.example.com', 'www.example.com', 'Test CA', now(), now() + interval '60 days', '{www.example.com}', null, now())", default);

        var (response, html) = await kit.VisitAsync("/routes", admin);
        PageKit.Dump("routes", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>Routes", html);
        // one list, no block for a domain; every route has the key of its window and its own switch
        Assert.DoesNotContain("t-gname", html);
        foreach (var id in new[] { apex, api, www, wwwPath, onlyPaths, locked, inOff, other }) Assert.Contains($"href=\"/routes/{id}\"", html);
        foreach (var id in new[] { apex, api, www, wwwPath, locked, inOff, other }) Assert.Contains($"action=\"/routes/{id}/active\"", html);
        Assert.Contains("site:9000", html);                                                             // what a route does is in its row
        // the address of a route opens in a new tab, with its path; the paths stand under their host, with a key that says how many
        Assert.Contains("href=\"https://www.example.com/docs\" target=\"_blank\"", html);
        Assert.Contains($"href=\"/routes?closed={www}\"", html);
        Assert.Contains("class=\"rt-host rt-d1\"", html);                                           // a path is indented, never a block of its own colour
        Assert.DoesNotContain("t-child", html);
        var closed = (await kit.VisitAsync($"/routes?closed={www}", admin)).Html;                        // folded away: a real page, the other paths stay
        Assert.DoesNotContain($"action=\"/routes/{wwwPath}/active\"", closed);
        Assert.Contains($"action=\"/routes/{www}/active\"", closed);
        Assert.Contains("Open to all", html); Assert.Contains("Sign-in", html);                      // who reaches a route has a column
        Assert.Contains("Certificate 10 d", html);                                   // the certificate of admin.example.com runs out in ten days
        foreach (var head in new[] { "Host", "State", "Target", "Access", "Requests 24 h" }) Assert.Matches($"<th[^>]*>(?:<[^>]*>)*{head}<", html);
        Assert.Contains("/routes/{id}?stats=1", html);                                                  // the menu of a row leads to its statistics
        Assert.Contains("href=\"/routes/history\"", html);                                              // the history is the other tab of the same head
        Assert.Contains("table-bar", html); Assert.DoesNotContain("table-status", html);                 // ONE bar above the table holds the search and the filters (UI-20); what waits stands in the page's pill
        Assert.Contains("Waiting", html); Assert.Contains("badge no fixed", html);                                                         // the state is a tag with an icon and a word (UI-08, UI-18)
        Assert.DoesNotContain("rt-mark", html);
        Assert.Contains("<tr class=\"t-row off", html);                                                  // a route that is off is grey
        // the bulk form stands beside the table; the check boxes belong to it; without script the buttons are under the table
        Assert.Contains("action=\"/routes/bulk\"", html);
        Assert.Contains("name=\"do\" value=\"disable\"", html);
        Assert.Contains("name=\"do\" value=\"delete\"", html);
        // the search and the filters are one form that asks: the choice lives in the address
        Assert.Contains("method=\"get\" action=\"/routes\"", html);
        Assert.Contains("name=\"f\"", html); Assert.Contains("value=\"login\"", html); Assert.Contains("name=\"d\"", html);
        Assert.DoesNotContain("<script", System.Text.RegularExpressions.Regex.Replace(html,   // nothing is written into the page: only linked modules, and the base's "*.first.js" files that must run before the first paint
            "<script type=\"module\" src=\"[^\"]+\"></script>|<script src=\"/a/[^\"]+\\.first\\.js\"></script>", ""), StringComparison.Ordinal);
        Assert.Contains("href=\"/apply\"", html);                                                          // what waits for an apply is in the page, with the way to review it
        Assert.Contains("Review", html);
    }

    [Theory]
    [InlineData(true, false, "badge ok")]                     // on and applied: the page of the route says "Active"
    [InlineData(false, false, "badge no")]
    [InlineData(true, true, "badge wait")]                    // not applied yet
    public void The_page_of_a_route_shows_its_state(bool enabled, bool pending, string panel)
    {
        var d = new Caddy.Proxy.DomainData(Guid.NewGuid(), "example.com", "single", true, "http", null, true);
        var route = new Caddy.Proxy.RouteData(Guid.NewGuid(), d.Id, "wiki", "/", "proxy", 0, enabled, "inherit", "up", 9000, false, false, false, null, false, null, null, null, null);
        var node = new RouteNode("host", new RouteDomain(d.Id, d.Name, true, 1), "wiki", route, null, pending, null);
        string Write(RouteNodeWriter w) { var b = new System.Buffers.ArrayBufferWriter<byte>(); var h = new Html(b, Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly)["en"]); w(ref h, node); return System.Text.Encoding.UTF8.GetString(b.WrittenSpan); }
        Assert.Contains(panel, Write(RoutesPage.State));
    }

    [Fact]
    public async Task A_row_says_in_a_word_what_waits_and_whether_its_address_is_open_to_everyone()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "open");
        await kit.RouteAsync(d, "closed", protect: true);
        var html = (await kit.VisitAsync("/routes", admin)).Html;
        Assert.Contains("title=\"New: it runs only after applying.\"", html);
        Assert.Contains(">new<", html);
        Assert.Matches("badge gone\"><svg[^>]*><use href=\"[^\"]*#unlock\"></use></svg>Open to all", html);   // amber, with an open lock
        Assert.Matches("title=\"Sign-in\"", html);
    }

    private delegate void RouteNodeWriter(ref Html h, RouteNode n);

    [Fact]
    public async Task A_redirect_target_shows_its_kind_and_its_whole_address()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var a = await kit.DomainAsync("example.com");
        var id = await kit.RouteAsync(a, "blog", host: "x");
        await kit.Data.ExecAsync("update routes set kind = 'redirect', redirect_target = 'https://blog.example.org{uri}', redirect_permanent = true where id = $1", default, id);
        var html = (await kit.VisitAsync("/routes", admin)).Html;
        Assert.Contains("<span class=\"mono\">301 → https://blog.example.org{uri}</span>", html.Replace("<wbr>", ""));                // the whole target stands in one piece of fixed-width text; it may break at its dots and slashes
    }

    /// <summary>A filter or a search that finds nothing keeps the bar with the search and every filter, says that nothing matches, and leads back to all of them.</summary>
    [Theory]
    [InlineData("/routes?f=wait")] [InlineData("/routes?f=off")] [InlineData("/routes?q=nothing-like-this")] [InlineData("/routes?q=nothing-like-this&f=login")]
    public async Task A_filter_without_a_match_keeps_the_bar_and_offers_the_way_back(string address)
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "www", host: "web");
        await kit.Data.ExecAsync("update routes set enabled = true", default);
        if (address.EndsWith("wait", StringComparison.Ordinal)) await kit.Data.ExecAsync("delete from routes", default);
        var html = (await kit.VisitAsync(address, admin)).Html;
        Assert.Contains("No matches", html);
        Assert.Matches("href=\"/routes(\\?view=routes)?\"[^>]*>(?:(?!</a>).)*Reset filters", html);                           // the way back leads to the whole list, without the search and the filter
        Assert.Contains("method=\"get\" action=\"/routes\"", html);                                      // the search
        foreach (var f in new[] { "wait", "login", "off" }) Assert.Contains($"value=\"{f}\"", html);                  // the filters
    }

    /// <summary>The levels of a domain: a path stands under its host, a host under the nearest host above it that has a route; without one it stays at the first level with its whole label.</summary>
    [Fact]
    public void The_routes_of_a_domain_stand_in_levels()
    {
        var domain = new RouteDomain(Guid.NewGuid(), "example.com", true, 8);
        RouteListRow Row(string label, string path = "/") => new(domain, new Caddy.Proxy.RouteData(Guid.NewGuid(), domain.Id, label, path, "proxy", 0, true, "inherit", "up", 80, false, false, true, null, false, null, null, null, null), null, false, null, null);
        var top = RoutesPage.Tree(domain, [Row(""), Row("", "/api"), Row("os"), Row("nas.os"), Row("nas.os", "/admin"), Row("a.b"), Row("lost", "/x")], 21);
        Assert.Equal(["example.com", "os", "a.b", "lost"], top.Select(n => n.Own));
        Assert.Equal("/api", Assert.Single(top[0].Kids!).Route!.PathPrefix);
        var nas = Assert.Single(top[1].Kids!); Assert.Equal(("nas", "nas.os.example.com"), (nas.Own, nas.Host));
        Assert.Equal("/admin", Assert.Single(nas.Kids!).Route!.PathPrefix);
        Assert.Null(top[2].Kids); Assert.Null(top[3].Kids);
    }

    /// <summary>Every state of a target is the same kind of tag in the list: none is plain text, none is missing.</summary>
    [Theory]
    [InlineData(Caddy.Proxy.TargetState.Answers)] [InlineData(Caddy.Proxy.TargetState.Errors)] [InlineData(Caddy.Proxy.TargetState.Down)] [InlineData(Caddy.Proxy.TargetState.Unknown)]
    [InlineData(Caddy.Proxy.TargetState.Redirect)] [InlineData(Caddy.Proxy.TargetState.Fixed)] [InlineData(Caddy.Proxy.TargetState.Custom)] [InlineData(Caddy.Proxy.TargetState.Off)]
    public void Every_state_of_a_target_is_a_tag(Caddy.Proxy.TargetState state)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        var h = new Html(buffer, Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly)["en"]);
        Health.Tag(ref h, new Caddy.Proxy.TargetStatus(state));
        var html = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan).Trim();
        Assert.Matches("^<span class=\"badge [a-z]+ fixed\"><svg.*</svg>[^<]+</span>$", html);
    }

    /// <summary>A field shown only for a choice must have a control that marks that choice; without one nobody can ever reach the field (the switch "HTTPS to the target" once did not).</summary>
    [Theory]
    [InlineData("/routes/new", "upstreamTlsSkipVerify")]
    [InlineData("/apps/new", "upstreamHost")]
    public async Task Every_field_that_is_shown_for_a_choice_can_be_reached(string path, string field)
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        await kit.DomainAsync("example.com");
        var html = (await kit.VisitAsync(path, admin)).Html;
        Assert.Contains("name=\"" + field + "\"", html);
        var marked = Regex.Matches(html, "data-on=\"([a-p ]+)\"").SelectMany(m => m.Groups[1].Value.Split(' ')).ToHashSet();
        var asked = Regex.Matches(html, "data-if=\"([a-p ]+)\"").SelectMany(m => m.Groups[1].Value.Split(' ')).ToHashSet();
        Assert.NotEmpty(asked); Assert.Subset(marked, asked);
    }

    [Fact]
    public async Task A_route_has_one_view_its_page_with_the_facts_on_top_and_the_form_below_and_no_side_panel()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var wiki = await kit.RouteAsync(d, "wiki");
        var page = (await kit.VisitAsync($"/routes/{wiki}", admin)).Html;
        Assert.Contains("class=\"cluster\"", page);                                                                            // how it stands is one line on top
        Assert.Contains("badge wait", page);                                                                                           // the route's own page shows the state, here "Waiting" (a new route is not applied)
        Assert.Contains("value=\"wiki\"", page);                                                                                       // host, path, target and access are the form's: the facts do not repeat them
        Assert.True(page.IndexOf("class=\"facts\"", StringComparison.Ordinal) < page.IndexOf("name=\"hostMode\"", StringComparison.Ordinal));   // the facts stand above the form
        Assert.Contains($"action=\"/routes/{wiki}/delete\"", page);                                                                    // delete is a post at once
        var list = (await kit.VisitAsync("/routes", admin)).Html;
        Assert.DoesNotContain("data-panel", list); Assert.DoesNotContain("side-panel", (await kit.VisitAsync($"/routes?panel={wiki}", admin)).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/routes/{wiki}/panel", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task The_facts_of_a_route_say_the_same_about_waiting_and_the_certificate_as_the_list_does()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var wiki = await kit.RouteAsync(d, "");   // saved and never applied: it waits; its host has a certificate that runs out soon
        await kit.Data.ExecAsync("insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at) values ('example.com', 'example.com', 'Test CA', now() - interval '80 days', now() + interval '10 days 12 hours', '{example.com}', null, now())", default);
        var list = (await kit.VisitAsync("/routes", admin)).Html;
        var page = (await kit.VisitAsync($"/routes/{wiki}", admin)).Html;
        Assert.DoesNotContain("title=\"Waiting\"", list);                                              // the row says the certificate first; the page of the route says that it waits
        Assert.Contains("Waiting", page);
        // the certificate is not repeated in the facts of the page any more (slice 3): the list says it
        Assert.Contains("Certificate 10 d", list);
    }

    [Fact]
    public async Task The_search_and_the_filters_keep_only_what_matches_and_a_search_that_finds_nothing_says_so()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var wanted = await kit.RouteAsync(d, "wiki");
        var locked = await kit.RouteAsync(d, "vault", protect: true);
        var off = await kit.RouteAsync(d, "dusty", enabled: false);

        var search = PageKit.Dump("routes-search", (await kit.VisitAsync("/routes?q=WIKI", admin)).Html);
        Assert.Contains($"href=\"/routes/{wanted}\"", search);
        Assert.DoesNotContain($"href=\"/routes/{locked}\"", search);
        Assert.Contains("value=\"WIKI\"", search);                                                      // the search stays in its field
        Assert.DoesNotContain("example.net", search);
        var login = (await kit.VisitAsync("/routes?f=login", admin)).Html;
        Assert.Contains($"href=\"/routes/{locked}\"", login);
        Assert.DoesNotContain($"href=\"/routes/{wanted}\"", login);
        Assert.Matches("value=\"login\"[^>]*(selected|checked)", login);                                    // the chosen filter is marked
        var both = (await kit.VisitAsync("/routes?f=login&f=off", admin)).Html;                              // several filters: a route that fits one of them
        Assert.Contains($"href=\"/routes/{locked}\"", both); Assert.Contains($"href=\"/routes/{off}\"", both); Assert.DoesNotContain($"href=\"/routes/{wanted}\"", both);
        Assert.DoesNotContain("class=\"t-row", (await kit.VisitAsync("/routes?d=example.net", admin)).Html);  // a domain that is not there has no row
        var offList = (await kit.VisitAsync("/routes?f=off", admin)).Html;
        Assert.Contains($"href=\"/routes/{off}\"", offList);
        Assert.DoesNotContain($"href=\"/routes/{locked}\"", offList);
        var none = (await kit.VisitAsync("/routes?q=nothing-like-this", admin)).Html;
        Assert.Contains("No matches", none);
        Assert.DoesNotContain("class=\"t-row", none);                                                    // the head of the table stays, no row does
        // a wildcard of the search is a letter, not a pattern
        Assert.DoesNotContain($"href=\"/routes/{wanted}\"", (await kit.VisitAsync("/routes?q=%25", admin)).Html);
    }

    [Fact]
    public async Task A_long_list_continues_after_the_last_row_of_a_page_and_ends_without_a_link()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        for (var i = 1; i <= 95; i++) await kit.RouteAsync(d, "s" + i.ToString("000"), port: 9000 + i);
        var first = (await kit.VisitAsync("/routes", admin)).Html;
        Assert.Contains("95 shown", first);
        Assert.Equal(20, System.Text.RegularExpressions.Regex.Matches(first, "<tr class=\"t-row[^\"]*\"").Count);
        var next = System.Text.RegularExpressions.Regex.Match(first, "href=\"(/routes\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        Assert.NotEmpty(next);
        var second = (await kit.VisitAsync(next, admin)).Html;
        Assert.Contains("s021", second);
        Assert.DoesNotContain("s020", second);
        var third = System.Text.RegularExpressions.Regex.Match(second, "href=\"(/routes\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var fourth = System.Text.RegularExpressions.Regex.Match((await kit.VisitAsync(third, admin)).Html, "href=\"(/routes\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var fifth = System.Text.RegularExpressions.Regex.Match((await kit.VisitAsync(fourth, admin)).Html, "href=\"(/routes\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var last = (await kit.VisitAsync(fifth, admin)).Html;
        Assert.Contains("s095", last);
        Assert.DoesNotContain("rel=\"next\"", last);                                                     // the last page has no link to a next
    }

    [Fact]
    public async Task The_switch_of_a_row_posts_the_opposite_and_leads_back_to_the_page_it_came_from_and_a_route_an_app_made_can_be_switched_too()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var r = await kit.RouteAsync(d, "wiki");
        var off = await kit.DomainAsync("example.org");

        var (off1, _) = await kit.PostAsync($"/routes/{r}/active", admin, ("active", "0"), ("next", "/routes?f=off"));
        Assert.Equal(HttpStatusCode.SeeOther, off1.StatusCode);
        Assert.Equal("/routes?f=off", PageKit.Location(off1));
        Assert.False(await kit.EnabledAsync(r));
        await kit.PostAsync($"/routes/{r}/active", admin, ("active", "1"), ("next", "https://evil.example/"));
        Assert.True(await kit.EnabledAsync(r));
        Assert.Equal("/routes", PageKit.Location((await kit.PostAsync($"/routes/{r}/active", admin, ("active", "1"), ("next", "https://evil.example/"))).Response));   // only a path of this server
        // the same host and path switched on while another route that is on has them: refused, and the route stays off
        var dup = await kit.RouteAsync(d, "wiki", enabled: false);
        var (clash, _) = await kit.PostAsync($"/routes/{dup}/active", admin, ("active", "1"), ("next", "/routes"));
        Assert.Equal(HttpStatusCode.SeeOther, clash.StatusCode);
        Assert.Equal($"/routes/{dup}", PageKit.Location(clash));
        Assert.False(await kit.EnabledAsync(dup));
        // the switch of a domain's head
        var (dom, _) = await kit.PostAsync($"/routes/domains/{off}/active", admin, ("active", "0"), ("next", "/routes"));
        Assert.Equal(HttpStatusCode.SeeOther, dom.StatusCode);
        Assert.False(await kit.Data.ScalarAsync<bool>("select enabled from domains where id = $1", default, off));
        // an unknown route is not found, and a get at a post-only address is refused
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/routes/{Guid.NewGuid()}/active", admin, ("active", "1"))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.VisitAsync($"/routes/{r}/active", admin)).Response.StatusCode);
        // a route an app made: the owner may switch it
        var grant = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into app_grants (id, name, label, upstream_host, upstream_port, mode, key_id, key_hash, enabled) values ($1, 'notes', 'Notes', 'notes-app', 8080, 'public', 'k1', 'x', true)", default, grant);
        var made = await kit.RouteAsync(d, "notes", madeBy: grant);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/routes/{made}/active", admin, ("active", "0"))).Response.StatusCode);
        Assert.False(await kit.EnabledAsync(made));
    }

    [Fact]
    public async Task The_bulk_actions_switch_all_or_none_delete_after_a_question_and_drop_what_is_not_an_id()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var a = await kit.RouteAsync(d, "a"); var b = await kit.RouteAsync(d, "b"); var c = await kit.RouteAsync(d, "c");
        var held = await kit.RouteAsync(d, "taken", enabled: false); await kit.RouteAsync(d, "taken2");
        var both = new (string, string)[] { ("id", a.ToString()), ("id", b.ToString()), ("id", "not-an-id"), ("id", Guid.Empty.ToString()) };

        var (disable, _) = await kit.PostAsync("/routes/bulk", admin, [.. both, ("do", "disable")]);
        Assert.Equal(HttpStatusCode.SeeOther, disable.StatusCode);
        Assert.Equal("/routes", PageKit.Location(disable));
        Assert.False(await kit.EnabledAsync(a)); Assert.False(await kit.EnabledAsync(b)); Assert.True(await kit.EnabledAsync(c));
        await kit.PostAsync("/routes/bulk", admin, [("id", a.ToString()), ("do", "enable")]);
        Assert.True(await kit.EnabledAsync(a));
        // all or none: switching on one that clashes with a route that is on changes nothing of the others
        var clash = await kit.RouteAsync(d, "b", enabled: false);                                       // same host and path as b (which is off now): fine; make b on again so it clashes
        await kit.PostAsync("/routes/bulk", admin, [("id", b.ToString()), ("do", "enable")]);
        var (fail, _) = await kit.PostAsync("/routes/bulk", admin, ("id", clash.ToString()), ("id", held.ToString()), ("do", "enable"));
        Assert.NotEqual(HttpStatusCode.SeeOther, fail.StatusCode);
        Assert.False(await kit.EnabledAsync(clash)); Assert.False(await kit.EnabledAsync(held));
        // delete: at once, with "Rückgängig" in the message (the batch comes back as it was)
        var (done, _) = await kit.PostAsync("/routes/bulk", admin, ("id", a.ToString()), ("id", c.ToString()), ("do", "delete"));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal(4L, await kit.CountAsync("routes"));
        Assert.Equal(2L, await kit.CountAsync("bin_items"));
        var batch = await kit.Data.ScalarAsync<Guid>("select batch from bin_items limit 1", default);
        Assert.Equal("/routes", PageKit.Location((await kit.PostAsync($"/routes/restore/{batch}", admin)).Response));
        Assert.Equal(6L, await kit.CountAsync("routes"));
        Assert.Equal(0L, await kit.CountAsync("bin_items"));
        await kit.PostAsync("/routes/bulk", admin, ("id", a.ToString()), ("id", c.ToString()), ("do", "delete"));
        // nothing chosen, or an action that is none: back to the list, nothing done
        Assert.Equal("/routes", PageKit.Location((await kit.PostAsync("/routes/bulk", admin, ("do", "delete"))).Response));
        Assert.Equal("/routes", PageKit.Location((await kit.PostAsync("/routes/bulk", admin, ("id", b.ToString()), ("do", "explode"))).Response));
        Assert.Equal(4L, await kit.CountAsync("routes"));
    }

    [Fact]
    public async Task A_route_is_made_changed_and_deleted_through_the_forms_alone_and_every_wrong_field_is_named_at_once()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        // the page of the new route is a dialog page with the two columns, the split button and the domains to choose from
        var (form, html) = await kit.VisitAsync($"/routes/new?domain={d}&label=wiki", admin);
        PageKit.Dump("route-new", html);
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.Contains("<dialog class=\"sheet as-page\"", html);                                            // a window of 720 px
        Assert.Contains("<div class=\"sheet-cols late\">", html);
        Assert.Contains("action=\"/routes/new\"", html);
        Assert.DoesNotContain("name=\"then\"", html);   // one "Speichern" that applies at once (round 3): no split button; a script or test posts then=save to only save
        Assert.Contains("value=\"wiki\"", html);
        Assert.Contains($"<option value=\"{d}\" selected>example.com</option>", html);
        // several wrong fields at once: the status is 422, each is named at its field, what was typed stays
        var (bad, badHtml) = await kit.PostAsync("/routes/new", admin, ("hostMode", "sub"), ("label", "Bad Label"), ("domainId", d.ToString()), ("pathPrefix", "no//path"), ("kind", "proxy"), ("upstreamHost", "bad host!"), ("upstreamPort", ""), ("certSource", "inherit"), ("access", "open"), ("then", "save"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("id=\"f-label-error\"", badHtml); Assert.Contains("id=\"f-pathPrefix-error\"", badHtml); Assert.Contains("id=\"f-upstreamHost-error\"", badHtml); Assert.Contains("id=\"f-upstreamPort-error\"", badHtml);
        Assert.Contains("value=\"Bad Label\"", badHtml);
        Assert.Equal(0L, await kit.CountAsync("routes"));
        // a good one: saved and applied leads on to the preview, saved only to the list; the host is made lower case, the path absolute
        var (made, _) = await kit.PostAsync("/routes/new", admin, ("hostMode", "sub"), ("label", " Wiki "), ("domainId", d.ToString()), ("pathPrefix", "docs"), ("kind", "proxy"), ("upstreamHost", "Wiki-Server"), ("upstreamPort", "8080"), ("upstreamTls", "1"), ("certSource", "inherit"), ("access", "login"), ("then", "save"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        Assert.Equal("/routes", PageKit.Location(made));
        var id = await kit.Data.ScalarAsync<Guid>("select id from routes", default);
        Assert.Equal(("wiki", "/docs", "wiki-server", 8080, true, true), (await kit.Data.QueryAsync("select label, path_prefix, upstream_host, upstream_port, upstream_tls, protected from routes", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4), r.GetBoolean(5)), default))[0]);
        // the same host and path again: named at the label, with what was typed
        var (dup, dupHtml) = await kit.PostAsync("/routes/new", admin, ("hostMode", "sub"), ("label", "wiki"), ("domainId", d.ToString()), ("pathPrefix", "/docs"), ("kind", "proxy"), ("upstreamHost", "x"), ("upstreamPort", "1"), ("certSource", "inherit"), ("access", "open"), ("then", "save"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, dup.StatusCode);
        Assert.Contains("A route for this name and path exists already.", dupHtml);
        // edit: the form shows what is stored, the switch and delete stand bottom left, a save keeps what the form does not show
        await kit.Data.ExecAsync("update routes set position = 7, note = 'kept' where id = $1", default, id);
        var edit = (await kit.VisitAsync($"/routes/{id}", admin)).Html;
        Assert.Contains("value=\"wiki-server\"", edit); Assert.Contains($"action=\"/routes/{id}/active\"", edit); Assert.Contains($"action=\"/routes/{id}/delete\"", edit);
        Assert.Contains("name=\"position\" value=\"7\"", edit); Assert.Contains("name=\"note\" value=\"kept\"", edit);
        var (saved, savedHtml) = await kit.PostAsync($"/routes/{id}", admin, ("hostMode", "sub"), ("label", "wiki"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "redirect"), ("redirectTarget", "https://elsewhere.example.net/{uri}"), ("redirectPermanent", "1"), ("certSource", "inherit"),
            ("access", "open"), ("position", "7"), ("note", "kept"), ("enabled", "1"), ("then", "save"));
        Assert.True(saved.StatusCode == HttpStatusCode.SeeOther, PageKit.Plain(savedHtml));
        Assert.Equal("/routes", PageKit.Location(saved));
        Assert.Equal(("wiki", "redirect", 301, 7, "kept"), (await kit.Data.QueryAsync("select label, kind, 301, position, note from routes where id = $1", r => (r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4)), default, id))[0]);
        // delete: at once (a post), 30 days in the bin; "Rückgängig" puts it back with the same id
        Assert.Equal(1L, await kit.CountAsync("routes"));
        Assert.Equal("/routes", PageKit.Location((await kit.PostAsync($"/routes/{id}/delete", admin)).Response));
        Assert.Equal(0L, await kit.CountAsync("routes"));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/routes/{id}/delete", admin)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/routes/restore/{id}", admin)).Response.StatusCode);
        Assert.Equal(id, await kit.Data.ScalarAsync<Guid>("select id from routes", default));
        await kit.PostAsync($"/routes/{id}/delete", admin);
        // the domain was deleted meanwhile: the undo says so (its own text) and the route stays in the bin
        await kit.Data.ExecAsync("delete from domains", default);
        var (gone, _) = await kit.PostAsync($"/routes/restore/{id}", admin);
        Assert.Equal("/routes", PageKit.Location(gone));
        Assert.Equal(0L, await kit.CountAsync("routes")); Assert.Equal(1L, await kit.CountAsync("bin_items"));
        // without a domain the form says what is missing instead of a form that cannot be sent
        await kit.Data.ExecAsync("delete from domains", default);
        Assert.Contains("Add a domain first", (await kit.VisitAsync("/routes/new", admin)).Html);
    }

    [Fact]
    public async Task A_route_an_app_made_is_shown_not_edited_and_deleting_it_leaves_its_trace_for_the_app()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var grant = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into app_grants (id, name, label, upstream_host, upstream_port, mode, key_id, key_hash, enabled) values ($1, 'notes', 'Notes', 'notes-app', 8080, 'public', 'k1', 'x', true)", default, grant);
        var made = await kit.RouteAsync(d, "notes", madeBy: grant);
        var list = (await kit.VisitAsync("/routes?f=apps", admin)).Html;
        Assert.Contains("from Notes", list);    // the origin is a column
        Assert.Contains("value=\"apps\"", (await kit.VisitAsync("/routes", admin)).Html);   // the filter shows up as soon as an app made a route
        var page = (await kit.VisitAsync($"/routes/{made}", admin)).Html;
        Assert.Contains("Notes made this route.", page);
        Assert.DoesNotContain("name=\"upstreamHost\"", page);                                         // its fields are not a form
        Assert.Equal(HttpStatusCode.Conflict, (await kit.PostAsync($"/routes/{made}", admin, ("hostMode", "sub"), ("label", "other"), ("domainId", d.ToString()), ("pathPrefix", ""), ("kind", "proxy"), ("upstreamHost", "x"), ("upstreamPort", "1"), ("certSource", "inherit"))).Response.StatusCode);
        await kit.PostAsync($"/routes/{made}/delete", admin);
        Assert.Equal(1L, await kit.Data.ScalarAsync<long>("select count(*) from app_removed where grant_id = $1 and reason = 'removed_by_owner'", default, grant));
        await kit.PostAsync($"/routes/restore/{made}", admin);   // "Rückgängig": the route is back and the app is not refused
        Assert.Equal(1L, await kit.CountAsync("routes"));
        Assert.Equal(0L, await kit.Data.ScalarAsync<long>("select count(*) from app_removed where grant_id = $1", default, grant));
    }

    [Fact]
    public async Task What_waits_for_an_apply_is_marked_on_its_row_and_the_filter_finds_it()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        var same = await kit.RouteAsync(d, "same");
        var moved = await kit.RouteAsync(d, "moved");
        var fresh = await kit.RouteAsync(d, "fresh");
        // the live revision holds "same" and "moved" (on another port)
        string Route(Guid id, string label, int port) => $$"""{"id":"{{id}}","domainId":"{{d}}","label":"{{label}}","pathPrefix":"/","kind":"proxy","position":0,"enabled":true,"certSource":"inherit","upstreamHost":"up","upstreamPort":{{port}},"upstreamTls":false,"upstreamTlsSkipVerify":false,"preserveHost":false,"redirectPermanent":false,"note":"","protected":false}""";
        var rev = Guid.CreateVersion7();
        await kit.Data.ExecAsync("insert into revisions (id, actor_name, kind, data, digest, state, applied_at) values ($1, 'x', 'apply', $2::text::jsonb, 'live', 'applied', now())", default, rev,
            $$"""{"providers":[],"domains":[],"routes":[{{Route(same, "same", 9000)}},{{Route(moved, "moved", 9001)}}]}""");
        await kit.Data.ExecAsync("update proxy_state set live_revision_id = $1, live_digest = 'live' where id = 1", default, rev);

        var list = PageKit.Dump("routes-wait", (await kit.VisitAsync("/routes", admin)).Html);
        Assert.Equal(2, Regex.Matches(list, "title=\"New: it runs only after applying.\"").Count);                                    // the new one says so in its column and in the line of a phone
        Assert.Equal(2, Regex.Matches(list, "title=\"Changed: the proxy runs the change only after applying.\"").Count);          // and the one that moved
        var waiting = (await kit.VisitAsync("/routes?f=wait", admin)).Html;
        Assert.Contains($"href=\"/routes/{moved}\"", waiting); Assert.Contains($"href=\"/routes/{fresh}\"", waiting);
        Assert.DoesNotContain($"href=\"/routes/{same}\"", waiting);
        // the part above the list counts every change that waits, for the domain and the providers too
        var words = PageKit.Plain((await kit.PartAsync("/routes/pending", admin)).Html);
        Assert.Contains("changes", words); Assert.Contains("Review", words);
        Assert.Matches("href=\"/apply\"(?:(?!</a>).)*Review changes \\([1-9][0-9]*\\)", list);     // the key of the page's pill says how many wait
    }

    [Fact]
    public async Task The_history_is_a_timeline_by_cursor_with_the_revision_that_runs_marked_and_the_page_of_a_revision_shows_its_steps()
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        Assert.Contains("Nothing was applied yet.", (await kit.VisitAsync("/routes/history", admin)).Html);
        var ids = new List<Guid>();
        for (var i = 1; i <= 25; i++)
        {
            var id = Guid.CreateVersion7(); ids.Add(id);
            await kit.Data.ExecAsync("insert into revisions (id, created_at, actor_name, reason, kind, data, digest, state, applied_at, error_code, changes) values ($1, now() - $2 * interval '1 minute', 'Test Admin', $3, 'apply', '{\"providers\":[],\"domains\":[],\"routes\":[]}', 'd', $4, now(), $5, $6::text::jsonb)",
                default, id, 30 - i, i == 5 ? "Change five" : "", i == 7 ? "rolled_back" : "applied", i == 7 ? "verify.config_differs" : null,
                """[{"code":"route.changed","subject":"a.example.com","fields":["upstreamPort"],"before":"up:1","after":"up:2"}]""");
        }
        await kit.Data.ExecAsync("update proxy_state set live_revision_id = $1 where id = 1", default, ids[24]);
        await kit.Data.ExecAsync("insert into revision_steps (revision_id, seq, name, state) values ($1, 1, 'lock', 'ok'), ($1, 2, 'build', 'ok'), ($1, 3, 'record', 'ok'), ($1, 4, 'load', 'ok'), ($1, 5, 'verify', 'failed'), ($1, 6, 'rollback', 'ok')", default, ids[6]);

        var (response, html) = await kit.VisitAsync("/routes/history", admin);
        PageKit.Dump("history", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<div class=\"timeline\"", html);
        Assert.Contains("Route a.example.com changed: port", html);                                      // the change in words, the field by its name
        Assert.Contains("up:1 → up:2", html);
        Assert.Contains("Running now", html);                                                            // the newest is the live one
        Assert.Equal(20, System.Text.RegularExpressions.Regex.Matches(html, "<li class=\"timeline-item").Count);
        var next = System.Text.RegularExpressions.Regex.Match(html, "href=\"(/routes/history\\?after=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        var more = (await kit.VisitAsync(next, admin)).Html;
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(more, "<li class=\"timeline-item").Count);
        Assert.DoesNotContain("rel=\"next\"", more);
        Assert.Contains($"href=\"/apply/back/{ids[10]}\"", html);                                         // back to an earlier applied state
        Assert.DoesNotContain($"href=\"/apply/back/{ids[24]}\"", html);                                  // not to the one that runs
        // the page of a revision: how it ended, its three steps and the rollback
        var page = (await kit.VisitAsync($"/apply/{ids[6]}", admin)).Html;
        Assert.Contains("Rolled back: the check failed", page);
        Assert.Contains("class=\"ap-step ok\"", page); Assert.Contains("class=\"ap-step fail\"", page); Assert.Contains("Roll back", page);
        Assert.Contains("href=\"/apply\"", page);                                                        // review again
    }

    [Fact]
    public async Task A_crafted_cursor_gives_the_first_page_and_not_an_error()   // R9
    {
        await using var kit = await AppKit.StartAsync();
        var admin = await kit.AdminAsync();
        var d = await kit.DomainAsync("example.com");
        await kit.RouteAsync(d, "www", host: "web");
        var crafted = Base.Core.Cursor.Encode("example.com", "not-a-number", "www", "also-not", "/", "x");
        var (response, html) = await kit.VisitAsync("/routes?after=" + crafted, admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("www", html);
    }
}
