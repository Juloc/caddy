using System.Net;
using System.Text.RegularExpressions;
using Base.Ui;
using StartApp;

namespace Base.Tests;

/// <summary>
/// The app switcher of the desktop (2.0, slice 9, decision 395, SHELL-03): the markup the server writes for it (the element <c>b-switch</c> with its texts, the overview button of the menu bar, the home bar and "close all" of the phone),
/// that it is only on a Desktop page and only works with script, and the rules its script and its styles keep. The behaviour itself (Alt-switching, the overview, the swipe cards of a phone with the live frames) is driven in a browser by the walkthrough
/// (TEST-04); what a test here can say is that the server gives it everything it reads, and nothing it must not write itself.
/// </summary>
public class DeskSwitcherTests
{
    private static async Task<(HttpResponseMessage Response, string Html)> DeskPage(StartAppKit kit, string path, TestPerson? who = null)
    {
        var viewer = who ?? await kit.AddPersonAsync("Test Viewer", "viewer", "en");
        var response = await kit.Client.SendAsync(kit.Get(path, viewer.Token), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (response, await StartAppKit.Html(response));
    }

    [Fact]
    public async Task A_desktop_page_carries_the_switcher_and_the_overview_button_and_no_other_page_does()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var viewer = await kit.AddPersonAsync("Test Viewer", "viewer", "en");
        var (_, desk) = await DeskPage(kit, "/base/catalog/desk", viewer);

        // the element, inside the desk, before the menu bar, so that its :defined shows the button that only it can serve (PAGE-01: no script, no button)
        var tag = Regex.Match(desk, "<b-switch[^>]*>").Value;
        Assert.Contains("class=\"d-switch\"", tag);
        Assert.True(desk.IndexOf("<b-switch", StringComparison.Ordinal) < desk.IndexOf("class=\"d-dock ", StringComparison.Ordinal));
        Assert.True(desk.IndexOf("</b-switch>", StringComparison.Ordinal) < desk.IndexOf("</b-desk>", StringComparison.Ordinal));
        Assert.Matches(@"<script[^>]*src=""/a/[0-9a-f]{16}/c/Switch\.js""", desk);

        // the overview button of the menu bar, with its name (a button for the keyboard and the pointer; the key is in the guide)
        Assert.Matches("<button[^>]*class=\"[^\"]*d-sw-btn[^\"]*\"[^>]*data-switch=\"overview\"[^>]*aria-label=\"All windows\"|<button[^>]*data-switch=\"overview\"[^>]*aria-label=\"All windows\"[^>]*class=\"[^\"]*d-sw-btn", desk);
        // the empty overview, the phone's "close all" and the home bar are written by the server in the words of the person (never made by the script from text, SEC-05)
        foreach (var part in new[] { "class=\"d-over-empty\"", "No open windows", "data-switch=\"clear\"", "Close all", "data-switch=\"home\"", "class=\"d-altab\"", "aria-label=\"Switch windows\"" }) Assert.Contains(part, desk);
        // nothing inline (SEC-02), and no second launcher or desk made for it
        Assert.DoesNotMatch(@"\sstyle\s*=", desk);

        // a page that is no desktop has none of it
        var (_, plain) = await DeskPage(kit, "/", viewer);
        Assert.DoesNotContain("b-switch", plain);
        Assert.DoesNotContain("data-switch", plain);
        Assert.DoesNotContain("Switch.js", plain);
    }

    [Fact]
    public async Task The_launcher_still_lists_the_recent_apps_as_links_without_script()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        await using var kit = await StartAppKit.StartAsync(db);
        var (_, desk) = await DeskPage(kit, "/base/catalog/desk");
        // the button that opens the recents is the browser's popover invoker; the script of the switcher takes its click over, so without script it is what it was
        Assert.Matches("<button[^>]*popovertarget=\"l-recents\"", desk);
        Assert.Contains("id=\"l-recents\"", desk);
    }

    [Fact]
    public void The_switcher_texts_are_in_both_languages()
    {
        foreach (var file in new[] { "en.txt", "de.txt" })
        {
            var text = Repo.Read("src", "Base.Ui", "Texts", file);
            foreach (var key in new[] { "desk.overview", "desk.switcher", "desk.overview_empty", "desk.recents_clear", "desk.home" })
                Assert.Matches("(?m)^" + Regex.Escape(key) + " = .+$", text);
        }
    }

    [Fact]
    public void The_script_of_the_switcher_is_a_custom_element_that_writes_no_markup_and_asks_the_server_for_nothing()
    {
        var script = Repo.Read("src", "Base.Ui", "Components", "DeskFrame", "Switch.js");
        Assert.Contains("customElements.define('b-switch'", script);
        // the keys: Alt with Tab and, because a browser never gets Alt+Tab from the system, with the key above Tab (Backquote), released by Alt; Escape cancels; the overview has its own key
        foreach (var part in new[] { "'Tab'", "'Backquote'", "'Alt'", "'Escape'", "'KeyO'", "keyup", "pointerdown", "pointermove", "pointerup", "pointercancel", "data-frame", "data-switch" }) Assert.Contains(part, script);
        foreach (var bad in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function", "fetch(", "localStorage", "sessionStorage", "document.cookie", "XMLHttpRequest" }) Assert.DoesNotContain(bad, script);
    }

    [Fact]
    public void The_styles_of_the_switcher_are_in_the_kit_and_use_shadows_and_tints_not_lines()
    {
        var css = Repo.KitCss();
        foreach (var part in new[] { ".d-desk.sw-over", ".d-desk.sw-cards", ".d-desk.sw-app", ".d-altab", ".d-over-empty", ".d-homebar", "b-switch:defined ~" }) Assert.Contains(part, css);
        // the cards and the thumbnails are the real windows, scaled: a window keeps its frame and the overlay catches the pointer (the app behind it never sees a press)
        Assert.Matches(@"\.d-desk\.sw-(over|cards)[^{]*\.d-win[^{]*::after", css);
        Assert.Matches(@"scale\(var\(--k\)\)", css);
        // the lines of the switcher's block: no border or outline as a decoration (the owner's rule): a ring is a shadow
        var block = string.Join("\n", css.Split('\n').Where(l => Regex.IsMatch(l, @"\.d-desk\.sw-|\.d-altab|\.d-homebar|\.d-over-empty")));
        Assert.DoesNotMatch(@"\bborder(-(top|right|bottom|left|width|style|color))?\s*:\s*[1-9a-z]|\boutline\s*:\s*[1-9a-z]", block);
    }
}
