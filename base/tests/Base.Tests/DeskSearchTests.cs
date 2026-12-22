using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Desk;
using Microsoft.Extensions.DependencyInjection;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The search of the desk (2.0, slice 10, decision 398, SHELL-03): sources the host registers (<c>ISearchSource</c>), two built in (apps, settings pages), a page that works without script (a GET form, results grouped by
/// source), a part for the live typing, a form that switches the sources of the person (<c>desk.sources</c>), and the places the person opens it from. The keys and the typing are the script's, driven in a browser.
/// </summary>
public class DeskSearchTests
{
    private static readonly AppEntry[] Apps = [new("todo", "Todo", "/icon.svg", "/"), new("calendar", "Calendar", "/icon.svg", "https://calendar.example.com/", "dates"), new("notes", "Notes", "/icon.svg", "https://notes.example.com/")];

    /// <summary>A source of a later app (its contents): off until the person switches it on, and only for who holds <c>base.settings</c>.</summary>
    private sealed class ContentsSource : ISearchSource
    {
        public string Id => "contents";
        public string NameKey => "nav.items";
        public string Permission => BasePermissions.Settings;
        public bool OnByDefault => false;

        public ValueTask<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery q, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<SearchHit>>([new SearchHit("Contents <b>hit</b>", "/") { Sub = "a note" }, new SearchHit("Bad address", "javascript:alert(1)"), new SearchHit("Other server", "http://evil.example/")]);
    }

    private static Task<StartAppKit> StartAsync(TestDb db, bool desk = true) => StartAppKit.StartAsync(db,
        options: o => desk ? o with { Desk = new DeskOptions { Apps = _ => Apps }, Connect = StartAppHost.ConnectDemo } : o,
        configure: b => { if (desk) b.Services.AddSingleton<ISearchSource, ContentsSource>(); });

    private static async Task<string> Get(StartAppKit kit, TestPerson who, string path, bool part = false)
    {
        var req = kit.Get(path, who.Token);
        req.Headers.Add("Accept", "text/html");
        if (part) req.Headers.Add("X-Base-Part", "1");
        var response = await kit.Client.SendAsync(req, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await StartAppKit.Html(response);
    }

    [Fact]
    public async Task The_page_works_without_script_a_get_form_and_the_results_grouped_by_source()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var admin = await kit.AddPersonAsync("Test Admin", Roles.Admin, "en");
        var html = await Get(kit, admin, "/desk/search?q=calendar");
        Assert.Matches(@"<form[^>]*method=""get""[^>]*action=""/desk/search""|<form[^>]*action=""/desk/search""[^>]*method=""get""", html);
        Assert.Matches(@"<input[^>]*type=""search""[^>]*name=""q""[^>]*value=""calendar""|<input[^>]*name=""q""[^>]*value=""calendar""", html);
        // the apps group names its source and holds the app (a connected app opens in its own tab, as everywhere)
        var apps = html.IndexOf("Apps", html.IndexOf("class=\"search-group", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(apps > 0);
        Assert.Contains("href=\"https://calendar.example.com/\"", html);
        Assert.DoesNotContain("Todo</span>", html);                       // an app that does not match is not a hit
        // the results are in the page itself: nothing is fetched to show them
        Assert.DoesNotContain("Todo</span>", html);
    }

    [Fact]
    public async Task The_settings_source_finds_the_pages_of_the_base_and_the_places_of_the_app_the_person_may_open_in_both_languages()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var admin = await kit.AddPersonAsync("Test Admin", Roles.Admin, "en");
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        Assert.Contains("href=\"/settings/appearance\"", await Get(kit, viewer, "/desk/search?q=appearance"));
        Assert.Contains("href=\"/settings/appearance\"", await Get(kit, viewer, "/desk/search?q=darstellung"));          // the German title finds the page for a person who reads English
        Assert.Contains("href=\"/people\"", await Get(kit, admin, "/desk/search?q=people"));
        Assert.DoesNotContain("href=\"/people\"", await Get(kit, viewer, "/desk/search?q=people"));                   // a page the person may not open is never offered
        Assert.Contains("href=\"/settings\"", await Get(kit, viewer, "/desk/search?q=settings"));                      // a place of the app (the foot of its menu)
    }

    [Fact]
    public async Task A_source_a_host_registers_is_off_until_the_person_switches_it_on_and_its_hits_are_checked()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var admin = await kit.AddPersonAsync("Test Admin", Roles.Admin, "en");
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        var before = await Get(kit, admin, "/desk/search?q=contents");
        Assert.DoesNotContain("Contents &lt;b&gt;hit", before);
        // the switch: a form with a box per source the person may use, apps and settings on, the new one off; a source of a permission the person lacks is not in the form
        Assert.Matches(@"<input[^>]*type=""checkbox""[^>]*name=""apps""[^>]*value=""contents""(?![^>]*checked)", before);
        Assert.DoesNotMatch(@"name=""apps""[^>]*value=""contents""", await Get(kit, viewer, "/desk/search?q=contents"));

        var response = await kit.Client.SendAsync(kit.Post("/desk/search", admin, admin.FormToken, [new("kind", "sources"), new("q", "contents"), new("apps", "apps"), new("apps", "contents")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/desk/search?q=contents", response.Headers.Location!.OriginalString);

        var after = await Get(kit, admin, "/desk/search?q=contents");
        Assert.Contains("Contents &lt;b&gt;hit&lt;/b&gt;", after);        // written as text, never as markup (SEC-05)
        Assert.Contains("a note", after);
        Assert.DoesNotContain("javascript:", after);                      // an address that is no path of this server and no https address is dropped
        Assert.DoesNotContain("evil.example", after);
        Assert.DoesNotContain("href=\"/settings/appearance\"", await Get(kit, admin, "/desk/search?q=appearance"));    // the settings source is off now: the person chose it
    }

    [Fact]
    public async Task The_live_typing_asks_a_part_that_answers_the_groups_alone()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var admin = await kit.AddPersonAsync("Test Admin", Roles.Admin, "en");
        var fragment = await Get(kit, admin, "/desk/search/results?q=notes", part: true);
        Assert.DoesNotContain("<html", fragment);
        Assert.Contains("href=\"https://notes.example.com/\"", fragment);
        Assert.Contains("class=\"search-group", fragment);
        // asked for nothing: no group, a hint
        Assert.DoesNotContain("search-group", await Get(kit, admin, "/desk/search/results?q=", part: true));
        // a person who opens its address gets a page
        Assert.Contains("<html", await Get(kit, admin, "/desk/search/results?q=notes"));
    }

    [Fact]
    public async Task Without_a_desk_there_is_no_search_page_and_no_part()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db, desk: false);
        var admin = await kit.AddPersonAsync("Test Admin", Roles.Admin, "en");
        foreach (var path in new[] { "/desk/search", "/desk/search/results" })
            Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get(path, admin.Token), TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public void Two_sources_of_one_id_stop_the_start_and_an_id_has_the_shape_of_a_desk_id()
    {
        Assert.Throws<InvalidOperationException>(() => new SearchSources([new ContentsSource(), new ContentsSource()]));
        Assert.True(DeskRules.IsId(new ContentsSource().Id));
    }

    // ---- the places it is opened from ----

    [Fact]
    public async Task The_desk_opens_the_search_from_the_menu_bar_and_from_the_pill_of_a_phone_and_holds_the_field_ready()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");
        var html = await Get(kit, viewer, "/base/catalog/desk");
        // the search button of the menu bar and the pill of the phone open one panel (a popover: no script needed to open it); its field is a GET form to the search page
        Assert.Matches(@"<button[^>]*popovertarget=""d-spot""[^>]*aria-label=""Search""|<button[^>]*aria-label=""Search""[^>]*popovertarget=""d-spot""", html);
        Assert.Matches(@"<button[^>]*class=""l-pill""[^>]*popovertarget=""d-spot""", html);
        var panel = html[html.IndexOf("id=\"d-spot\"", StringComparison.Ordinal)..];
        Assert.Contains("<b-search", panel);
        Assert.Matches(@"data-src=""/desk/search/results""", panel);
        Assert.Matches(@"<form[^>]*method=""get""[^>]*action=""/desk/search""|<form[^>]*action=""/desk/search""[^>]*method=""get""", panel);
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/Search\.js""", html);
        // the apps drawer stays reachable on a phone: its own round button
        Assert.Matches(@"<button[^>]*class=""l-round""[^>]*popovertarget=""l-drawer""", html);

        // an app without a desk keeps what it had: the search of the menu bar opens the start panel
        await using var plain = await StartAsync(db, desk: false);
        var who = await plain.AddPersonAsync("Test Other", "viewer", "en");
        var old = await Get(plain, who, "/base/catalog/desk");
        Assert.DoesNotContain("d-spot", old);
        Assert.DoesNotContain("Search.js", old);
    }

    [Fact]
    public void The_script_is_one_element_that_makes_no_markup_ctrl_or_cmd_k_opens_it_and_the_texts_are_in_both_languages()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "DeskSearch", "Search.js");
        Assert.Contains("customElements.define('b-search'", script);
        foreach (var part in new[] { "ctrlKey", "metaKey", "'k'", "showPopover", "X-Base-Part", "AbortController", "fragment(" }) Assert.Contains(part, script);
        Assert.DoesNotContain("innerHTML", script);
        Assert.DoesNotContain("import(", script);
        foreach (var file in new[] { "en.txt", "de.txt" })
        {
            var text = Repo.Read("src", "Base.Ui", "Texts", file);
            foreach (var key in new[] { "search.title", "search.placeholder", "search.go", "search.none", "search.hint", "search.sources", "search.sources_save", "search.source.apps", "search.source.settings", "search.open" })
                Assert.Matches("(?m)^" + Regex.Escape(key) + " = .+$", text);
        }
    }
}
