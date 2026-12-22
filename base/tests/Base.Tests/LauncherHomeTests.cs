using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The home screen of a phone's launcher (decision 467): the favourites in a grid and the pinned apps in the dock; a person who has chosen nothing still finds every app and a dock (the hub's desk was empty), and the strip at the
/// bottom edge that the swipe up starts from is there.
/// </summary>
public class LauncherHomeTests
{
    private static readonly TextSet En = Texts.Load(typeof(Page).Assembly)["en"];

    private static string Render(DeskState state, AppEntry[] apps, bool inline = false) =>
        HtmlWriterTests.Render((ref Html h) => new Launcher(state, apps, "/") { Inline = inline }.Write(ref h), En);

    private static AppEntry App(string id) => new(id, id.ToUpperInvariant(), $"/app-icons/{id}.svg", "/apps/" + id, "");

    private static readonly AppEntry[] Apps = [App("a"), App("b"), App("c"), App("d"), App("e"), App("f")];

    private static int Tiles(string html, string from, string to)
    {
        var start = html.IndexOf("l-" + from, StringComparison.Ordinal);
        var end = html.IndexOf("l-" + to, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, from);
        return Regex.Matches(html[start..end], "<a class=\"tl\"").Count;
    }

    [Fact]
    public void An_empty_desk_shows_every_app_on_the_home_screen_and_the_first_four_in_the_dock()
    {
        var html = Render(DeskState.Empty, Apps);
        Assert.Equal(6, Tiles(html, "fav", "dock"));
        Assert.Equal(4, Tiles(html, "dock", "edge"));
        Assert.Contains("class=\"l-edge\"", html);
    }

    [Fact]
    public void Chosen_favourites_and_pinned_apps_are_what_shows()
    {
        var html = Render(DeskState.Empty with { Favourites = ["b", "gone"], Pinned = ["c", "a"], Known = ["a", "b", "c", "d", "e", "f"] }, Apps);
        Assert.Equal(1, Tiles(html, "fav", "dock"));
        Assert.Equal(2, Tiles(html, "dock", "edge"));
    }

    [Fact]
    public void An_app_the_person_has_not_seen_comes_at_the_end_of_an_arranged_grid_and_without_a_known_list_none_does()
    {
        var arranged = DeskState.Empty with { Favourites = ["b", "a"], Arranged = true };
        var byId = Apps.ToDictionary(a => a.Id);
        Assert.Equal(["b", "a", "d", "e", "f"], Launcher.HomeSet(arranged with { Pinned = ["c"] }, Apps, byId, "/").Shown);               // old desk: no Known, favourites, folders and pinned count as known, the rest is new once
        Assert.Equal(["b", "a", "e", "f"], Launcher.HomeSet(arranged with { Known = ["a", "b", "c", "d"] }, Apps, byId, "/").Shown);       // new apps after the favourites, in the order of the list
        Assert.Equal(["b", "a"], Launcher.HomeSet(arranged with { Known = ["a", "b", "c", "d", "e", "f"] }, Apps, byId, "/").Shown);      // a removed app stays removed
        var folder = arranged with { Known = ["a", "b"], Folders = [new DeskFolder("F", ["c", "e"])] };
        Assert.Equal(["b", "a", "d", "f"], Launcher.HomeSet(folder, Apps, byId, "/").Shown);                                               // a new app that is in a folder is not a second icon
        Assert.Equal(6, Launcher.HomeSet(DeskState.Empty with { Known = [] }, Apps, byId, "/").Shown.Count);                              // a desk that shows everything is unchanged
    }

    [Fact]
    public void The_home_screen_is_one_scroll_area_with_the_names_under_the_icons_and_none_in_the_dock()
    {
        var html = Render(DeskState.Empty with { Favourites = ["a", "b"], Pinned = ["c"] }, Apps);
        Assert.StartsWith("<b-home class=\"launcher", html);
        var scroll = html.IndexOf("l-scroll", StringComparison.Ordinal);
        Assert.True(scroll > 0 && scroll < html.IndexOf("l-top", StringComparison.Ordinal) && html.IndexOf("l-fav", StringComparison.Ordinal) < html.IndexOf("l-dock", StringComparison.Ordinal));
        Assert.Contains("data-app=\"a\"", html);                                  // the home grid is arranged: its icons name their apps
        Assert.Contains("<span>A</span>", html);                                    // the name is in the markup (the stylesheet hides it in the dock only)
        Assert.Contains("value=\"off-home\"", html);                               // the menu of an icon removes it from home
        Assert.Contains("class=\"l-remove\"", html);
    }

    [Fact]
    public void An_app_in_a_folder_is_a_folder_on_the_home_screen_not_a_second_icon()
    {
        var html = Render(DeskState.Empty with { Favourites = ["a", "b", "c"], Folders = [new DeskFolder("Work", ["a", "b"])] }, Apps);
        Assert.Single(Regex.Matches(html, "data-app=\"a\""), m => m.Index < html.IndexOf("l-dock", StringComparison.Ordinal));       // only in the folder's panel
        Assert.Contains("data-app=\"c\"", html);
        Assert.Contains("popovertarget=\"fo-h-0\"", html);
    }

    [Fact]
    public void The_drawer_of_a_phone_is_one_flat_grid_of_every_app_by_name_without_headings_folders_or_forms()
    {
        var html = Render(DeskState.Empty with { Favourites = ["c"], Folders = [new DeskFolder("Work", ["a", "b"])] }, Apps);
        var drawer = html[html.IndexOf("id=\"l-drawer\"", StringComparison.Ordinal)..html.IndexOf("id=\"l-recents\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("grid-title", drawer);
        Assert.DoesNotContain("class=\"fo\"", drawer);
        Assert.DoesNotContain("<form class=\"fo-", drawer);
        Assert.DoesNotContain("<b-grid", drawer);
        Assert.Equal(6, Regex.Matches(drawer, "data-app=\"").Count);
        Assert.True(drawer.IndexOf("data-app=\"a\"", StringComparison.Ordinal) < drawer.IndexOf("data-app=\"b\"", StringComparison.Ordinal));
    }

    [Fact]
    public void An_arranged_desk_with_no_favourites_shows_an_empty_home_screen_not_every_app()
    {
        var html = Render(DeskState.Empty with { Arranged = true, Pinned = ["c"], Known = ["a", "b", "c", "d", "e", "f"] }, Apps);
        Assert.Equal(0, Tiles(html, "fav", "dock"));
        Assert.Equal(1, Tiles(html, "dock", "edge"));
    }

    [Fact]
    public void The_inline_launcher_of_the_catalogue_has_no_edge_strip()
    {
        Assert.DoesNotContain("l-edge", Render(DeskState.Empty, Apps, inline: true));
    }

    [Fact]
    public void The_dock_rule_is_one_place_the_pinned_apps_else_the_first_four_for_a_desk_nobody_arranged()
    {
        var byId = Apps.ToDictionary(a => a.Id);
        Assert.Equal(["a", "b", "c", "d"], Launcher.DockIds(DeskState.Empty, Apps, byId));
        Assert.Equal(["c", "a"], Launcher.DockIds(DeskState.Empty with { Pinned = ["c", "gone", "a"] }, Apps, byId));
        Assert.Empty(Launcher.DockIds(DeskState.Empty with { Arranged = true }, Apps, byId));
    }

    [Fact]
    public void The_desktop_icons_are_the_phones_grid_and_folders_with_their_own_panel_ids()
    {
        var byId = Apps.ToDictionary(a => a.Id);
        var state = DeskState.Empty with { Favourites = ["a", "b", "c"], Folders = [new DeskFolder("Work", ["a", "b"])], Known = ["a", "b", "c", "d", "e", "f"] };
        var (shown, folders) = Launcher.HomeSet(state, Apps, byId, "/", "dw-");
        Assert.Equal(["c"], shown);
        Assert.Single(folders);
        Assert.Equal(["a", "b", "c", "d", "e", "f"], Launcher.HomeSet(DeskState.Empty, Apps, byId, "/").Shown.Order().ToArray());
    }
}
