using System.Net;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// Decision 859 (the owner, 21 Dec): under the settings and under the administration the side menu swaps to "Back" and the areas, each with icon, name, a line and an arrow; "Administration" and "Settings" stand at the foot and stay;
/// the administration areas are not under the settings; a phone has a list page for each and the links in the person menu; the places the person came from is remembered for "Back".
/// </summary>
public class SettingsMenuTests
{
    private static readonly string FromCookie = "startapp_from";

    private static async Task<(StartAppKit Kit, TestPerson Member, TestPerson Admin)> StartAsync(TestDb db)
    {
        var kit = await StartAppKit.StartAsync(db);
        return (kit, await kit.AddPersonAsync("Test Person", "member"), await kit.AddPersonAsync("Test Admin", "admin"));
    }

    private static async Task<string> Page(StartAppKit kit, string url, TestPerson who, string? cookie = null) =>
        await StartAppKit.Html(await kit.Client.SendAsync(kit.Get(url, who.Token, extraCookie: cookie)));

    private static string Between(string html, string open, string close)
    {
        var a = html.IndexOf(open, StringComparison.Ordinal);
        Assert.True(a >= 0, "missing " + open);
        var b = html.IndexOf(close, a, StringComparison.Ordinal);
        return html[a..(b + close.Length)];
    }

    private static string Top(string html) => Between(html, "<nav class=\"nav nav-top\"", "</nav>");
    private static string Areas(string html) => Between(html, "<nav class=\"nav nav-settings\"", "</nav>");
    private static string Foot(string html) => Between(html, "<nav class=\"nav nav-foot\"", "</nav>");

    [Fact]
    public async Task Under_the_settings_the_side_menu_swaps_to_back_and_the_areas_with_their_lines_and_the_foot_stays()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, _) = await StartAsync(db);
        await using var _ = kit;

        foreach (var url in new[] { "/settings", "/settings/appearance", "/account", "/settings/ai-tools", "/settings/access-tokens" })
        {
            var html = await Page(kit, url, member);
            Assert.DoesNotContain("<nav class=\"nav\" aria-label=\"Bereiche\"", html);                // the places are gone from the menu
            Assert.Matches("""<a class="nav-item nav-back" href="/overview"><svg[^>]*>.*?</svg><span>Zurück</span></a>""", Top(html));       // "Back" is the first entry; no place came from: the app's first place
            var areas = Areas(html);
            Assert.Contains("href=\"/settings/appearance\"", areas);
            Assert.Contains("class=\"nav-label\"", areas);
            Assert.Contains("class=\"nav-area-sub\"", areas);                                         // the line under the name
            Assert.Contains("Hell oder dunkel", areas);
            Assert.DoesNotContain("href=\"/items\"", areas);                                          // no place of work
            Assert.DoesNotContain("href=\"/settings\"", areas);                                       // the settings page is the foot's, not an entry of the list
            foreach (var admin in new[] { "/settings/installation", "/people", "/settings/connections" }) Assert.DoesNotContain($"href=\"{admin}\"", areas);   // no administration area under the settings
            Assert.Equal(url == "/settings" ? 0 : 1, Regex.Matches(areas, "aria-current=\"page\"").Count);       // the area that holds the page; none on the list itself
        }
        // the foot: Settings (marked under the settings) above the person; a person who may open no administration area has no such entry
        var foot = Foot(await Page(kit, "/settings/appearance", member));
        Assert.Matches("""<a class="nav-item" href="/settings" data-nav="/settings" aria-current="page">""", foot);
        Assert.DoesNotContain("/administration", foot);
        Assert.True(foot.IndexOf("nav-item", StringComparison.Ordinal) < foot.IndexOf("person-row", StringComparison.Ordinal));
        // a place of work has no swap and its foot has the settings unmarked
        var work = await Page(kit, "/overview", member);
        Assert.DoesNotContain("nav-settings", work);
        Assert.DoesNotContain("nav-back", work);
        Assert.Matches("""<a class="nav-item" href="/settings" data-nav="/settings">""", Foot(work));
        // the person gets to it only by the foot: no second button in the head of a wide screen
        Assert.DoesNotContain("top-gear", work);
        Assert.DoesNotContain("top-gear", await Page(kit, "/settings", member));
    }

    [Fact]
    public async Task The_administration_has_its_own_entry_its_own_swapped_menu_and_its_areas_are_not_under_the_settings()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;

        // the entry stands above "Settings" at the foot, for an administrator only (the member has none, and the page is not there for them)
        var foot = Foot(await Page(kit, "/overview", admin));
        Assert.Matches("""<a class="nav-item nav-admin" href="/administration" data-nav="/administration">.*?Verwaltung</span></a><a class="nav-item" href="/settings""", foot);
        Assert.DoesNotContain("/administration", Foot(await Page(kit, "/overview", member)));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get("/administration", member.Token))).StatusCode);

        foreach (var url in new[] { "/administration", "/settings/installation", "/people", "/settings/connections", "/settings/connect" })
        {
            var html = await Page(kit, url, admin);
            Assert.Matches("""<a class="nav-item nav-back" href="/overview">""", Top(html));
            var areas = Areas(html);
            Assert.Contains("href=\"/settings/installation\"", areas);
            Assert.Contains("href=\"/people\"", areas);
            Assert.Contains("href=\"/settings/connections\"", areas);
            Assert.DoesNotContain("href=\"/settings/appearance\"", areas);                          // the settings areas are not in the administration's menu
            Assert.DoesNotContain("nav-label", areas);                                              // one group: its title is the entry's name
            Assert.Contains("Wer die App nutzt", areas);
            var foot2 = Foot(html);
            Assert.Matches("""<a class="nav-item nav-admin" href="/administration" data-nav="/administration" aria-current="page">""", foot2);      // the open one is marked ...
            Assert.Matches("""<a class="nav-item" href="/settings" data-nav="/settings">""", foot2);                                                // ... and Settings is not
        }
        Assert.Single(Regex.Matches(Areas(await Page(kit, "/people", admin)), "aria-current=\"page\""));
        Assert.Contains("aria-current=\"page\"", Regex.Match(Areas(await Page(kit, "/settings/connect", admin)), """<a [^>]*href="/settings/connections"[^>]*>""").Value);    // a sub area marks its parent

        // the administration areas are no longer in the settings: neither in its menu nor on its list; the person's own settings stay
        var settings = await Page(kit, "/settings/appearance", admin);
        foreach (var gone in new[] { "/settings/installation", "/people", "/settings/connections" }) Assert.DoesNotContain($"href=\"{gone}\"", Areas(settings));
        Assert.Matches("""<a class="nav-item" href="/settings" data-nav="/settings" aria-current="page">""", Foot(settings));
        var list = await Page(kit, "/settings", admin);
        foreach (var gone in new[] { "/settings/installation", "/people", "/settings/connections" }) Assert.DoesNotContain($"href=\"{gone}\"", list);
        Assert.DoesNotContain("Verwaltung", Regex.Match(list, """<nav class="area-list".*?</nav>""", RegexOptions.Singleline).Value);
        // hiding is no guard: a member still gets 403 from the areas
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.SendAsync(kit.Get("/settings/installation", member.Token))).StatusCode);
    }

    [Fact]
    public async Task Back_leads_to_the_place_the_person_came_from_and_a_cookie_that_names_nothing_the_person_may_open_is_ignored()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;
        await kit.SeedItemsAsync(member.Id, 1);

        // a place of work remembers itself in a cookie (a page of the settings and the notifications do not)
        var timeline = await kit.Client.SendAsync(kit.Get("/timeline", member.Token));
        Assert.Contains(timeline.Headers.GetValues("Set-Cookie"), c => c.StartsWith(FromCookie + "=", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase) && c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(timeline.Headers.TryGetValues("Set-Cookie", out var jar) ? jar : [], c => c.StartsWith("startapp_from=;", StringComparison.Ordinal));
        foreach (var url in new[] { "/settings", "/settings/appearance", "/notifications", "/account" })
            Assert.DoesNotContain((await kit.Client.SendAsync(kit.Get(url, member.Token))).Headers.TryGetValues("Set-Cookie", out var c2) ? c2 : [], c => c.StartsWith(FromCookie + "=", StringComparison.Ordinal));

        Assert.Matches("""<a class="nav-item nav-back" href="/timeline">""", Top(await Page(kit, "/settings/appearance", member, FromCookie + "=/timeline")));
        Assert.Matches("""<a class="nav-item nav-back" href="/timeline">""", Top(await Page(kit, "/settings", member, FromCookie + "=/timeline")));
        Assert.Matches("""<a class="nav-item nav-back" href="/timeline">""", Top(await Page(kit, "/people", admin, FromCookie + "=/timeline")));
        // nothing but a place of the app the person may open counts: an area, an unknown path, a foreign address
        foreach (var bad in new[] { "/settings/appearance", "/nope", "//example.com", "https://example.com/timeline", "/items/new", "", "/timeline/../x" })
            Assert.Matches("""<a class="nav-item nav-back" href="/overview">""", Top(await Page(kit, "/settings/appearance", member, FromCookie + "=" + bad)));
    }

    [Fact]
    public async Task A_phone_has_a_list_page_for_the_settings_and_one_for_the_administration_with_the_same_lines_and_a_way_back_from_each_sub_page()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;

        var settings = await Page(kit, "/settings", member);
        var list = Between(settings, "<nav class=\"area-list\"", "</nav>");
        Assert.Contains("href=\"/settings/appearance\"", list);
        Assert.Contains("Hell oder dunkel, Farbe, Sprache", list);                                  // the same line as the side menu's
        Assert.Contains("nav-signout", list);
        Assert.Matches(""""data-first="/[a-z/-]+"""", list);                                         // a wide screen goes to the first area (decision 859), the script decides by the width
        Assert.Contains("SettingsLayout.js", settings);
        var first = Regex.Match(list, """"data-first="([^"]+)"""").Groups[1].Value;
        Assert.Contains($"href=\"{first}\"", list);
        Assert.Equal(first, Regex.Match(list, """"<a class="area-item" href="([^"]+)"""").Groups[1].Value);      // the first of the list

        var adminList = Between(await Page(kit, "/administration", admin), "<nav class=\"area-list\"", "</nav>");
        Assert.Contains("href=\"/settings/installation\"", adminList);
        Assert.Contains("Wer die App nutzt, Einladungen, Rollen", adminList);
        Assert.Equal("/settings/installation", Regex.Match(adminList, """"data-first="([^"]+)"""").Groups[1].Value);
        Assert.DoesNotContain("nav-signout", adminList);
        Assert.DoesNotContain("href=\"/settings/appearance\"", adminList);

        // an area is a sub page with the way back at the top: to the settings list, or to the administration list; a wide screen hides that link (the menu's "Back" is the one)
        var area = await Page(kit, "/settings/appearance", member);
        Assert.Contains("class=\"shell-head has-back\"", area);
        Assert.Matches("""<a class="[^"]*" href="/settings"[^>]*aria-label""", area);
        Assert.Contains("page-back page-back-list", area);
        Assert.DoesNotContain("data-first", area);                                                  // an area page cannot loop
        var admArea = await Page(kit, "/people", admin);
        Assert.Contains("class=\"shell-head has-back\"", admArea);
        Assert.Matches("""<a class="[^"]*" href="/administration"[^>]*aria-label""", admArea);
        Assert.Contains("page-back page-back-list", admArea);
        // a page of an area's own (a person's page, a sub area) goes back to its own parent
        Assert.Matches("""<a class="[^"]*" href="/settings/connections"[^>]*aria-label""", await Page(kit, "/settings/connect", admin));

        // no person menu: the profile is one link; the settings and the administration are places (the side list, the bottom bar of a phone)
        Assert.DoesNotContain("foot-menu", settings);
    }

    [Fact]
    public async Task The_bar_of_a_phone_ends_with_the_administration_for_an_administrator_and_the_settings_and_has_them_nowhere_else()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;
        static string[] Slots(string html)
        {
            var pill = html[html.IndexOf("<nav class=\"shell-tabs", StringComparison.Ordinal)..];
            return [.. Regex.Matches(pill[..pill.IndexOf("</nav>", StringComparison.Ordinal)], "<a class=\"tab\" href=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
        }
        Assert.Equal(["/settings"], Slots(await Page(kit, "/overview", member))[^1..]);
        Assert.DoesNotContain("/administration", Slots(await Page(kit, "/overview", member)));       // only for whoever may open an area of it
        Assert.Equal(["/administration", "/settings"], Slots(await Page(kit, "/overview", admin))[^2..]);
        var onAdmin = await Page(kit, "/administration", admin);
        Assert.Matches("""<a class="tab" href="/administration" data-nav="/administration" aria-current="page">""", onAdmin);
        Assert.DoesNotMatch("""<a class="tab" href="/settings" data-nav="/settings" aria-current""", onAdmin);
        // not twice: no person menu, no "⋮" line and no link in the top bar leads to them
        var head = Between(await Page(kit, "/overview", admin), "<header class=\"shell-head", "</header>");
        Assert.DoesNotContain("href=\"/settings\"", head);
        Assert.DoesNotContain("href=\"/administration\"", head);
    }

    [Fact]
    public async Task The_old_addresses_of_the_areas_still_open_and_the_list_pages_work_without_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;
        foreach (var url in new[] { "/settings", "/settings/appearance", "/settings/list", "/account", "/settings/ai-tools", "/settings/access-tokens" })
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get(url, member.Token))).StatusCode);
        foreach (var url in new[] { "/administration", "/settings/installation", "/people", "/settings/connections", "/settings/connect" })
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get(url, admin.Token))).StatusCode);
        // every area is a plain link in the list, and the list is written by the server
        var list = await Page(kit, "/administration", admin);
        foreach (var url in new[] { "/settings/installation", "/people", "/settings/connections" })
            Assert.Contains($"href=\"{url}\"", list);
    }

    [Fact]
    public void An_area_of_an_app_is_administration_when_it_stands_in_the_administration_group_carries_the_admin_tag_or_says_so()
    {
        Place Area(string group, bool admin = false, string? tag = null) => new("/a", "t.a", Ic.Plus, "x", MenuOnly: true, SettingsGroup: group) { Admin = admin, TagKey = tag };
        Assert.True(Area(Place.AdminGroup).IsAdminArea);
        Assert.True(Area("settings.group.finance", admin: true).IsAdminArea);
        Assert.True(Area("settings.group.finance", tag: "shell.tag_admin").IsAdminArea);
        Assert.False(Area("settings.group.finance").IsAdminArea);
        Assert.False(Area("settings.group.person").IsAdminArea);
        Assert.False(new Place("/b", "t.b", Ic.Plus, "x") { Admin = true }.IsAdminArea);          // no area, no administration
    }

    [Fact]
    public async Task The_polish_of_the_areas_the_full_width_a_list_page_of_entries_only_the_shield_icon_and_no_empty_dock()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, member, admin) = await StartAsync(db);
        await using var _ = kit;

        // under the settings and the administration the page is the width beside the menu; a page outside them keeps what it has
        Assert.Matches("""<div class="page [^"]*narrow[^"]*settings-page""", await Page(kit, "/settings/appearance", member));
        Assert.Matches("""<div class="page [^"]*settings-page""", await Page(kit, "/people", admin));
        Assert.DoesNotContain("settings-page", await Page(kit, "/overview", member));
        var css = Repo.Read("src", "Base.Ui", "Components", "SettingsLayout", "SettingsLayout.css");
        Assert.Contains(".page.narrow.settings-page { max-width: none; }", css);

        // the list page holds only entries: the AI block is a tab of the area AI
        var list = await Page(kit, "/settings", member);
        Assert.DoesNotContain("ai_enabled", list);
        Assert.DoesNotContain("ai_limit", list);
        var intro = Regex.Match(File.ReadAllText(Repo.Path_("src", "Base.Web", "Texts", "de.txt")), @"^ai\.intro = (.{12})", RegexOptions.Multiline).Groups[1].Value;
        Assert.DoesNotContain(intro, list);                                                       // "Not available" and the card both start with this text
        var ai = await Page(kit, "/settings/ai", member);
        Assert.Contains(intro, ai);
        Assert.Contains("href=\"/settings/ai\"", Between(ai, "<nav class=\"tabbar", "</nav>"));
        Assert.Contains("href=\"/settings/ai\"", Between(await Page(kit, "/settings/ai-tools", member), "<nav class=\"tabbar", "</nav>"));
        Assert.Contains("aria-current=\"page\"", Regex.Match(Areas(ai), """<a [^>]*href="/settings/ai-tools"[^>]*>""").Value);      // the area AI stays marked on its settings tab

        // the administration is a shield with a person, not a lock
        var foot = Foot(await Page(kit, "/overview", admin));
        Assert.Contains("icons.svg#shield-user\"", Between(foot, "nav-admin", "</a>"));
        Assert.DoesNotContain("#lock\"", Between(foot, "nav-admin", "</a>"));
        Assert.Contains("id=\"shield-user\"", Repo.Read("src", "Base.Ui", "Kit", "icons.svg"));
        Assert.Contains("id=\"shield-user-filled\"", Repo.Read("src", "Base.Ui", "Kit", "icons.svg"));

        // a form that is unchanged has no visible key: the dock is not drawn then (the rule is in the part's CSS, which the kit file carries)
        var dock = Repo.Read("src", "Base.Ui", "Components", "ActionPill", "ActionPill.css");
        Assert.Contains(".actions-dock:not(.selecting):has(> .dock-acts > .top-change.unchanged:only-child) { display: none; }", dock);
        Assert.Contains("top-change", await Page(kit, "/settings/list", member));
        // the side list is a little wider, so the lines under the names do not wrap at every word
        Assert.Contains("--side-w: 280px;", Repo.Read("src", "Base.Ui", "Kit", "tokens.css"));
    }
}
