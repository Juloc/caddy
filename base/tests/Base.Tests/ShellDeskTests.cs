using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Service;
using Base.Ui;
using Microsoft.AspNetCore.Builder;

namespace Base.Tests;

/// <summary>
/// The desktop shell (2.0, decision 389 parts 4 and 5, SHELL-03): a page with <c>Workspace.Desktop</c> is framed by <c>DeskFrame</c> instead of the side menu and the pill, the dock stands on the side the person chose,
/// the launcher of a phone works without script, and every app, dock item, window and the desktop carry a context menu that is the "⋯" Menu without script.
/// </summary>
public partial class ShellTests
{
    private static readonly AppEntry[] DeskApps =
    [
        new("todo", "Todo", "/icon.svg", "/base/catalog"), new("calendar", "Calendar", "/icon.svg", "/base/catalog"), new("files", "Files", "/icon.svg", "https://files.example/"),
        new("docker", "Docker", "/icon.svg", "/base/catalog"),
    ];

    [Page("/probe-desk", Permissions.Session, Workspace = Workspace.Desktop)]
    public sealed class DeskProbePage : Page
    {
        private string _dock = "bottom";
        private string? _q;

        public override ValueTask Load(PageContext c) { _dock = c.Query("dock") ?? "bottom"; _q = c.Query("q"); return ValueTask.CompletedTask; }

        public override void Define(PageBody page)
        {
            var state = DeskState.Empty with
            {
                Dock = _dock, Pinned = ["todo", "files"], Favourites = ["todo", "calendar"], Folders = [new DeskFolder("System", ["docker", "files"])],
                Windows = [new DeskWindow("todo", "/base/catalog", 0.1, 0.1, 0.4, 0.5, "normal")],
            };
            page.Title("settings.title").Desktop(new DeskFrame(state, DeskApps, "/probe-desk")
            {
                Query = _q,
                Windows = [new DeskWin(DeskApps[0], state.Windows[0], new Text("Todo content")) { Focus = true }],
            });
        }
    }

    private static Task<StartAppKit> StartDeskAsync(TestDb db) => StartAppKit.StartAsync(db, map: app => app.MapPages(t => t == typeof(DeskProbePage), typeof(ShellTests).Assembly));

    [Fact]
    public async Task A_desktop_workspace_gets_the_desktop_shell_and_no_side_menu_or_pill()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartDeskAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var (response, html) = await kit.VisitAsync("/probe-desk", member);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("desktop", response.Headers.GetValues("X-Base-Workspace").Single());
        // the desktop shell: the taskbar (start, the apps, then the tray: search, bell, clock with the date, the person menu), the wall, the window and the launcher of a phone
        foreach (var part in new[] { "class=\"d-desk\"", "class=\"d-tray\"", "<b-clock", "class=\"d-wall\"", "class=\"d-work\"", "class=\"d-win focus", "class=\"d-dock ", "class=\"launcher", "id=\"d-start\"", "id=\"person-menu\"", "Todo content" })
            Assert.Contains(part, html);
        Assert.Contains("popovertarget=\"d-start\"", html);       // the start button opens the browser's own popover: no script
        Assert.Contains("<time", html);                            // date and time
        Assert.Contains("class=\"d-icons\"", html);                 // the wall has the person's grid as icons (decision 506)
        Assert.True(html.IndexOf("class=\"d-icons\"", StringComparison.Ordinal) < html.IndexOf("class=\"d-win focus", StringComparison.Ordinal));     // under the windows
        Assert.Contains("id=\"fo-dw-0\"", html);                    // the folder's panel, not the phone's id
        // the SHELL-01 frame is not there
        foreach (var gone in new[] { "class=\"shell\"", "class=\"side\"", "class=\"pill\"", "shell-tabs", "class=\"shell-head\"" })
            Assert.DoesNotContain(gone, html);
        Assert.DoesNotMatch(@"\sstyle\s*=", html);
        // any other page of the same app keeps the SHELL-01 frame
        Assert.Contains("class=\"side\"", (await kit.VisitAsync("/", member)).Html);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("right")]
    [InlineData("bottom")]
    public async Task The_taskbar_is_always_at_the_bottom_and_has_no_side_to_choose(string chosen)
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartDeskAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var (_, html) = await kit.VisitAsync("/probe-desk?dock=" + chosen, member);
        Assert.Contains("d-dock bottom", html);
        Assert.Single(Regex.Matches(html, "class=\"d-dock "));
        Assert.DoesNotContain("d-dock left", html);
        Assert.DoesNotContain("d-dock right", html);
        Assert.DoesNotContain("data-dock=", html);
        // the pinned apps are in the taskbar as links, and the open apps are added later by script into their own place
        var dock = Regex.Match(html, "class=\"d-dock .*?data-open", RegexOptions.Singleline).Value;
        Assert.Contains("aria-label=\"Todo\"", dock);
        Assert.Contains("href=\"https://files.example/\"", dock);
        Assert.DoesNotContain("Calendar", dock);                   // not pinned
        Assert.Contains("data-open", dock);
        // the tray stands at the right of the same bar: search, the bell, the clock (its zone is the person's, the script keeps it running) and the person
        var tray = Regex.Match(html, "class=\"d-tray\".*?</b-clock>", RegexOptions.Singleline).Value;
        Assert.Contains("popovertarget=\"d-notices\"", tray);
        Assert.Contains("<b-clock", tray);
        Assert.Contains("<time", tray);
        // the dock side is no setting any more: no form for it anywhere
        Assert.DoesNotMatch("name=\"kind\" value=\"dock\"", html);
    }

    [Fact]
    public async Task The_launcher_of_a_phone_works_without_script_the_drawer_the_recents_and_the_search_are_links_popovers_and_a_form()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartDeskAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var (_, html) = await kit.VisitAsync("/probe-desk", member);
        var launcher = Regex.Match(html, "<b-home class=\"launcher.*", RegexOptions.Singleline).Value;
        Assert.Contains("class=\"tiles l-fav", launcher);                                      // the favourites grid
        Assert.Matches("<button[^>]*popovertarget=\"l-drawer\"", launcher);              // the search pill opens the app drawer: the browser's popover
        Assert.Matches("<div[^>]*id=\"l-drawer\"[^>]*popover", launcher);
        Assert.Matches("<button[^>]*popovertarget=\"l-recents\"", launcher);
        Assert.Matches("<div[^>]*id=\"l-recents\"[^>]*popover", launcher);
        var drawer = Regex.Match(launcher, "id=\"l-drawer\".*?id=\"l-recents\"", RegexOptions.Singleline).Value;
        Assert.Contains("<form", drawer);                                                // the search of the drawer is a GET form
        Assert.Contains("method=\"get\"", drawer);
        Assert.Contains("<a class=\"tl\" href=\"/base/catalog\"", drawer);               // the apps are links
        Assert.Contains("Todo", Regex.Match(launcher, "id=\"l-recents\".*", RegexOptions.Singleline).Value);   // the open window is a card in the recents
        Assert.DoesNotContain("<script", launcher);
        // no id twice: the drawer's folders and the start popover's folders have their own ids
        var ids = Regex.Matches(html, "\\sid=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());

        // a search comes back as the drawer shown (a page without script cannot open a popover by itself), filtered on the server
        var (_, found) = await kit.VisitAsync("/probe-desk?q=cal", member);
        var shown = Regex.Match(found, "<div[^>]*id=\"l-drawer\"[^>]*>", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("popover", shown);
        Assert.Contains("l-shown", shown);
        Assert.Contains("<span>Calendar</span>", found);
    }

    [Fact]
    public async Task An_app_a_dock_item_a_window_and_the_desktop_carry_a_context_menu_that_is_the_menu_without_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartDeskAsync(db);
        var member = await kit.AddPersonAsync("Test Person", "member", "en");

        var (_, html) = await kit.VisitAsync("/probe-desk", member);
        foreach (var kind in new[] { "app", "dock", "window" })        // the desk's own menu (add a widget) is there only when the host has widgets: the demo desk
        {
            var hooks = Regex.Matches(html, $"<b-context[^>]*data-context=\"{kind}\"[^>]*>(.*?)</b-context>", RegexOptions.Singleline);
            Assert.True(hooks.Count >= 1, $"no context hook of the kind {kind}");
            // each hook holds the existing Menu: the "⋯" button (a summary) and its list, which is what a person without script uses
            if (kind != "dock") Assert.All(hooks, h => Assert.Matches("<b-menu><details class=\"menu-wrap[^>]*><summary[^>]*aria-label=\"[^\"]+\"", h.Value));
            Assert.Contains("<b-menu>", hooks[^1].Value);
        }
        // an app tile has actions of the desk: pin to the dock and to the favourites, posted to the page with the change of ChangeDesk
        Assert.Matches("name=\"kind\" value=\"pin\"", html);
        Assert.Matches("name=\"kind\" value=\"favourite\"", html);
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/ContextMenu\.js""", html);
    }

    [Fact]
    public void A_context_menu_is_a_custom_element_around_a_host_and_its_menu_and_knows_four_kinds()
    {
        var menu = new Menu("desk.app_menu", MenuItem.Link("common.close", "/x"));
        var html = HtmlWriterTests.Render((ref Html h) => new ContextMenu("app", menu, new Text("host")).Write(ref h), HtmlWriterTests.Texts([("desk.app_menu", "Menu"), ("common.close", "Close")]));
        Assert.StartsWith("<b-context data-context=\"app\">host<b-menu><details class=\"menu-wrap\">", html);
        Assert.EndsWith("</b-menu></b-context>", html);
        Assert.Throws<ArgumentException>(() => new ContextMenu("other", menu, new Text("host")));
        var script = Repo.Read("src", "Base.Ui", "Components", "ContextMenu", "ContextMenu.js");
        Assert.Contains("customElements.define('b-context'", script);
        foreach (var part in new[] { "contextmenu", "pointerdown", "pointerup", "ContextMenu", "F10", "Escape" }) Assert.Contains(part, script);
    }
}

/// <summary>The catalogue's demo desk (<c>/base/catalog/desk</c>, decision 389 part 4): a whole desktop with two example apps, inside the budget every page has.</summary>
public class DemoDeskTests
{
    [Fact]
    public async Task The_demo_desk_is_a_whole_desktop_inside_the_usual_budget()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");

        var response = await kit.Client.SendAsync(kit.Get("/base/catalog/desk", viewer.Token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("desktop", response.Headers.GetValues("X-Base-Workspace").Single());
        var html = await StartAppKit.Html(response);
        foreach (var part in new[] { "class=\"d-desk\"", "class=\"d-tray\"", "class=\"d-dock ", "class=\"launcher", "class=\"d-win", "example.com/" })
            Assert.Contains(part, html);
        Assert.DoesNotContain("class=\"side\"", html);
        Assert.Contains("data-context=\"desk\"", html);        // the demo has widgets: the desk's menu offers to add one
        // the demo's host knows its example apps: the frame policy names exactly their origins (decision 390), and the page is still never framed
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Matches("; frame-src (https://[a-z]+\\.example\\.com ?)+$", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("data-frame", html);

        // the usual budget (the demo desk declares 105 kB for the snap picker and a desk of its own): no service call, at most three trips
        var m = Regex.Match(StartAppKit.Counts(response), @"calls=(\d+), trips=(\d+), statements=\d+, bytes=(\d+)");
        Assert.Equal("0", m.Groups[1].Value);
        Assert.InRange(int.Parse(m.Groups[2].Value), 0, 3);
        Assert.InRange(int.Parse(m.Groups[3].Value), 1, 105_000);
        Assert.Equal("calls=3, trips=3, kb=105, declared=1", response.Headers.GetValues("X-Base-Budget").Single());
    }
}
