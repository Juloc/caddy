using System.Net;
using System.Text.RegularExpressions;
using Base.Ui;
using StartApp.Items;

namespace Base.Tests;

/// <summary>
/// The shell of 1.0 (SHELL-01): the frame every page of a signed-in person gets by default, its places that follow the permissions, the person menu that needs no script, the person's light, language and colour
/// that arrive with the first byte, and the budget of the list page with the shell around it (the shell reads nothing of its own).
/// </summary>
public partial class ShellTests
{
    private static readonly Guid Mine = Guid.Parse("01930000-0000-7000-8000-000000000001");

    private static Base.Web.BaseAppOptions WithWritePlace(Base.Web.BaseAppOptions o) =>
        o with { Places = [.. o.Places, new Place("/items/new", "items.new", Ic.Plus, "items.write")] };

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Viewer)> StartAsync(TestDb db, Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null)
    {
        var kit = await StartAppKit.StartAsync(db, options: options);
        return (kit, await kit.AddPersonAsync("Test Person", "member"), await kit.AddPersonAsync("Test Viewer", "viewer", "en"));
    }

    private static async Task<string> Page(StartAppKit kit, string url, TestPerson who) => await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, who.Token)));

    [GeneratedRegex("""<a class="nav-item" href="([^"]+)"[^>]*?( aria-current="page")?>""")]
    private static partial Regex NavItems();

    [GeneratedRegex("""<a class="(?:tab|menu-item)" href="([^"]+)" data-nav="[^"]*"[^>]*?( aria-current="page")?>""")]   // the places of the pill: every place is a slot (decision 806)
    private static partial Regex Tabs();

    [Fact]
    public async Task A_page_of_a_signed_in_person_gets_the_shell_and_a_door_page_and_an_error_page_do_not()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        var html = await Page(kit, "/", member);
        foreach (var part in new[] { "<div class=\"shell\">", "<aside class=\"side\">", "<header class=\"shell-head\">", "<main class=\"shell-main\" id=\"main\" tabindex=\"-1\">", "<nav class=\"shell-tabs", "class=\"tabs-scroll\"", "class=\"skip\" href=\"#main\"" })
            Assert.Contains(part, html);
        // the page head: one title (h1), a second line
        Assert.Single(Regex.Matches(html, "<h1 "));
        Assert.Contains("<h1 class=\"page-title\">Merkliste</h1><p class=\"page-sub\">", html);
        Assert.Contains("<title>Merkliste · Start App</title>", html);

        var door = await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/sign-in")));
        Assert.DoesNotContain("shell", door);
        var notFound = new HttpRequestMessage(HttpMethod.Get, "/no-such-page");
        notFound.Headers.Add("Accept", "text/html");
        Assert.DoesNotContain("class=\"shell", await StartAppKit.Html(await kit.Client.SendAsync(notFound)));
    }

    [Fact]
    public async Task The_action_bar_of_a_page_stands_in_the_top_bar_with_one_main_action()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with { ActionsDock = false });
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 2);

        var html = await Page(kit, "/timeline", member);
        Assert.DoesNotContain("class=\"action-bar", html);                       // no bar of its own in the page
        Assert.DoesNotContain("pill-act", html);                                  // nothing floats above the pill
        Assert.Matches("""<header class="shell-head[^"]*">.*<div class="top-acts" role="group"[^>]*><a class="btn go top-act round top-main" href="/items/new[^"]*"[^>]*><svg[^>]*>.*?</svg><span class="act-label">[^<]+</span></a>""", html);
        Assert.Contains("class=\"page-acts\"", html);                            // a computer: the same in the page's own head
    }

    [Fact]
    public async Task A_bar_in_pill_mode_is_written_in_the_top_bar_and_the_other_actions_are_behind_the_three_dots()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with { ActionsDock = false });
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 2);

        var html = await Page(kit, "/", member);
        Assert.DoesNotContain("class=\"action-bar float-bar action-pill\"", html);        // no floating pill of the page: its actions are in the head
        Assert.Contains("class=\"action-bar float-bar action-pill in-head-wide sel-only\"", html);   // only the selection floats, on a computer
        Assert.Contains("page-more-btn", html);                                   // the other actions are behind the "⋮"
        Assert.Matches(@"id=""head-more""[^>]*>[^\n]*?href=""/items/import""", html);   // on a phone they open above the bell, the settings and the account
        Assert.Contains("href=\"/items/new\"", html);
    }

    [Fact]
    public async Task The_places_follow_the_permissions_and_the_current_place_is_marked()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db, WithWritePlace);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 1);

        // the member may write: the place "New entry" is there; the viewer may not: it is not shown, in the side menu and in the pill alike
        var memberPage = await Page(kit, "/", member);
        var viewerPage = await Page(kit, "/", viewer);
        Assert.Equal(["/", "/ask", "/files", "/items/new", "/overview", "/settings", "/timeline"], NavItems().Matches(memberPage).Select(m => m.Groups[1].Value).Order().ToArray());
        Assert.Equal(["/", "/ask", "/files", "/overview", "/settings", "/timeline"], NavItems().Matches(viewerPage).Select(m => m.Groups[1].Value).Order().ToArray());
        Assert.Equal(["/", "/ask", "/files", "/items/new", "/overview", "/settings", "/timeline"], Tabs().Matches(memberPage).Select(m => m.Groups[1].Value).Order().ToArray());
        Assert.Equal(["/", "/ask", "/files", "/overview", "/settings", "/timeline"], Tabs().Matches(viewerPage).Select(m => m.Groups[1].Value).Order().ToArray());

        // the current place: the list holds the list and the entry's page; the settings hold themselves; the longest matching path decides
        string[] Current(string html) => NavItems().Matches(html).Where(m => m.Groups[2].Success).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["/"], Current(memberPage));
        Assert.Equal(["/settings"], Current(await Page(kit, "/settings", member)));
        Assert.Equal(["/"], Current(await Page(kit, "/items/" + await db.ScalarAsync<Guid>("select id from sk_items limit 1"), member)));
        Assert.Equal(["/items/new"], Current(await Page(kit, "/items/new", member)));
        // the settings are no slot of the phone's pill (they are in the ⋮ menu, decision 482): nothing in the pill is marked there
        Assert.Equal(["/settings"], Tabs().Matches(await Page(kit, "/settings", member)).Where(m => m.Groups[2].Success).Select(m => m.Groups[1].Value).ToArray());     // the settings are the last slot of the bar and the current one under them
    }

    private static Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions> WithPlaces(int extra) =>
        o => o with { Places = [.. o.Places, .. Enumerable.Range(1, extra).Select(n => new Place("/more" + n, "nav.items", Ic.Plus, "items.read"))] };

    [Theory]
    [InlineData(1)]   // six places
    [InlineData(4)]   // nine places
    public async Task The_pill_of_a_phone_writes_every_place_as_a_slot_and_has_no_More_slot_and_no_popover(int extra)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, WithPlaces(extra));
        await using var _ = kit;
        var html = await Page(kit, "/", member);
        var pill = html[html.IndexOf("<nav class=\"shell-tabs", StringComparison.Ordinal)..];
        pill = pill[..pill.IndexOf("</nav>", StringComparison.Ordinal)];
        var slots = Regex.Matches(pill, "<a class=\"tab\" href=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(6 + extra, slots.Length);                                  // the five places of the start app, the added ones and the settings as the last slot (a member has no administration)
        Assert.Equal("/settings", slots[^1]);
        for (var n = 1; n <= extra; n++) Assert.Contains("/more" + n, slots);
        Assert.Equal(slots.Length, Regex.Matches(pill, "class=\"tab\"").Count);   // nothing else is a slot
        Assert.DoesNotContain("shell-tabs many", pill);                         // the soft edge is the row's own CSS, no class
        foreach (var gone in new[] { "tab-more", "tabs-more", "popover", "menu-item" }) Assert.DoesNotContain(gone, pill);
        Assert.DoesNotContain("tabs-more", html);
    }

    [Fact]
    public async Task A_page_may_name_the_place_that_holds_it_but_only_one_the_person_may_see()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db, WithWritePlace);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 1);
        await kit.SeedItemsAsync(viewer.Id, 1);
        string[] Marked(string html) => NavItems().Matches(html).Where(m => m.Groups[2].Success).Select(m => m.Groups[1].Value).ToArray();
        string[] MarkedTabs(string html) => Tabs().Matches(html).Where(m => m.Groups[2].Success).Select(m => m.Groups[1].Value).ToArray();
        var own = "/items/" + await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", member.Id);
        var viewers = "/items/" + await db.ScalarAsync<Guid>("select id from sk_items where user_id = $1", viewer.Id);

        // no Place: the longest match as before
        Assert.Equal(["/"], Marked(await Page(kit, own, member)));
        // a named place that is visible holds the page: in the side list and in the pill alike
        var named = await Page(kit, own + "?from=/timeline", member);
        Assert.Equal(["/timeline"], Marked(named));
        Assert.Equal(["/timeline"], MarkedTabs(named));
        // a place this person may not see (the viewer has no "New entry"), an unknown path and a foreign address fall back to the longest match, and never fail
        Assert.Equal(["/items/new"], Marked(await Page(kit, own + "?from=/items/new", member)));
        foreach (var from in new[] { "/items/new", "/nope", "/settings/installation", "https://example.com/timeline", "//example.com", "/timeline&from=/ask" })
        {
            var response = await kit.Client.SendAsync(kit.Get(viewers + "?from=" + Uri.EscapeDataString(from), viewer.Token));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await StartAppKit.Html(response);
            Assert.Equal(["/"], Marked(html));
            Assert.Equal(["/"], MarkedTabs(html));
        }
        // given twice, the value is not used
        Assert.Equal(["/"], Marked(await Page(kit, own + "?from=/timeline&from=/ask", member)));
    }

    [Fact]
    public async Task With_ActionsDock_on_by_default_the_actions_and_the_selection_bar_are_one_dock_and_without_it_the_page_head_keeps_them()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 2);

        var on = await Page(kit, "/", member);
        var dock = Regex.Match(on, """<div class="action-bar float-bar action-pill actions-dock".*?</b-pillsel>\s*</div>""", RegexOptions.Singleline).Value;
        Assert.NotEmpty(dock);
        Assert.Contains("dock-acts", dock);                                  // the main action and the three dots
        Assert.Contains("href=\"/items/new\"", dock);
        Assert.Contains("<b-pillsel class=\"pill-sel\"", dock);                // the SAME dock holds the selection pill (count and bulk actions)
        Assert.Contains("pill-sel-clear", dock);
        Assert.DoesNotContain("page-acts", on);                              // not also in the page's head
        Assert.DoesNotContain("sel-only", on);                               // no second bar
        Assert.Contains("top-acts", on);                                     // a phone keeps the top bar

        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var (off, member2, _) = await StartAsync(db2, o => o with { ActionsDock = false });
        await using var _2 = off;
        await off.SeedItemsAsync(member2.Id, 2);
        var plain = await Page(off, "/", member2);
        Assert.DoesNotContain("actions-dock", plain);
        Assert.Contains("page-acts", plain);
        Assert.Contains("sel-only", plain);
    }

    [Fact]
    public void The_address_of_a_place_may_carry_a_fragment_which_the_match_of_the_current_place_ignores()
    {
        Assert.True(ShellFrame.Fits("/bookings", "/bookings#today"));
        Assert.True(ShellFrame.Fits("/bookings/42", "/bookings#today"));
        Assert.True(ShellFrame.Fits("/bookings", "/bookings"));
        Assert.False(ShellFrame.Fits("/bookingsx", "/bookings#today"));
        Assert.False(ShellFrame.Fits("/other", "/bookings#today"));
        Assert.True(ShellFrame.Fits("/", "/#top"));                              // the home place with a fragment
        Assert.Equal("/bookings", ShellFrame.WithoutFragment("/bookings#today"));
        Assert.Equal("/bookings", ShellFrame.WithoutFragment("/bookings"));
        // a place is still a path of this server with its fragment
        Assert.Single(new ShellInfo("App", new Glyph("<path d=\"M0 0\"/>"), [new Place("/bookings#today", "t.a", Ic.Plus, "x")], false).Places);
    }

    [Fact]
    public async Task The_profile_is_one_link_to_the_notifications_and_the_settings_list_ends_with_sign_out()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        // the profile is ONE link to the notifications page (decision 868): no button, no menu, no popover, no bell; settings, administration and sign-out are places and areas, not lines of a person menu
        var html = await Page(kit, "/", member);
        Assert.DoesNotContain("<button class=\"person\"", html);
        Assert.DoesNotContain("person-button", html);
        Assert.DoesNotContain("foot-menu", html);
        Assert.DoesNotContain("popovertarget=\"foot-menu\"", html);
        Assert.DoesNotContain("head-bell", html);
        Assert.DoesNotContain("notif-line", html);
        Assert.Matches("""<a class="nav-item person-row" href="/notifications" data-profile="row">""", html);
        Assert.Matches("""<a class="btn icon-only mb-av" href="/notifications" data-profile="avatar" aria-label="[^"]+" title="[^"]+">""", html);
        Assert.Equal(2, Regex.Matches(html, "href=\"/notifications\"").Count);        // the row (a computer) and the avatar (a phone); nothing else leads there
        // the phone's list of areas ends with the same sign out; the shell head has the way back at the left with the title beside it
        var settings = await Page(kit, "/account", member);
        Assert.Contains("class=\"shell-head has-back\"", settings);
        Assert.Matches("""<nav class="area-list".*?<button class="area-item nav-signout" type="submit">""", await Page(kit, "/settings", member));
    }

    [Fact]
    public async Task The_light_and_the_language_forms_write_the_setting_and_the_next_page_carries_them_on_the_root_element()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        Assert.Contains("<html lang=\"de\" data-radius=", await Page(kit, "/", member));         // no choice yet: the default language, the device's light (no attribute)

        var dark = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("scheme", "dark"), new("next", "/settings")]));
        Assert.Equal(HttpStatusCode.SeeOther, dark.StatusCode);
        Assert.Equal("/settings", dark.Headers.Location!.OriginalString);
        Assert.Equal("\"dark\"", await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'scheme'", member.Id));
        var page = await Page(kit, "/settings", member);
        Assert.Contains("<html lang=\"de\" data-scheme=\"dark\" data-radius=", page);           // from the first byte: no flash, no script

        var english = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("lang", "en"), new("next", "/")]));
        Assert.Equal(HttpStatusCode.SeeOther, english.StatusCode);
        Assert.Equal("\"en\"", await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'lang'", member.Id));
        var again = await Page(kit, "/", member);
        Assert.Contains("<html lang=\"en\" data-scheme=\"dark\" data-radius=", again);
        Assert.Contains("Things to remember", again);

        // back to the device's light: "auto" writes no attribute
        await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("scheme", "auto"), new("next", "/")]));
        Assert.Contains("<html lang=\"en\" data-radius=", await Page(kit, "/", member));
    }

    private static string[] LookAttributes(string html)
    {
        var tag = Regex.Match(html, "<html [^>]*>").Value;
        return new[] { "radius", "density", "elevation", "font", "cards", "lists" }.Select(n => Regex.Match(tag, $"data-{n}=\"([^\"]*)\"") is { Success: true } m ? m.Groups[1].Value : "").ToArray();
    }

    [Fact]
    public async Task Every_kind_of_page_carries_the_four_steps_of_the_look_and_the_look_of_the_app_shows_up()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;
        string[] today = ["round", "airy", "soft", "inter-tight", "soft", "rows"];       // no Look set: the look of base 1.x
        var notFound = new HttpRequestMessage(HttpMethod.Get, "/no-such-page");
        notFound.Headers.Add("Accept", "text/html");
        Assert.Equal(today, LookAttributes(await Page(kit, "/", member)));                                              // a page of the shell
        Assert.Equal(today, LookAttributes(await StartAppKit.Html(await kit.Client.SendAsync(kit.Get("/sign-in")))));   // a page of the door
        Assert.Equal(today, LookAttributes(await StartAppKit.Html(await kit.Client.SendAsync(notFound))));              // an error page

        await using var db2 = await TestDb.CreateAsync(migrate: false);
        var (own, person, _) = await StartAsync(db2, o => o with { Look = new Look(Radius.Soft, Density.Compact, Elevation.None, Font.Plex, CardVariant.Flat, ListVariant.Dense) });
        await using var _2 = own;
        string[] theirs = ["soft", "compact", "none", "plex", "flat", "dense"];
        var missing = new HttpRequestMessage(HttpMethod.Get, "/no-such-page");
        missing.Headers.Add("Accept", "text/html");
        Assert.Equal(theirs, LookAttributes(await Page(own, "/", person)));
        // the font preloaded is the face of the look, not always Inter Tight
        var theirPage = await Page(own, "/", person);
        Assert.Contains("IBMPlexSansVariable.woff2", theirPage);
        Assert.DoesNotContain("InterTightVariable.woff2", theirPage);
        Assert.Contains("rel=\"preload\"", theirPage);
        var today1 = await Page(kit, "/", member);
        Assert.Contains("InterTightVariable.woff2", today1);
        Assert.DoesNotContain("IBMPlexSansVariable.woff2", today1);
        Assert.Equal(theirs, LookAttributes(await StartAppKit.Html(await own.Client.SendAsync(own.Get("/sign-in")))));
        Assert.Equal(theirs, LookAttributes(await StartAppKit.Html(await own.Client.SendAsync(missing))));
    }

    [Fact]
    public async Task The_density_a_person_chooses_wins_over_the_apps_and_app_gives_it_back()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with { Look = new Look(Radius.Soft, Density.Compact, Elevation.Soft, Font.Manrope) });
        await using var _ = kit;
        Assert.Equal("compact", LookAttributes(await Page(kit, "/", member))[1]);

        var form = (string density) => kit.Post("/settings/appearance", member, member.FormToken, [new("scheme", "auto"), new("lang", "system"), new("accent", ""), new("accent_custom", "#888888"), new("accent_custom_was", "#888888"), new("density", density)]);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(form("airy"))).StatusCode);
        var page = LookAttributes(await Page(kit, "/", member));
        Assert.Equal(["soft", "airy", "soft", "manrope", "soft", "rows"], page);                  // only the density is the person's; the rest stays the app's
        Assert.Contains("name=\"density\"", await Page(kit, "/settings/appearance", member));

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(form("app"))).StatusCode);
        Assert.Equal("compact", LookAttributes(await Page(kit, "/", member))[1]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await kit.Client.SendAsync(form("roomy"))).StatusCode);
    }

    [Fact]
    public async Task A_choice_that_is_none_a_next_page_that_is_not_ours_and_a_form_without_the_token_change_nothing_or_go_home()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        var forged = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("scheme", "purple"), new("next", "/")]));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1", member.Id));

        var elsewhere = await kit.Client.SendAsync(kit.Post("/preferences", member, member.FormToken, [new("scheme", "light"), new("next", "https://evil.example/")]));
        Assert.Equal("/", elsewhere.Headers.Location!.OriginalString);                    // an address that is not of this server leads home
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Post("/preferences", member, null, [new("scheme", "dark")]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client.SendAsync(kit.Post("/preferences", null, member.FormToken, [new("scheme", "dark")]))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.SendAsync(kit.Get("/preferences", member.Token))).StatusCode);
        Assert.Equal("\"light\"", await db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'scheme'", member.Id));   // only the good one was written
    }

    [Theory]
    [InlineData("1e6fd9", true)]
    [InlineData("1E6FD9", true)]
    [InlineData("000000", true)]
    [InlineData("1e6fd", false)]
    [InlineData("1e6fd9a", false)]
    [InlineData("1e6fdg", false)]
    [InlineData("%231e6fd", false)]
    [InlineData("1e6f d9", false)]
    [InlineData("..", false)]
    public async Task The_accent_stylesheet_answers_only_for_six_hex_digits_needs_no_session_and_holds_nothing_private(string hex, bool good)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _) = await StartAsync(db);
        await using var _ = kit;

        var response = await kit.Client.GetAsync($"/accent/{hex}.css");                     // no session
        if (!good) { Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); return; }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($":root{{--accent-person:#{hex.ToLowerInvariant()}}}", await response.Content.ReadAsStringAsync());
        Assert.Equal("text/css", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());           // kept for good: the colour is in the address
        Assert.Contains("max-age=31536000", response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Anything_else_under_the_accent_address_is_404()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _, _) = await StartAsync(db);
        await using var _ = kit;
        foreach (var path in new[] { "/accent/1e6fd9.js", "/accent/1e6fd9", "/accent/.css", "/accent/1e6fd9.css.map", "/accent/a/b.css" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task The_colour_of_a_person_is_linked_as_a_stylesheet_and_nothing_is_linked_without_one()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db);
        await using var _ = kit;

        Assert.DoesNotContain("/accent/", await Page(kit, "/", member));
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'accent', '\"#1e6fd9\"')", member.Id);
        var html = await Page(kit, "/", member);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/accent/1e6fd9.css\">", html);
        Assert.DoesNotContain("/accent/", await Page(kit, "/", viewer));                      // another person's page never carries it
        // a stored value that is no colour never reaches the address
        await db.ExecAsync("update user_settings set value = '\"#1e6fd9;}body{\"' where user_id = $1 and key = 'accent'", member.Id);
        Assert.DoesNotContain("/accent/", await Page(kit, "/", member));
    }

    [Fact]
    public async Task No_page_has_script_an_inline_style_or_a_handler_and_every_icon_it_draws_is_in_the_sprite()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, viewer) = await StartAsync(db, WithWritePlace);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 3);
        var id = await db.ScalarAsync<Guid>("select id from sk_items limit 1");

        var sprite = Repo.Read("src", "Base.Ui", "Kit", "icons.svg");
        var pages = new List<string>();
        foreach (var url in new[] { "/", "/?q=Item&open=1", "/items/new", $"/items/{id}", $"/items/{id}/edit", "/settings", "/about" })
            pages.Add(await Page(kit, url, member));
        pages.Add(await Page(kit, "/", viewer));
        foreach (var url in new[] { "/sign-in", "/about" }) pages.Add(await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url))));
        foreach (var path in new[] { "/missing", $"/items/{Guid.NewGuid()}" })
        {
            var req = kit.Get(path, viewer.Token);
            req.Headers.Add("Accept", "text/html");
            pages.Add(await StartAppKit.Html(await kit.Client.SendAsync(req)));
        }
        Assert.All(pages, html => Assert.StartsWith("<!doctype html>", html));
        foreach (var html in pages)
        {
            Assert.DoesNotMatch(@"<script(?![^>]*\ssrc=""/a/[0-9a-f]{16}/)", html);        // no inline script: a script is a module file under the build id (a page with no scripted part has none at all: ScriptPartsTests)
            Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"\sstyle\s*=", html);
            Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
            Assert.DoesNotMatch(@"(?i)(href|src|action)\s*=\s*""\s*(javascript|data):", html);
            foreach (Match m in Regex.Matches(html, "icons\\.svg#([a-z0-9-]+)\"")) Assert.Contains($"<symbol id=\"{m.Groups[1].Value}\"", sprite);
        }
    }

    [Fact]
    public async Task The_list_page_with_the_shell_is_still_one_call_two_trips_and_two_statements()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 200);

        var list = await kit.Client.SendAsync(kit.Get("/", member.Token));
        Assert.Equal("calls=1, trips=2, statements=2, wtrips=0, wstatements=0", StartAppKit.Numbers(list));
        // the shell reads nothing of its own: a page that reads nothing is the caller statement and no more
        var form = await kit.Client.SendAsync(kit.Get("/items/new", member.Token));
        Assert.Equal("calls=0, trips=1, statements=1, wtrips=0, wstatements=0", StartAppKit.Numbers(form));
    }

    [Fact]
    public async Task The_top_bar_frame_has_no_side_menu_and_no_tabs_but_keeps_the_settings_menu()
    {
        // decision 438: Frame = AppFrame.TopBar (an app whose pages need the width, like a file explorer)
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with { Frame = AppFrame.TopBar });
        await using var _ = kit;

        var html = await Page(kit, "/", member);
        Assert.Contains("<div class=\"shell topbar\">", html);
        Assert.Contains("top-bar", html);
        Assert.Contains("class=\"top-slot\"", html);
        Assert.Contains("top-gear phone-only\" href=\"/settings\"", html);       // decision 440: a phone's gear opens the list of areas, a wide screen's the first area
        Assert.Matches("top-gear wide-only\" href=\"/[a-z/-]*\"", html);
        Assert.Contains("mb-av", html);        // the profile avatar, a link
        Assert.DoesNotContain("person-button", html);
        Assert.DoesNotContain("<aside class=\"side\">", html);
        Assert.DoesNotContain("<nav class=\"shell-tabs", html);

        // the settings are the one page of the areas under the same frame (decision 488)
        var settings = await Page(kit, "/settings", member);
        Assert.Contains("<nav class=\"area-list\"", settings);
        Assert.DoesNotContain("nav-settings", settings);
        Assert.DoesNotContain("<nav class=\"shell-tabs", settings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_phone_bar_has_no_person_menu_and_no_bell_only_the_profile_link(bool topBar)
    {
        // owner, 21 Dec: the profile is ONE link; the bar's "⋮" holds only the page's own actions (and the app's AI), never the bell, the settings, the account or the sign-out
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => topBar ? o with { Frame = AppFrame.TopBar } : o);
        await using var _ = kit;

        var html = await Page(kit, "/", member);
        var head = Regex.Match(html, """<header class="shell-head.*?</header>""", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("head-bell", head);
        Assert.DoesNotContain("person-button", head);
        Assert.Single(Regex.Matches(head, "class=\"btn icon-only mb-av\""));
        if (head.Contains("<div class=\"menu head-more-menu\"", StringComparison.Ordinal))
        {
            var own = head[head.IndexOf("<div class=\"menu head-more-menu\"", StringComparison.Ordinal)..];
            own = own[..own.IndexOf("</div>", StringComparison.Ordinal)];
            Assert.DoesNotContain("href=\"/notifications\"", own);
            Assert.DoesNotContain("href=\"/account\"", own);
            Assert.DoesNotContain("/sign-out", own);
        }
    }

    [Fact]
    public async Task The_foot_place_may_stay_out_of_the_settings_menu_and_an_app_tab_joins_the_ai_area()
    {
        // decision 439: NotInSettingsMenu, BaseAppOptions.AiTab
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with
        {
            Places = [.. o.Places.Select(p => p.Foot && !p.MenuOnly ? p with { NotInSettingsMenu = true } : p)],
            AiTab = new Base.Web.AiAppTab("/settings/ai-app", "items.title", Ic.Star),
        });
        await using var _ = kit;

        var list = await Page(kit, "/settings", member);
        var areas = Regex.Match(list, """<nav class="area-list".*?</nav>""", RegexOptions.Singleline).Value;
        Assert.NotEmpty(areas);
        Assert.DoesNotContain("href=\"/settings\"", areas);
        Assert.Contains("href=\"/settings/appearance\"", areas);
        Assert.Contains("href=\"/settings/ai-app\"", areas);          // the AI area's entry leads to the app's tab
        Assert.DoesNotContain("href=\"/settings/ai-tools\"", areas);

        var tools = await Page(kit, "/settings/ai-tools", member);
        var app = tools.IndexOf("href=\"/settings/ai-app\"", StringComparison.Ordinal);
        Assert.True(app >= 0 && app < tools.IndexOf("href=\"/settings/ai-activity\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_area_may_carry_a_tag_and_the_base_tags_its_admin_areas_when_the_app_asks()
    {
        // decision 441
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db, o => o with { TagAdminAreas = true });
        await using var _ = kit;
        var admin = await kit.AddPersonAsync("Test Admin", "admin");

        // since decision 859 an area tagged "Admin" is an administration area: in that list, not under the settings, and the tag (which says the same) is not drawn there
        var adminList = await Page(kit, "/administration", admin);
        Assert.Contains("href=\"/settings/installation\"", adminList);
        Assert.DoesNotContain("nav-tag", adminList);
        Assert.DoesNotContain("href=\"/settings/installation\"", await Page(kit, "/settings", admin));
        Assert.DoesNotContain("nav-tag", await Page(kit, "/settings", member));
    }
}
