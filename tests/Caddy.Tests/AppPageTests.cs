using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Caddy.Apps;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The pages of the apps of the family on 1.0 (the 0.x JavaScript pages had no test of their own; <c>AppFlowTests</c> keeps testing the rules, the store and the door): permission on every page and every post, the list, the app's own page, the form with every wrong field at once,
/// the key shown once (and only once), the new key with and without the ten minutes of the old one, the switch with its question, and the delete. Everything an app sends is shown as text only.
/// </summary>
public sealed partial class AppPageTests
{
    [GeneratedRegex(@"cdy_[0-9a-f]{10}_[A-Za-z0-9_-]+")]
    private static partial Regex Key();

    private static async Task<(AppKit Kit, Person Admin, Guid Domain)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return (kit, await kit.AdminAsync(), await kit.DomainAsync("example.com"));
    }

    private static async Task<(GrantView Grant, string Key)> GrantAsync(AppKit kit, Guid domain, string name = "pages", string label = "Pages", bool anyName = false, string mode = "public", int max = 20)
    {
        var made = await kit.App.Services.GetRequiredService<AppStore>().CreateAsync(new GrantInput(name, label, name + "-host", 8081, false, mode, [domain], anyName ? [] : ["preview", "site-*"], anyName, max, 20));
        Assert.True(made.Ok);
        return made.Value;
    }

    private static async Task<HttpStatusCode> DoorAsync(AppKit kit, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/apps/v1/grant");
        request.Headers.Add("Authorization", "Bearer " + key);
        return (await kit.Client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    [Fact]
    public async Task Every_page_and_every_post_of_the_apps_demands_the_permission_and_a_session_and_the_settings_pages_too()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var other = await kit.OtherAsync();
        var id = (await GrantAsync(kit, domain)).Grant.Id;
        string[] pages = ["/apps", "/apps/new", $"/apps/{id}", $"/apps/{id}/edit", $"/apps/{id}/key", $"/apps/{id}/off", "/settings/proxy"];
        string[] posts = ["/apps/new", $"/apps/{id}/edit", $"/apps/{id}/delete", $"/apps/{id}/restore", $"/apps/{id}/key", $"/apps/{id}/off", $"/apps/{id}/active", "/settings/proxy?g=certs"];
        foreach (var url in pages)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, other)).Response.StatusCode);                     // another role: nothing is shown
            var anon = (await kit.VisitAsync(url, null)).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{url} without a session answered {anon}");
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.VisitAsync(url, admin)).Response.StatusCode);
        }
        foreach (var url in posts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync(url, other, ("active", "0"))).Response.StatusCode);       // refused before anything is read or changed
            Assert.NotEqual(HttpStatusCode.Forbidden, (await kit.PostAsync(url, admin, ("active", "1"))).Response.StatusCode);
            var anon = (await kit.PostAsync(url, null, ("active", "0"))).Response.StatusCode;
            Assert.True(anon is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.SeeOther, $"{url} without a session answered {anon}");
        }
        // the settings page itself is the person's own (any signed-in person), and shows no way to the proxy's pages to another role
        var (viewer, viewerHtml) = await kit.VisitAsync("/settings", other);
        Assert.Equal(HttpStatusCode.OK, viewer.StatusCode);
        Assert.DoesNotContain("/settings/proxy", viewerHtml);
        Assert.Contains("/settings/appearance", viewerHtml);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.VisitAsync("/settings", null)).Response.StatusCode);
        Assert.Equal(0, await kit.CountAsync("app_audit"));
    }

    [Fact]
    public async Task The_list_shows_every_app_with_its_rules_its_use_and_what_waits_and_the_row_folds_open_to_what_it_may_do_without_script()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (pages, key) = await GrantAsync(kit, domain, label: "Pages <b>site</b>");
        var (minis, _) = await GrantAsync(kit, domain, "minis", "Minis", anyName: true, mode: "protected", max: 3);
        await kit.RouteAsync(domain, "preview", host: "pages-host", madeBy: pages.Id);
        await kit.RouteAsync(domain, "site-x", host: "pages-host", madeBy: pages.Id);
        await kit.App.Services.GetRequiredService<AppStore>().SetEnabledAsync(minis.Id, false);

        var (response, html) = await kit.VisitAsync("/apps", admin);
        PageKit.Dump("apps", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1 class=\"page-title\">Apps</h1>", html);
        Assert.Contains("Pages &lt;b&gt;site&lt;/b&gt;", html);                               // what an app calls itself is text, never markup (SEC-05)
        Assert.DoesNotContain("<b>site</b>", html);
        Assert.Contains($"href=\"/apps/{pages.Id}\"", html);
        Assert.Contains("preview, site-*", html);                                              // the names it may take, as the fold's facts
        Assert.Contains("Any free name", html);
        Assert.Contains("2 waiting", html);                                                    // the live revision holds none of its two routes
        Assert.Contains($"action=\"/apps/{pages.Id}/active\"", html);                          // the switch is a small form
        Assert.Contains($"action=\"/apps/{minis.Id}/active\"", html);
        Assert.Matches("data-fold-set=\"fold-apps\" data-off=\"1\"", html);                                         // an app that is off is grey
        Assert.Contains($"href=\"/apps/{pages.Id}/key\"", html);
        Assert.Contains($"href=\"/apps/{pages.Id}/edit\"", html);
        Assert.Contains("href=\"/apps/new\"", html);
        Assert.DoesNotContain(key, html);                                                      // a key is never in a page after the one that showed it
        Assert.DoesNotContain(pages.KeyId + "_", html);
        Assert.Contains(pages.KeyId, html);                                                    // only the visible id of the key
    }

    [Fact]
    public async Task A_route_the_proxy_runs_as_it_is_saved_does_not_wait_and_one_that_differs_from_the_live_one_or_is_to_be_removed_does()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, _) = await GrantAsync(kit, domain);
        var live = await kit.RouteAsync(domain, "preview", host: "pages-host", madeBy: grant.Id);
        var changed = await kit.RouteAsync(domain, "site-x", host: "pages-host", madeBy: grant.Id, protect: false);
        var removing = await kit.RouteAsync(domain, "old", host: "pages-host", madeBy: grant.Id);
        // what the proxy runs now: these three as they are saved
        var revisions = kit.App.Services.GetRequiredService<Caddy.Proxy.RevisionStore>();
        var rev = await revisions.InsertAsync(new Caddy.Proxy.NewRevision(null, "test", "", "apply", null, await kit.App.Services.GetRequiredService<Caddy.Proxy.ProxyStore>().SnapshotAsync(), null, "d" + Guid.NewGuid().ToString("N"), "applying", null, null), default);
        await revisions.SealAppliedAsync(rev.Id, rev.Digest, default);
        var (_, none) = await kit.VisitAsync("/apps", admin);
        Assert.DoesNotContain("waiting", none);                                                // all three are live as saved
        Assert.Contains("<strong>3</strong> of 20", none);
        // the owner of the route changes who may open it (the proxy runs the old rule), and one route is asked to be removed
        await kit.Data.ExecAsync("update routes set protected = true where id = $1", default, changed);
        await kit.Data.ExecAsync("update routes set removal_asked = true where id = $1", default, removing);
        var (_, two) = await kit.VisitAsync("/apps", admin);
        Assert.Contains("2 waiting", two);
        var (_, detail) = await kit.VisitAsync($"/apps/{grant.Id}", admin);
        Assert.Contains("asked for", detail);                                                  // a changed rule is asked for again
        Assert.Contains("certificate on its way", detail);                                      // the route that is live as saved is waiting for its certificate, not for the owner
        Assert.Contains("being removed", detail);
        Assert.True(await kit.EnabledAsync(live));
    }

    [Fact]
    public async Task Without_an_app_the_page_says_so_and_offers_the_first_step()
    {
        var (kit, admin, _) = await StartAsync();
        await using var _ = kit;
        var (_, html) = await kit.VisitAsync("/apps", admin);
        Assert.Contains("No app connected", html);
        Assert.Contains("href=\"/apps/new\"", html);
    }

    [Fact]
    public async Task A_new_app_is_made_by_the_form_and_its_key_is_shown_once_in_the_answer_of_the_post_and_never_again()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (_, form) = await kit.VisitAsync("/apps/new", admin);
        Assert.Contains($"value=\"{domain}\"", form);                                          // the domains are check boxes under one name
        var (response, html) = await kit.PostAsync("/apps/new", admin, ("name", "Pages"), ("label", "Pages"), ("upstreamHost", "pages-host"), ("upstreamPort", "8081"), ("domainIds", domain.ToString()), ("names", "list"),
            ("patterns", "preview, site-*"), ("mode", "public"), ("maxRoutes", "5"), ("newNamesPerDay", ""), ("changesPerDay", "50"));
        PageKit.Dump("apps-key", html);
        html = html.Replace("<wbr>", "");                                                       // the copy part breaks long texts at / . - _ (base 2.0.1-dev.89), nothing is added to what is copied
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var key = Key().Match(html).Value;
        Assert.NotEmpty(key);
        Assert.Contains("only now", html);
        Assert.Contains("http://caddy-app:8080", html);                                        // where to enter it
        Assert.Contains("data-copy", html.Replace("<b-copy", "data-copy"));                    // the copy button's element
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, key));                            // it is a real key
        // stored as its hash only; the grant is as the form said
        Assert.Equal(1, await kit.CountAsync("app_grants"));
        Assert.Equal(("pages", 5, 20, 50), await ReadAsync(kit, "name, max_routes, new_names_per_day, changes_per_day"));
        Assert.DoesNotContain(key, await kit.Data.ScalarAsync<string>("select row_to_json(g)::text from app_grants g", default) ?? "");
        // never again: not in the list, the app's own page, its form, the question for a new key
        var id = await kit.Data.ScalarAsync<Guid>("select id from app_grants", default);
        foreach (var url in new[] { "/apps", $"/apps/{id}", $"/apps/{id}/edit", $"/apps/{id}/key" })
            Assert.DoesNotContain(key, (await kit.VisitAsync(url, admin)).Html);
        // a reload of the answer is the form again: the key is in no address and in no later request
        Assert.DoesNotContain(key, (await kit.VisitAsync("/apps/new", admin)).Html);
    }

    private static async Task<(string, int, int, int)> ReadAsync(AppKit kit, string columns)
    {
        await using var cmd = kit.Data.CreateCommand($"select {columns} from app_grants");
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
    }

    [Fact]
    public async Task A_form_that_is_wrong_shows_every_wrong_field_at_once_with_what_was_typed_and_makes_nothing()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (empty, html) = await kit.PostAsync("/apps/new", admin, ("label", "x"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        foreach (var field in new[] { "name", "upstreamHost", "upstreamPort", "domainIds" }) Assert.Contains($"id=\"f-{field}-error\"", html);
        Assert.DoesNotContain("f-label-error", html);
        Assert.Contains("value=\"x\"", html);                                                  // what was typed stays
        Assert.DoesNotContain("cdy_", html);
        // a name that is taken stands at the name; a domain that does not exist and numbers that are no numbers at their fields
        await GrantAsync(kit, domain);
        var (taken, takenHtml) = await kit.PostAsync("/apps/new", admin, ("name", "pages"), ("label", "Again"), ("upstreamHost", "h"), ("upstreamPort", "1"), ("domainIds", domain.ToString()), ("names", "any"), ("mode", "public"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.StatusCode);
        Assert.Contains("An app with this name exists already.", takenHtml);
        var (bad, badHtml) = await kit.PostAsync("/apps/new", admin, ("name", "other"), ("label", "Other"), ("upstreamHost", "h"), ("upstreamPort", "x"), ("domainIds", Guid.NewGuid().ToString()), ("names", "list"), ("patterns", "a.b"), ("mode", "both"),
            ("maxRoutes", "9999"), ("changesPerDay", "zero"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        foreach (var field in new[] { "upstreamPort", "domainIds", "patterns", "maxRoutes", "changesPerDay" }) Assert.Contains($"id=\"f-{field}-error\"", badHtml);
        Assert.Equal(1, await kit.CountAsync("app_grants"));
    }

    [Fact]
    public async Task The_page_of_an_app_says_each_limit_with_its_use_today_and_the_form_still_edits_them()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var made = await kit.App.Services.GetRequiredService<AppStore>().CreateAsync(new GrantInput("docker", "Docker", null, null, false, "any", [domain], [], true, 100, 30, 60, GrantKinds.Installer));
        var grant = made.Value.Grant;
        await kit.RouteAsync(domain, "ai", host: "ai", madeBy: grant.Id);
        await kit.RouteAsync(domain, "todo", host: "todo", madeBy: grant.Id);
        // one new name, one move, one change and an old row (more than a day ago, not counted): 1 new name and 3 changes today
        await kit.Data.ExecAsync("insert into app_audit (at, grant_id, key_id, address, call, host, result) values (now(), $1, 'k', '192.0.2.5', 'PUT /routes/{host}', 'ai.example.com', 'created'), (now(), $1, 'k', '192.0.2.5', 'PUT /routes/{host}', 'todo.example.com', 'moved'), (now(), $1, 'k', '192.0.2.5', 'PUT /routes/{host}', 'todo.example.com', 'changed'), (now() - interval '30 hours', $1, 'k', '192.0.2.5', 'PUT /routes/{host}', 'old.example.com', 'created')", default, grant.Id);
        var (response, html) = await kit.VisitAsync($"/apps/{grant.Id}", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = Regex.Replace(text, @"\s+", " ");
        Assert.Contains("Routes 2 of 100", text);
        Assert.Contains("New names today 1 of 30", text);
        Assert.Contains("Changes today 3 of 60", text);
        // they stay editable where they were: the form of the app, in the fold of the limits, with what the grant has
        var (_, form) = await kit.VisitAsync($"/apps/{grant.Id}/edit", admin);
        Assert.Contains("name=\"maxRoutes\"", form); Assert.Contains("value=\"100\"", form); Assert.Contains("value=\"30\"", form); Assert.Contains("value=\"60\"", form);
        // a new grant says what an empty field gets, for both kinds
        var (_, blank) = await kit.VisitAsync("/apps/new", admin);
        Assert.Contains("20 / 20 / 100", blank); Assert.Contains("100 / 30 / 100", blank);
    }

    [Fact]
    public async Task The_page_of_an_app_shows_its_routes_in_the_words_of_their_states_the_hosts_it_was_refused_and_its_last_calls()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, _) = await GrantAsync(kit, domain);
        await kit.RouteAsync(domain, "preview", host: "pages-host", madeBy: grant.Id);
        var removing = await kit.RouteAsync(domain, "old", host: "pages-host", madeBy: grant.Id);
        await kit.Data.ExecAsync("update routes set removal_asked = true where id = $1", default, removing);
        var off = await kit.RouteAsync(domain, "off", host: "pages-host", madeBy: grant.Id, enabled: false);
        await kit.Data.ExecAsync("insert into app_removed (grant_id, host, reason, at) values ($1, '<i>www</i>.example.com', 'name_not_allowed', now())", default, grant.Id);
        await kit.Data.ExecAsync("insert into app_audit (at, grant_id, key_id, address, call, host, result) values (now(), $1, 'k', '192.0.2.5', 'PUT /routes/{host}', 'preview.example.com', 'refused:name_not_allowed'), (now(), $1, 'k', '192.0.2.5', 'GET /routes', null, 'ok'), (now(), $1, 'k', '192.0.2.5', 'GET /grant', null, 'ok'), (now() - interval '1 hour', $1, 'k', '192.0.2.5', 'GET /grant', null, 'unauthorized')", default, grant.Id);

        var (response, html) = await kit.VisitAsync($"/apps/{grant.Id}", admin);
        PageKit.Dump("app", html);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1 class=\"page-title\">Pages</h1>", html);
        Assert.Contains("preview.example.com", html);
        Assert.Contains("asked for", html);                                                    // not live yet
        Assert.Contains("being removed", html);
        Assert.Contains("removed by you", html);                                               // a route the owner switched off
        Assert.Contains("name not allowed", html);                                             // the reason of the refused host
        Assert.Contains("&lt;i&gt;www&lt;/i&gt;.example.com", html);                          // a host an app sent is text
        Assert.DoesNotContain("<i>www</i>", html);
        Assert.Contains("asked for", html); Assert.Contains("listed routes", html); Assert.Contains("connection tested", html);
        Assert.DoesNotContain("wrong key", html);                                              // a wrong-key call is counted (AppDetail.WrongKeyCalls), not listed
        Assert.Contains($"href=\"/apps/{grant.Id}/key\"", html);
        Assert.Contains($"href=\"/apps/{grant.Id}/edit\"", html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.VisitAsync($"/apps/{Guid.NewGuid()}", admin)).Response.StatusCode);
    }

    [Fact]
    public async Task Editing_changes_the_name_shown_the_domains_the_names_and_the_limits_and_never_the_id_the_target_or_the_access()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var second = await kit.DomainAsync("example.org");
        var (grant, key) = await GrantAsync(kit, domain, mode: "protected");
        var (_, form) = await kit.VisitAsync($"/apps/{grant.Id}/edit", admin);
        Assert.Contains("pages-host:8081", form);                                              // what stays is said
        Assert.DoesNotContain("name=\"upstreamHost\"", form);                                  // and has no field
        var (response, _) = await kit.PostAsync($"/apps/{grant.Id}/edit", admin, ("name", "other"), ("label", "Pages 2"), ("upstreamHost", "evil"), ("upstreamPort", "1"), ("mode", "public"), ("domainIds", domain.ToString()), ("domainIds", second.ToString()),
            ("names", "any"), ("maxRoutes", "7"), ("newNamesPerDay", "8"), ("changesPerDay", "9"));
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/apps", PageKit.Location(response));
        var now = (await kit.App.Services.GetRequiredService<AppStore>().FindAsync(grant.Id))!;
        Assert.Equal(("pages", "Pages 2", "pages-host", 8081, "protected", true, 7, 8, 9), (now.Name, now.Label, now.UpstreamHost, now.UpstreamPort, now.Mode, now.AnyName, now.MaxRoutes, now.NewNamesPerDay, now.ChangesPerDay));
        Assert.Equal(2, now.Domains.Count);
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, key));                            // the key is the same
        // a domain that the app holds a route on cannot be taken out: it stands at the field, nothing changes
        await kit.RouteAsync(second, "x", host: "pages-host", madeBy: grant.Id);
        var (refused, html) = await kit.PostAsync($"/apps/{grant.Id}/edit", admin, ("label", "Pages 3"), ("domainIds", domain.ToString()), ("names", "any"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("The app holds routes on a domain you took out.", html);
        Assert.Equal("Pages 2", (await kit.App.Services.GetRequiredService<AppStore>().FindAsync(grant.Id))!.Label);
    }

    [Fact]
    public async Task A_new_key_is_asked_for_first_a_visit_makes_nothing_and_the_old_key_lives_ten_more_minutes_or_ends_at_once()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, oldKey) = await GrantAsync(kit, domain);
        var (visit, question) = await kit.VisitAsync($"/apps/{grant.Id}/key", admin);
        Assert.Equal(HttpStatusCode.OK, visit.StatusCode);
        Assert.Contains("Old key works 10 more minutes", question);                           // the two choices are on the page
        Assert.Contains("Old key ends now", question);
        Assert.Contains("name=\"overlap\"", question);
        Assert.DoesNotContain("cdy_", question);
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, oldKey));
        var (_, shown) = await kit.PostAsync($"/apps/{grant.Id}/key", admin, ("overlap", "yes"));
        var key2 = Key().Match(shown).Value;
        Assert.NotEmpty(key2);
        Assert.NotEqual(oldKey, key2);
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, key2));
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, oldKey));                         // the overlap
        var (_, now) = await kit.PostAsync($"/apps/{grant.Id}/key", admin, ("overlap", "no"));
        var key3 = Key().Match(now).Value;
        Assert.Equal(HttpStatusCode.OK, await DoorAsync(kit, key3));
        Assert.Equal(HttpStatusCode.Unauthorized, await DoorAsync(kit, key2));                 // none: the old one stops at once
        Assert.Equal(HttpStatusCode.Unauthorized, await DoorAsync(kit, oldKey));
        Assert.DoesNotContain(key3, (await kit.VisitAsync($"/apps/{grant.Id}", admin)).Html);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/apps/{Guid.NewGuid()}/key", admin, ("overlap", "yes"))).Response.StatusCode);
    }

    [Fact]
    public async Task Switching_an_app_off_asks_first_a_visit_changes_nothing_and_the_answer_goes_back_only_to_a_page_of_this_server()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, _) = await GrantAsync(kit, domain);
        var route = await kit.RouteAsync(domain, "preview", host: "pages-host", madeBy: grant.Id);
        var store = kit.App.Services.GetRequiredService<AppStore>();
        // the switch form posts "the opposite": off asks, and nothing has changed yet
        var (off, _) = await kit.PostAsync($"/apps/{grant.Id}/active", admin, ("active", "0"), ("next", "/apps"));
        Assert.Equal(HttpStatusCode.SeeOther, off.StatusCode);
        Assert.Equal($"/apps/{grant.Id}/off?next=%2Fapps", PageKit.Location(off));
        Assert.True((await store.FindAsync(grant.Id))!.Enabled);
        var (question, html) = await kit.VisitAsync($"/apps/{grant.Id}/off?next=%2Fapps", admin);
        Assert.Equal(HttpStatusCode.OK, question.StatusCode);
        Assert.Contains("Switch off this app?", html);
        Assert.True((await store.FindAsync(grant.Id))!.Enabled);
        Assert.True(await kit.EnabledAsync(route));
        // a next that is another server's address is dropped
        var (done, _) = await kit.PostAsync($"/apps/{grant.Id}/off", admin, ("next", "//evil.example/x"));
        Assert.Equal("/apps", PageKit.Location(done));
        Assert.False((await store.FindAsync(grant.Id))!.Enabled);
        Assert.False(await kit.EnabledAsync(route));                                           // its routes are off in the tables
        // on again is at once
        var (on, _) = await kit.PostAsync($"/apps/{grant.Id}/active", admin, ("active", "1"), ("next", "/apps?after=x"));
        Assert.Equal("/apps?after=x", PageKit.Location(on));
        Assert.True((await store.FindAsync(grant.Id))!.Enabled);
        var (foreign, _) = await kit.PostAsync($"/apps/{grant.Id}/active", admin, ("active", "1"), ("next", "https://evil.example/"));
        Assert.Equal("/apps", PageKit.Location(foreign));
    }

    [Fact]
    public async Task Deleting_an_app_is_at_once_with_undo_and_is_refused_while_it_holds_routes_and_its_key_stops_working_with_it()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, key) = await GrantAsync(kit, domain);
        var route = await kit.RouteAsync(domain, "preview", host: "pages-host", madeBy: grant.Id);
        Assert.Contains($"action=\"/apps/{grant.Id}/delete\"", (await kit.VisitAsync($"/apps/{grant.Id}/edit", admin)).Html);   // the button posts at once
        var (refused, _) = await kit.PostAsync($"/apps/{grant.Id}/delete", admin);
        Assert.Equal($"/apps/{grant.Id}", PageKit.Location(refused));                          // with routes: back to the app, which says so
        Assert.Equal(1, await kit.CountAsync("app_grants"));
        await kit.Data.ExecAsync("delete from routes where id = $1", default, route);
        await kit.Data.ExecAsync("insert into app_audit (at, grant_id, key_id, call, result) select now(), id, key_id, 'SEED', 'ok' from app_grants where id = $1", default, grant.Id);
        await kit.Data.ExecAsync("insert into app_removed (grant_id, host, reason) values ($1, 'old.example.com', 'removed_by_owner')", default, grant.Id);
        var (done, _) = await kit.PostAsync($"/apps/{grant.Id}/delete", admin);
        Assert.Equal("/apps", PageKit.Location(done));
        Assert.Equal(0, await kit.CountAsync("app_grants"));
        Assert.Equal(HttpStatusCode.Unauthorized, await DoorAsync(kit, key));
        // "Rückgängig": the app comes back with its key
        Assert.Equal("/apps", PageKit.Location((await kit.PostAsync($"/apps/{grant.Id}/restore", admin)).Response));
        Assert.Equal(1, await kit.CountAsync("app_grants"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await DoorAsync(kit, key));
        Assert.Equal(1L, await kit.Data.ScalarAsync<long>("select count(*) from app_audit where grant_id = $1 and call = 'SEED'", default, grant.Id));        // its history is linked to it again
        Assert.Equal(1L, await kit.Data.ScalarAsync<long>("select count(*) from app_removed where grant_id = $1 and host = 'old.example.com'", default, grant.Id));
        Assert.Equal(1L, await kit.Data.ScalarAsync<long>("select count(*) from app_grant_domains where grant_id = $1", default, grant.Id));
    }

    [Fact]
    public async Task An_app_is_not_restored_with_fewer_domains_and_a_taken_name_says_so()
    {
        var (kit, admin, domain) = await StartAsync();
        await using var _ = kit;
        var (grant, _) = await GrantAsync(kit, domain);
        await kit.PostAsync($"/apps/{grant.Id}/delete", admin);
        await kit.Data.ExecAsync("delete from domains where id = $1", default, domain);
        var (missing, html) = await kit.PostAsync($"/apps/{grant.Id}/restore", admin);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Contains("deleted meanwhile", PageKit.Plain(html));
        Assert.Equal(0, await kit.CountAsync("app_grants"));                                    // nothing was restored
        Assert.Equal(1L, await kit.CountAsync("bin_items"));                                    // and it is still in the bin
        await kit.Data.ExecAsync("update bin_items set extra = jsonb_set(extra, '{domains}', '[]')", default);
        await kit.Data.ExecAsync("insert into app_grants (id, name, label, upstream_host, upstream_port, mode, key_id, key_hash, enabled) select gen_random_uuid(), payload ->> 'name', 'Other', 'x', 80, 'public', 'k9', 'x', true from bin_items", default);
        var (taken, _) = await kit.PostAsync($"/apps/{grant.Id}/restore", admin);
        Assert.Equal("/apps", PageKit.Location(taken));                                         // the message is its own text (ap.undo_name_taken)
        Assert.Equal(1L, await kit.CountAsync("bin_items"));
    }
}
