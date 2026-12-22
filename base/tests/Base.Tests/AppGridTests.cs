using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The app icon and the app grid (2.0, decision 389, KIT-04): an icon is an image of this server in one shape, the grid shows the favourites first, then the folders and the tiles, a folder opens without script, and
/// a search is a GET form filtered on the server (case and accents folded; a name that starts with it first, then a word that starts with it, then anywhere).
/// </summary>
public class AppGridTests
{
    private static readonly (string, string)[] Words =
    [
        ("grid.search", "Search apps"), ("grid.search_go", "Search"), ("grid.favourites", "Favourites"), ("grid.apps", "Apps"), ("grid.none", "No app found"), ("grid.none_text", "Try another word."), ("grid.folder", "Folder {name}"),
    ];

    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([("common.close", "Close"), .. Words]));

    private static AppEntry App(string id, string name, string keywords = "", string href = "/apps/x") => new(id, name, $"/app-icons/{id}.svg", href, keywords);

    private static readonly AppEntry[] Apps =
    [
        App("todo", "Todo", "tasks aufgaben"), App("calendar", "Kalender", "termine"), App("finance", "Finanzen", "money geld"), App("docs", "Dokumente"),
        App("notes", "Schulnotizen", "school", href: "https://notes.example/"), App("ai", "KI", "ai assistant"), App("cafe", "Café Karte"),
    ];

    private static DeskState State(string[]? favourites = null, params DeskFolder[] folders) => DeskState.Empty with { Favourites = favourites ?? [], Folders = folders };

    [Fact]
    public void The_dock_mark_stands_on_a_link_only_when_the_app_opted_in_and_may_be_framed()
    {
        var app = App("remote", "Remote", href: "https://remote.example/");
        string Tile(AppEntry a) => Render(new AppTile(a));
        Assert.DoesNotContain("data-dock", Tile(app with { Frame = true }));                 // not opted in
        Assert.DoesNotContain("data-dock", Tile(app with { Dock = true }));                  // opted in but not framable: a link in a new tab, nothing to hear
        Assert.Matches(@"<a class=""tl""[^>]*data-frame[^>]*data-dock", Tile(app with { Frame = true, Dock = true }));
    }

    private static string[] Names(string html) => [.. Regex.Matches(html, @"<a class=""tl""[^>]*><span class=""ico themed""[^>]*>.*?</span><span>([^<]*)</span></a>").Select(m => m.Groups[1].Value)];

    [Fact]
    public void An_app_icon_is_a_themed_symbol_or_letter_in_the_one_shape_and_never_an_image()
    {
        var html = Render(new AppIcon("/app-icons/todo.svg", "Todo", "check"));
        Assert.StartsWith("<span class=\"ico themed\" aria-hidden=\"true\"><svg class=\"icon\"", html);       // decorative: the name is next to it
        Assert.Contains("#check\"", html);
        Assert.DoesNotContain("<img", html);
        // without a symbol the first letter of the name, in the same themed span
        Assert.Equal("<span class=\"ico themed\" aria-hidden=\"true\">\u00c4</span>", Render(new AppIcon("/app-icons/x.svg", "\u00e4pfel")));
        Assert.Equal("<span class=\"ico themed\" aria-hidden=\"true\">K</span>", Render(new AppIcon(App("kal", "  Kalender") with { Symbol = "no-such-symbol" })));
        // the shape is one variable of the stylesheet, the circle on a phone is the same icon with another value: no second markup; the tint is the theme's
        var css = Repo.KitCss();
        Assert.Matches(@"--ico-r:\s*0\.28", css);
        Assert.Matches(@"\.ico-round\s*\{[^}]*--ico-r:\s*0\.5", css);
        Assert.Matches(@"\.ico\s*\{[^}]*border-radius:\s*calc\(var\(--i\) \* var\(--ico-r\)\)", css);
        Assert.Matches(@"\.ico\.themed\s*\{[^}]*--own:\s*var\(--ico-bg\);\s*background:\s*var\(--own\)[^}]*color:\s*var\(--ico-fg\)", css);
        var tokens = Repo.Read("src", "Base.Ui", "Kit", "tokens.css");
        Assert.Matches(@"--ico-bg:\s*light-dark\(", tokens);
        Assert.Matches(@"--ico-fg:\s*light-dark\(", tokens);
        // an address of another origin is never accepted (SEC-02): the hub shows another app's icon through its own address
        Assert.Throws<ArgumentException>(() => new AppIcon("https://other.example/icon.svg", "Other"));
        Assert.Throws<ArgumentException>(() => new AppIcon("//other.example/icon.svg", "Other"));
        Assert.Throws<ArgumentException>(() => new AppIcon("javascript:alert(1)", "Other"));
        // a tile is the icon and the name in a link; an app of another address opens in its own tab
        var tile = Render(new AppTile(App("notes", "Schulnotizen", href: "https://notes.example/")));
        Assert.Contains("<a class=\"tl\" href=\"https://notes.example/\" target=\"_blank\" rel=\"noopener noreferrer\"><span class=\"ico themed\"", tile);
        Assert.DoesNotContain("target=", Render(new AppTile(App("todo", "Todo"))));
    }

    [Theory]
    [InlineData("\"><script>alert(1)</script>")]
    [InlineData("javascript:alert(1)")]
    [InlineData("Check")]
    [InlineData("../icon")]
    [InlineData("")]
    public void Only_a_known_symbol_is_drawn(string symbol)
    {
        var html = Render(new AppIcon("/app-icons/todo.svg", "Todo", symbol));
        Assert.DoesNotContain("<svg", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.EndsWith(">T</span>", html);       // the letter instead
        foreach (var known in new[] { "check", "calendar", "folder", "shield" }) Assert.Contains("#" + known + "\"", Render(new AppIcon("/x.svg", "A", known)));
    }

    [Fact]
    public void The_favourites_come_first_then_the_folders_and_then_the_other_apps_by_name()
    {
        var state = State(["finance", "todo", "gone"], new DeskFolder("School", ["notes", "docs"]));          // an id nobody has is dropped
        var html = Render(new AppGrid(Apps, state, null, "/"));
        var favourites = html.IndexOf("grid-fav", StringComparison.Ordinal);
        var rest = html.IndexOf("grid-apps", StringComparison.Ordinal);
        var folder = html.IndexOf("class=\"tl folder\"", StringComparison.Ordinal);
        var panels = html.IndexOf("class=\"fo\"", StringComparison.Ordinal);
        Assert.True(favourites >= 0 && favourites < rest && rest < folder && folder < panels, "favourites, then the grid with the folders before the other apps");
        var fav = html[favourites..rest];
        Assert.Equal(["Finanzen", "Todo"], Names(fav));                                                         // in the order the person put them
        // the rest: not a favourite, not in a folder, by name with the case and accents folded (Café between Al... and Ka...)
        Assert.Equal(["Café Karte", "Kalender", "KI"], Names(html[rest..panels]));
        // an app in a folder is in the folder only (in the grid; its panel has it)
        Assert.DoesNotContain("<span>Dokumente</span>", html[rest..panels]);
        Assert.Contains("<span>Dokumente</span>", html[panels..]);
    }

    [Fact]
    public void A_folder_opens_without_script_as_a_popover_and_holds_its_apps_as_links()
    {
        var html = Render(new AppGrid(Apps, State([], new DeskFolder("School", ["notes", "docs"]), new DeskFolder("Empty", ["gone"])), null, "/"));
        // the button opens the popover that follows (the browser's own: it opens, closes and takes Escape with no script)
        var id = Regex.Match(html, @"<button class=""tl folder"" type=""button"" popovertarget=""([^""]+)""").Groups[1].Value;
        Assert.NotEmpty(id);
        var panel = Regex.Match(html, $@"<div class=""fo"" id=""{Regex.Escape(id)}"" popover>(.*?)</div></div>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("<div class=\"ft\">School</div>", panel);
        Assert.Equal(["Schulnotizen", "Dokumente"], Names(panel));
        Assert.DoesNotContain("<script", html);
        // a folder of ids nobody has is not drawn
        Assert.DoesNotContain(">Empty<", html);
        // the folder's face is the first four icons
        Assert.Equal(2, Regex.Matches(Regex.Match(html, @"<span class=""ico fold"">(?:<span class=""ico themed"".*?</span>)+").Value, "ico themed").Count);
        // two folders never share an id
        var two = Render(new AppGrid(Apps, State([], new DeskFolder("A", ["todo", "calendar"]), new DeskFolder("B", ["docs", "finance"])), null, "/"));
        Assert.Equal(2, Regex.Matches(two, "popovertarget=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct().Count());
        // a folder that holds one app (the others are gone) is no folder: the app stands among the others (decision 392)
        var one = Render(new AppGrid(Apps, State([], new DeskFolder("Half", ["todo", "gone"])), null, "/"));
        Assert.DoesNotContain("popovertarget", one);
        Assert.Contains("<span>Todo</span>", one);
    }

    [Fact]
    public void A_search_is_a_get_form_filtered_on_the_server_folding_case_and_accents()
    {
        var state = State(["finance"], new DeskFolder("School", ["notes"]));
        var form = Render(new AppGrid(Apps, state, null, "/desk"));
        Assert.Contains("<form class=\"grid-search\" method=\"get\" action=\"/desk\" role=\"search\">", form);
        Assert.Contains("name=\"q\"", form);
        Assert.DoesNotContain("_token", form);                                                                    // a get form carries no token

        // case and accents are folded both ways; the keywords count; a search shows the matches flat (no favourites, no folders), the folder's apps too
        Assert.Equal(["Café Karte"], Names(Render(new AppGrid(Apps, state, "CAFE", "/"))));
        Assert.Equal(["Café Karte"], Names(Render(new AppGrid(Apps, state, "café", "/"))));
        Assert.Equal(["Finanzen"], Names(Render(new AppGrid(Apps, state, "geld", "/"))));
        Assert.Equal(["Schulnotizen"], Names(Render(new AppGrid(Apps, state, "school", "/"))));
        var flat = Render(new AppGrid(Apps, state, "ka", "/"));
        Assert.DoesNotContain("grid-fav", flat);
        Assert.DoesNotContain("popovertarget", flat);
        // the order: the name starts with it, then a word of the name starts with it
        Assert.Equal(["Kalender", "Café Karte"], Names(Render(new AppGrid(Apps, State(), "ka", "/"))));
        // the text in the box comes back, encoded; nothing found says so
        var none = Render(new AppGrid(Apps, State(), "zz\"<b>", "/"));
        Assert.Contains("value=\"zz&quot;&lt;b&gt;\"", none);
        Assert.Contains("No app found", none);
        // a blank search is no search
        Assert.Contains("grid-apps", Render(new AppGrid(Apps, State(), "   ", "/")));
    }

    [Fact]
    public void The_fold_is_the_one_comparison_for_case_and_accents()
    {
        Assert.Equal("cafe", AppSearch.Fold("  CAFÉ "));
        Assert.Equal("uber strasse", AppSearch.Fold("Über Straße"));
        Assert.Equal(0, AppSearch.Rank("kalender", "ka"));
        Assert.Equal(1, AppSearch.Rank("cafe karte", "ka"));
        Assert.Equal(2, AppSearch.Rank("todo", "od"));
        Assert.Equal(-1, AppSearch.Rank("todo", "x"));
    }
}
