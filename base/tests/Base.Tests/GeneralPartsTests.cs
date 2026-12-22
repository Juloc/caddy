using System.Buffers;
using System.Text;
using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Base.Tests;

/// <summary>The general parts taken from Jularr (decision 825): the pager that loads in place, the cut text, the sortable list and the filter sheet. Markup, encoding, the pure rules, and what works without script.</summary>
public class GeneralPartsTests
{
    private static readonly (string, string)[] Words =
    [
        ("t.label", "Label"), ("t.a", "Alpha <&>"), ("t.b", "Beta"), ("pager.more", "Load more"), ("common.next", "Next"), ("common.close", "Close"), ("common.save", "Save"),
        ("more.more", "more"), ("more.less", "less"), ("sort.up", "Move up"), ("sort.down", "Move down"), ("sort.shown", "Shown:"), ("sort.moved", "Moved to {n}"),
        ("filtersheet.apply", "Apply"), ("filtersheet.reset", "Reset"), ("filtersheet.count", "{n} shown"), ("filtersheet.from", "From"), ("filtersheet.quick", "Quick picks"), ("filtersheet.without", "Without {name}"), ("filtersheet.to", "To"), ("t.sheet", "Filters"), ("t.all", "All"),
    ];

    private static string R(IComponent c, PageUses? uses = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), uses: uses);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static FormData Post(params (string Name, string Value)[] fields) =>
        new(new FormCollection(fields.GroupBy(f => f.Name).ToDictionary(g => g.Key, g => new StringValues(g.Select(f => f.Value).ToArray()))));

    private static void NoHooks(string html)
    {
        Assert.DoesNotMatch(@"\sstyle=", html);
        Assert.DoesNotMatch(@"\son[a-z]+=", html);
    }

    // ---- the pager ----

    [Fact]
    public void A_pager_without_a_part_is_the_plain_cursor_link_and_with_one_it_adds_the_element_and_its_script()
    {
        var plain = new PageUses();
        var html = R(new Pager("/list?after=9"), plain);
        Assert.Equal("<div class=\"pager\"><a class=\"btn ghost wide\" href=\"/list?after=9\" rel=\"next\">Next</a></div>", html);
        Assert.Empty(plain.Files);
        Assert.Equal("", R(new Pager(null) { Part = "/list/more" }));                       // nothing at the end, with a part too

        var uses = new PageUses();
        var live = R(new Pager("/list?after=9") { Part = "/list/more?after=9" }, uses);
        Assert.StartsWith("<b-pager><div class=\"pager\"><a class=\"btn ghost wide\" href=\"/list?after=9\" rel=\"next\" data-part=\"/list/more?after=9\">Load more</a></div></b-pager>", live);
        Assert.Equal(["c/Pager.js"], uses.Files);                                           // the real link stays inside, so no script is a page of links
        NoHooks(live);
    }

    // ---- the cut text ----

    [Fact]
    public void A_long_text_is_cut_with_a_details_beside_it_and_a_short_one_is_whole()
    {
        var text = new string('x', 300) + " <b>";
        var html = R(new MoreText(text, 3));
        Assert.StartsWith("<div class=\"more-text\"><p class=\"more-clip lines-3\">xxx", html);
        Assert.Contains(" &lt;b&gt;</p>", html);                                              // encoded
        Assert.Contains("<details class=\"more-toggle\"><summary><span class=\"more-on\">more</span><span class=\"more-off\">less</span></summary></details>", html);
        NoHooks(html);

        var short_ = R(new MoreText("A short note.", 3));
        Assert.Equal("<div class=\"more-text\"><p class=\"more-clip\">A short note.</p></div>", short_);
        Assert.Contains("lines-5", R(new MoreText("abc", 5) { MinLength = 1 }));              // a length of its own
        Assert.Throws<ArgumentOutOfRangeException>(() => R(new MoreText("abc", 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => R(new MoreText("abc", 7)));
    }

    // ---- the sortable list ----

    [Fact]
    public void A_sortable_row_posts_its_key_its_switch_and_two_buttons_that_work_without_script()
    {
        var uses = new PageUses();
        var html = R(new SortableList("order", "shown", "move", "t.label", new SortItem("a", "t.a", true, SubKey: "t.b"), new SortItem("b", null, false, "Own <name>")), uses);
        Assert.StartsWith("<b-sortable data-moved=\"Moved to {n}\"><button class=\"sr-only\" type=\"submit\" tabindex=\"-1\" aria-hidden=\"true\"></button><ol class=\"list sortable\" aria-label=\"Label\">", html);
        Assert.Contains("<li class=\"sort-row\" data-key=\"a\">", html);
        Assert.Contains("<input type=\"hidden\" name=\"order\" value=\"a\">", html);
        Assert.Contains("<input type=\"checkbox\" role=\"switch\" name=\"shown\" value=\"a\" checked>", html);
        Assert.Contains("<input type=\"checkbox\" role=\"switch\" name=\"shown\" value=\"b\">", html);   // off: no checked
        Assert.Contains("name=\"move\" value=\"a:down\"", html);
        Assert.Contains("name=\"move\" value=\"b:up\"", html);
        Assert.Contains("Own &lt;name&gt;", html);
        // the first row cannot go up, the last cannot go down; the grip is drawn for script only (CSS .armed) and hidden for a screen reader
        Assert.Matches("<button[^>]*name=\"move\" value=\"a:up\"[^>]*disabled", html);
        Assert.Matches("<button[^>]*name=\"move\" value=\"b:down\"[^>]*disabled", html);
        Assert.DoesNotMatch("<button[^>]*value=\"a:down\"[^>]*disabled", html);
        Assert.Contains("class=\"sort-grip\" aria-hidden=\"true\"", html);
        Assert.Equal(["c/SortableList.js"], uses.Files);
        // Enter in a field sends the page's save, never a move: a nameless submit button stands before every move button
        var firstSubmit = html.IndexOf("type=\"submit\"", StringComparison.Ordinal);
        Assert.True(firstSubmit > 0 && firstSubmit < html.IndexOf("name=\"move\"", StringComparison.Ordinal));
        Assert.Matches("^<b-sortable[^>]*><button class=\"sr-only\" type=\"submit\" tabindex=\"-1\" aria-hidden=\"true\"></button>", html);
        NoHooks(html);
    }

    [Theory]
    [InlineData("b", "up", "b,a,c", true)]
    [InlineData("b", "down", "a,c,b", true)]
    [InlineData("a", "up", "a,b,c", false)]        // the ends stay
    [InlineData("c", "down", "a,b,c", false)]
    [InlineData("c", "top", "c,a,b", true)]
    [InlineData("a", "bottom", "b,c,a", true)]
    [InlineData("x", "up", "a,b,c", false)]        // an unknown key
    [InlineData("b", "sideways", "a,b,c", false)]  // an unknown move
    public void A_move_changes_the_order_by_one_place_or_to_an_end(string key, string move, string expected, bool moved)
    {
        var order = new List<string> { "a", "b", "c" };
        Assert.Equal(moved, SortableList.Move(order, key, move));
        Assert.Equal(expected, string.Join(',', order));
    }

    [Fact]
    public void A_post_is_read_against_the_rows_that_were_offered()
    {
        string[] offered = ["a", "b", "c"];
        // saved as it stands, with b switched off
        var saved = SortableList.Read(Post(("order", "c"), ("order", "a"), ("order", "b"), ("shown", "c"), ("shown", "a")), "order", "shown", "move", offered);
        Assert.Equal(["c", "a", "b"], saved.Order);
        Assert.Equal(["c", "a"], saved.Shown);
        Assert.False(saved.Moved);
        // a pressed button moves the row; the page shows the list again
        var moved = SortableList.Read(Post(("order", "a"), ("order", "b"), ("order", "c"), ("move", "c:up"), ("shown", "b")), "order", "shown", "move", offered);
        Assert.Equal(["a", "c", "b"], moved.Order);
        Assert.True(moved.Moved);
        // a forged key is dropped, a row that was not posted keeps its place at the end, a twice-posted key counts once, a shown key that no row has is nothing
        var forged = SortableList.Read(Post(("order", "zzz"), ("order", "b"), ("order", "b"), ("shown", "zzz"), ("shown", "b"), ("move", "zzz:up")), "order", "shown", "move", offered);
        Assert.Equal(["b", "a", "c"], forged.Order);
        Assert.Equal(["b"], forged.Shown);
        Assert.False(forged.Moved);
        Assert.Equal(["a", "b", "c"], SortableList.Read(Post(), "order", "shown", "move", offered).Order);
    }

    [Fact]
    public void A_disabled_button_says_so()
    {
        Assert.Contains(" disabled", R(new Button("t.b", ButtonKind.Quiet) { Disabled = true }));
        Assert.DoesNotContain("disabled", R(new Button("t.b", ButtonKind.Quiet)));
    }

    // ---- the filter sheet ----

    [Fact]
    public void A_filter_sheet_is_a_get_form_in_a_bottom_sheet_with_real_choices()
    {
        var html = R(new FilterSheet("filters", "t.sheet", "/list",
            new FilterGroup("status", "t.label", [new("open", null, true, "Open <1>", 12), new("paid", "t.b")], AnyKey: "t.all"),
            new FilterGroup("tag", "t.label", [new("home", null, true, "Home"), new("work", null, false, "Work")], Multi: true))
        { Keep = [("sort", "new")], ResetHref = "/list", Count = 14, Ranges = [new FilterRange("from", "to", "t.label", 1950, 2026, 1990), new FilterRange("min", null, "t.b", 0, 10)] });
        Assert.Contains("<b-sheet class=\"quick-sheet\" id=\"filters\"", html);
        Assert.Contains("<b-filter><form", html);                                           // the script leaves empty fields out of the address
        Assert.Contains("method=\"get\"", html);
        Assert.Contains("action=\"/list\"", html);
        Assert.DoesNotContain("name=\"_token\"", html);                                     // a GET form carries no session token (SEC-04 is for posts)
        Assert.Contains("<input type=\"hidden\" name=\"sort\" value=\"new\">", html);
        // one choice: radios, with an All that sends nothing and is chosen only when no other is
        Assert.Contains("type=\"radio\" name=\"status\" value=\"\"", html);
        Assert.Contains("type=\"radio\" name=\"status\" value=\"open\" checked", html);
        Assert.DoesNotMatch("name=\"status\" value=\"\"[^>]*checked", html);
        Assert.Contains("Open &lt;1&gt;", html);
        Assert.Contains("<span class=\"chip-count\">12</span>", html);
        // several: check boxes under one name
        Assert.Contains("type=\"checkbox\" name=\"tag\" value=\"home\" checked", html);
        Assert.Contains("type=\"checkbox\" name=\"tag\" value=\"work\">", html);
        Assert.Contains("<span class=\"filter-count\" role=\"status\">14 shown</span>", html);
        Assert.Contains("href=\"/list\"", html);
        Assert.Contains(">Reset<", html);
        Assert.Contains(">Apply<", html);
        // a range: two number fields side by side with the bounds, the chosen start in its value; one bound is a single field
        Assert.Contains("<div class=\"fld-pair\">", html);
        Assert.Matches("name=\"from\"[^>]*min=\"1950\"[^>]*max=\"2026\"|min=\"1950\"[^>]*name=\"from\"", html);
        Assert.Contains("value=\"1990\"", html);
        Assert.Contains("name=\"to\"", html);
        Assert.Contains("name=\"min\"", html);
        Assert.Equal("#filters", FilterSheet.Opener("filters"));
        NoHooks(html);

        var none = R(new FilterSheet("f", "t.sheet", "/list", new FilterGroup("status", "t.label", [new("open", null, false, "Open")], AnyKey: "t.all")));
        Assert.Matches("name=\"status\" value=\"\" checked", none);                          // nothing chosen: All is
        Assert.DoesNotContain("filter-count", none);
        Assert.DoesNotContain(">Reset<", none);
    }

    [Fact]
    public void A_filter_sheet_has_quick_picks_without_boxes_and_a_row_of_the_persons_own()
    {
        var html = R(new FilterSheet("f", "t.sheet", "/list",
            new FilterGroup("genre", "t.label", [new("a", null, true, "Action"), new("b", null, false, "Drama", Not: true)], Multi: true, Exclude: true),
            new FilterGroup("lang", "t.label", [new("en", null, true, "English"), new("de", null, false, "German"), new("fr", null, false, "French")], Multi: true, Own: 2))
        { Quick = [new Chip("/list?genre=a", null, Text: "Action only")] });
        Assert.Contains("aria-label=\"Quick picks\"", html);
        Assert.Contains("href=\"/list?genre=a\"", html);
        Assert.True(html.IndexOf("Quick picks", StringComparison.Ordinal) < html.IndexOf("name=\"genre\"", StringComparison.Ordinal));   // the picks stand first
        Assert.Contains("name=\"genre_not\" value=\"a\">", html);
        Assert.Contains("name=\"genre_not\" value=\"b\" checked", html);
        Assert.Contains("Without Drama", html);
        Assert.DoesNotContain("lang_not", html);                                           // only a group that asks has the boxes
        Assert.Equal("genre_not", FilterGroup.NotName("genre"));
        // the person's own come first and a break follows them
        Assert.Matches("value=\"de\"[^>]*>.*?chip-sep.*?value=\"fr\"", html);
        Assert.DoesNotMatch("value=\"en\".*chip-sep.*value=\"de\"", html.Replace("value=\"de\"", "value=\"de\"")[..html.IndexOf("value=\"de\"", StringComparison.Ordinal)]);
    }

    [Fact]
    public void A_pager_can_name_the_list_it_extends()
    {
        var html = R(new Pager("/l?after=1") { Part = "/l/more", Into = "rows-1" });
        Assert.StartsWith("<b-pager data-into=\"rows-1\">", html);
        Assert.DoesNotContain("data-into", R(new Pager("/l?after=1") { Part = "/l/more" }));
        Assert.Throws<ArgumentException>(() => R(new Pager("/l") { Part = "/l/m", Into = "no spaces" }));
    }
}
