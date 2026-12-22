using Base.Ui;

namespace Base.Tests;

/// <summary>The option <c>InMenu</c> of a button and a link in a page's action bar (decision 856): a rare action stands behind the "⋮" from the start, as a normal menu line, not as a key of the dock.</summary>
public class PageActionsInMenuTests
{
    private static readonly TextSet Texts = HtmlWriterTests.Texts([("t.a", "Alpha"), ("t.b", "Beta"), ("t.c", "Gamma"), ("t.d", "Delta"), ("bar.more", "More"), ("bar.actions", "Actions")]);

    private static (string Bar, string Menu, string Whole) Write(bool dock, params IComponent[] acts)
    {
        var p = PageActions.Of([new ActionBar(null, null, acts)])!;
        var html = HtmlWriterTests.Render((ref Html h) => { if (dock) p.WriteButtons(ref h, "m", "dock-acts", dock: true); else p.WriteRest(ref h); }, Texts);
        var menu = html.IndexOf("class=\"menu act-menu\"", StringComparison.Ordinal);
        return (menu < 0 ? html : html[..menu], menu < 0 ? "" : html[menu..], html);
    }

    [Fact]
    public void In_the_dock_an_InMenu_button_and_link_stand_in_the_menu_as_direct_lines_and_not_as_keys()
    {
        var (bar, menu, _) = Write(true,
            new LinkButton("/a", "t.a", ButtonKind.Quiet),
            new Button("t.b", ButtonKind.Quiet) { InMenu = true, FormId = "f", Name = "do", Value = "x" },
            new LinkButton("/c", "t.c", ButtonKind.Quiet) { InMenu = true });
        Assert.Contains("href=\"/a\"", bar);
        Assert.DoesNotContain("Beta", bar); Assert.DoesNotContain("href=\"/c\"", bar);
        Assert.Contains("Beta", menu); Assert.Contains("href=\"/c\"", menu);
        Assert.DoesNotContain("<form", menu);                                   // direct children of the menu, so `.act-menu > .btn` styles them like the other lines
        Assert.DoesNotContain("dgo", menu);                                     // no colour change
        Assert.DoesNotMatch("""<button[^>]*page-more-btn[^>]*hidden""", bar + menu);    // the three dots show when only InMenu actions are left
    }

    [Fact]
    public void Without_InMenu_nothing_changes_and_with_nothing_behind_the_dots_the_dots_are_hidden()
    {
        var (bar, menu, all) = Write(true, new LinkButton("/a", "t.a", ButtonKind.Quiet), new Button("t.b", ButtonKind.Quiet) { FormId = "f" });
        Assert.Contains("href=\"/a\"", bar); Assert.Contains("Beta", bar);
        Assert.DoesNotContain("btn", menu);                                      // nothing behind the dots
        Assert.Matches("""page-more-btn[^>]*hidden""", all);
    }

    [Fact]
    public void An_InMenu_action_that_is_primary_is_still_the_main_action()
    {
        var (bar, menu, _) = Write(true, new LinkButton("/a", "t.a", ButtonKind.Primary) { InMenu = true }, new LinkButton("/c", "t.c", ButtonKind.Quiet) { InMenu = true });
        Assert.Contains("top-main", bar); Assert.Contains("href=\"/a\"", bar);
        Assert.DoesNotContain("href=\"/a\"", menu);
        Assert.Contains("href=\"/c\"", menu);
    }

    [Fact]
    public void The_phones_menu_holds_an_InMenu_action_like_every_other()
    {
        var (_, _, rest) = Write(false, new LinkButton("/a", "t.a", ButtonKind.Quiet), new LinkButton("/c", "t.c", ButtonKind.Quiet) { InMenu = true });
        Assert.Contains("href=\"/a\"", rest); Assert.Contains("href=\"/c\"", rest);
        Assert.True(rest.IndexOf("href=\"/a\"", StringComparison.Ordinal) < rest.IndexOf("href=\"/c\"", StringComparison.Ordinal));
    }
}
