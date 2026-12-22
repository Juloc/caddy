using System.Buffers;
using System.Text;
using Base.Service;
using Base.Ui;
using Base.Web.Catalogue;
using Microsoft.AspNetCore.Http;

namespace Base.Tests;

/// <summary>1.0.2, parts asked by the apps (part A): what protects (encoding of values, the paths of an upload, the numbers of a hint, the links of a hint) and pure logic (the short date at the edges of a year and in two zones).</summary>
public class Parts102aTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"), Auckland = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");

    private delegate void Wr(ref Html h);

    private static string Show(string language, Wr w, FormatContext? ctx = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real[language], "tok", null, null, ctx);
        w(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Render(IComponent c, string language = "en") => Show(language, (ref Html h) => c.Write(ref h));

    // ---- the tick button ----

    [Fact]
    public void The_label_of_a_tick_button_takes_the_title_of_the_row_encoded_and_a_done_row_posts_to_its_own_address()
    {
        var evil = "<b>\"x\" & y";
        var open = Render(new TickButton("/t/1/done", false, "catalog.p7a.tick.named") { LabelValues = [("title", evil)] });
        Assert.Contains("aria-label=\"Tick off &lt;b&gt;&quot;x&quot; &amp; y\"", open);
        Assert.Contains("title=\"Tick off &lt;b&gt;", open);
        Assert.DoesNotContain("<b>", open);
        Assert.Contains("name=\"done\" value=\"true\"", open);

        var done = Render(new TickButton("/t/1/done", true, "catalog.p7a.tick.undo") { DoneAction = "/t/1/remove", LabelValues = [("title", "A")], Fields = [("back", "/t")] });
        Assert.Contains("action=\"/t/1/remove\"", done);
        Assert.DoesNotContain("name=\"done\"", done);                      // a remove posts no state
        Assert.Contains("name=\"back\" value=\"/t\"", done);
        Assert.Contains("class=\"tick-button done\"", done);
        // a done row without an address of its own still posts done=false to the same place
        Assert.Contains("action=\"/t/1/done\"", Render(new TickButton("/t/1/done", true, "catalog.p7a.tick.label")));

        var row = Show("en", (ref Html h) => TickButton.Write(ref h, "/t/2/done", false, "catalog.p7a.tick.named", labelValues: [("title", "Write")], fields: [("back", "/t")]));
        Assert.Contains("aria-label=\"Tick off Write\"", row);
        Assert.Contains("action=\"/t/2/done\"", row);
    }

    // ---- the paths of a folder upload ----

    [Theory]
    [InlineData("site/css/a.css", true)]
    [InlineData("a.txt", true)]
    [InlineData("../x", false)]
    [InlineData("a/../x", false)]
    [InlineData("./x", false)]
    [InlineData("/etc/x", false)]
    [InlineData("C:/x", false)]
    [InlineData("c:x", false)]
    [InlineData("a\\b", false)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData("a\0b", false)]
    [InlineData("a\nb", false)]
    [InlineData("a\u007fb", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_upload_path_is_relative_and_clean_or_refused(string? path, bool good)
    {
        Assert.Equal(good, UploadPaths.TryClean(path, new UploadLimits(), out var clean));
        Assert.Equal(good ? path : "", clean);
    }

    [Fact]
    public void An_upload_path_is_held_to_its_caps_and_a_post_to_its_count_size_and_doubles()
    {
        var limits = new UploadLimits(MaxFiles: 2, MaxDepth: 3, MaxPathLength: 20, MaxTotalBytes: 10);
        Assert.True(UploadPaths.TryClean("a/b/c.txt", limits, out _));
        Assert.False(UploadPaths.TryClean("a/b/c/d.txt", limits, out _));           // too deep
        Assert.False(UploadPaths.TryClean(new string('a', 21), limits, out _));      // too long

        static IFormFileCollection Files(params (string Field, string Name, int Size)[] list)
        {
            var c = new FormFileCollection();
            foreach (var (field, name, size) in list) c.Add(new FormFile(new MemoryStream(new byte[size]), 0, size, field, name));
            return c;
        }
        var ok = UploadPaths.Read(Files(("site", "site/a.css", 3), ("site", "site/b.css", 3), ("other", "../x", 99)), "site", limits);
        Assert.True(ok.Ok);
        Assert.Equal(["site/a.css", "site/b.css"], ok.Value.Select(f => f.Path));                                   // a file of another field is not read
        Assert.Equal(["site/a.css"], UploadPaths.Read(Files(("site", "", 0), ("site", "site/a.css", 3)), "site", limits).Value.Select(f => f.Path));   // an empty chooser's part is no file
        Assert.Equal("upload.path", UploadPaths.Read(Files(("site", "site/../x", 1)), "site", limits).Error!.Code);
        Assert.Equal("upload.too_many", UploadPaths.Read(Files(("site", "a", 1), ("site", "b", 1), ("site", "c", 1)), "site", limits).Error!.Code);
        Assert.Equal("upload.too_large", UploadPaths.Read(Files(("site", "a", 6), ("site", "b", 6)), "site", limits).Error!.Code);
        Assert.Equal("upload.double", UploadPaths.Read(Files(("site", "a", 1), ("site", "a", 1)), "site", limits).Error!.Code);
        Assert.True(UploadPaths.Read(Files(), "site").Ok);
    }

    [Fact]
    public void A_files_and_folder_drop_writes_two_choosers_under_one_name_and_the_send_on_choose_mark()
    {
        var html = Render(new FileDrop("/up", "files") { FilesAndFolder = true, SendOnChoose = true, Id = "d" });
        Assert.Contains("<input class=\"drop-input\" id=\"d\" type=\"file\" name=\"files\" multiple>", html);
        Assert.Contains("<input class=\"drop-input drop-input-folder\" id=\"d-folder\" type=\"file\" name=\"files\" multiple webkitdirectory>", html);
        Assert.Contains("<label class=\"btn go drop-pick\" for=\"d\">", html);
        Assert.Contains("<label class=\"btn go drop-pick drop-pick-folder\" for=\"d-folder\">", html);
        Assert.Contains("<span>Choose files</span>", html);
        Assert.Contains("<span>Choose a folder</span>", html);
        Assert.Contains("aria-label=\"Drop files or folders here\"", html);
        Assert.Contains("data-both", html);
        Assert.Contains("data-auto", html);
        Assert.DoesNotContain("data-folder", html);
        Assert.Equal(1, html.Split("webkitdirectory").Length - 1);                                                  // only the second input is a folder chooser
        Assert.Contains("class=\"btn go drop-send\" type=\"submit\"", html);                                       // the button is there for a page without script
        var plain = Render(new FileDrop("/up", "files") { Multiple = true });
        Assert.DoesNotContain("data-both", plain);
        Assert.DoesNotContain("data-auto", plain);
        Assert.DoesNotContain("drop-input-folder", plain);
    }

    [Fact]
    public void A_folder_drop_asks_for_a_directory_and_says_so()
    {
        var html = Render(new FileDrop("/up", "site") { Folder = true });
        Assert.Contains("webkitdirectory", html);
        Assert.Contains("multiple", html);
        Assert.Contains("data-folder", html);
        Assert.DoesNotContain("webkitdirectory", Render(new FileDrop("/up", "site")));
    }

    [Fact]
    public void A_drop_writes_the_capture_attribute_only_when_asked_and_refuses_other_words()
    {
        Assert.Contains("capture=\"environment\"", Render(new FileDrop("/up", "photo") { Accept = "image/*", Capture = "environment" }));
        Assert.Contains("capture=\"user\"", Render(new FileDrop("/up", "photo") { Capture = "user" }));
        Assert.DoesNotContain("capture", Render(new FileDrop("/up", "photo")));
        Assert.Throws<ArgumentException>(() => Render(new FileDrop("/up", "photo") { Capture = "rear" }));
    }

    // ---- the short date ----

    [Fact]
    public void The_short_date_names_the_weekday_and_the_month_and_has_the_year_only_when_it_is_not_this_year()
    {
        var now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var ctx = new FormatContext(TimeZoneInfo.Utc, now);
        Assert.Equal("<time datetime=\"2026-11-22\">Sun 22 Nov</time>", Show("en", (ref Html h) => h.ShortDate(new DateOnly(2026, 11, 22)), ctx));
        Assert.Equal("<time datetime=\"2026-11-22\">So., 22. Nov.</time>", Show("de", (ref Html h) => h.ShortDate(new DateOnly(2026, 11, 22)), ctx));
        Assert.Contains(">Mon 4 Jan 2027<", Show("en", (ref Html h) => h.ShortDate(new DateOnly(2027, 1, 4)), ctx));              // next year: the year; no leading zero
        Assert.Contains(">Mi., 31. Dez. 2025<", Show("de", (ref Html h) => h.ShortDate(new DateOnly(2025, 12, 31)), ctx));
        Assert.Contains(">Do., 1. Jan.<", Show("de", (ref Html h) => h.ShortDate(new DateOnly(2026, 1, 1)), ctx));
        Assert.Contains(">Sa., 7. März<", Show("de", (ref Html h) => h.ShortDate(new DateOnly(2026, 3, 7)), ctx));
        // a moment: the element keeps UTC, the words are the person's day
        var moment = new DateTimeOffset(2026, 11, 22, 23, 30, 0, TimeSpan.Zero);
        Assert.StartsWith("<time datetime=\"2026-11-22T23:30:00Z\"", Show("en", (ref Html h) => h.ShortDate(moment), ctx));
        Assert.Contains(">Sun 22 Nov<", Show("en", (ref Html h) => h.ShortDate(moment), ctx));
        Assert.Contains(">Mon 23 Nov<", Show("en", (ref Html h) => h.ShortDate(moment), new FormatContext(Berlin, now)));             // 00:30 on the next day there
        Assert.Contains(">Mon 23 Nov<", Show("en", (ref Html h) => h.ShortDate(moment), new FormatContext(Auckland, now)));
        // the year edge in two zones: 31 Dec 23:30 UTC is already 1 Jan in Berlin; "this year" is the year of now in the person's zone
        var edge = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var newYear = new DateTimeOffset(2026, 12, 31, 23, 45, 0, TimeSpan.Zero);
        Assert.Contains(">Thu 31 Dec<", Show("en", (ref Html h) => h.ShortDate(edge), new FormatContext(TimeZoneInfo.Utc, newYear)));
        Assert.Contains(">Thu 31 Dec 2026<", Show("en", (ref Html h) => h.ShortDate(edge), new FormatContext(TimeZoneInfo.Utc, newYear.AddMinutes(30))));    // 15 minutes later, in a new year: the day got its year
        Assert.Contains(">Fri 1 Jan<", Show("en", (ref Html h) => h.ShortDate(edge), new FormatContext(Berlin, newYear)));                                // both are in 2027 there: no year
    }

    [Fact]
    public void Every_language_has_the_weekday_and_month_names_of_the_short_date()
    {
        foreach (var language in new[] { "de", "en" })
        {
            var set = Real[language];
            for (var i = 1; i <= 7; i++) Assert.True(set.Has("fmt.weekday." + i), language + " weekday " + i);
            for (var i = 1; i <= 12; i++) Assert.True(set.Has("fmt.month." + i), language + " month " + i);
            Assert.True(set.Has("fmt.short") && set.Has("fmt.short_year"));
        }
    }

    // ---- the chip of a toolbar and the picker's fields ----

    [Fact]
    public void A_chip_of_a_toolbar_can_say_a_text_with_values_that_are_encoded()
    {
        var html = Render(new Toolbar("catalog.p7a.toolbar.label", "/x") { Chips = [new ToolbarChip("", "/x?a", "catalog.p7a.toolbar.from", [("date", "<i>1</i> & 2")])] });
        Assert.Contains("<span>From &lt;i&gt;1&lt;/i&gt; &amp; 2</span>", html);
        Assert.Contains("Remove the filter From &lt;i&gt;1&lt;/i&gt; &amp; 2", html);
        Assert.DoesNotContain("<i>", html);
        // a plain chip stays as it was
        Assert.Contains("<span>Paid &amp; open</span>", Render(new Toolbar("catalog.p7a.toolbar.label", "/x") { Chips = [new ToolbarChip("Paid & open", "/x")] }));
    }

    [Fact]
    public void The_fields_of_a_category_picker_travel_with_its_form_and_its_search_encoded()
    {
        PickerItem[] items = [new("a", "A")];
        var html = Render(new CategoryPicker("/pick", "category", items) { SearchAction = "/pick", Fields = [("tx", "4\"2"), ("back", "/l?a=1&b=2")] });
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "name=\"tx\" value=\"4&quot;2\"").Count);          // the search form and the posting form
        Assert.Contains("name=\"back\" value=\"/l?a=1&amp;b=2\"", html);
        Assert.DoesNotContain("name=\"tx\"", Render(new CategoryPicker("/pick", "category", items)));
    }

    // ---- the hint with numbers and one link ----

    [Fact]
    public void A_hint_cookie_may_carry_one_item_reference_which_is_checked_again_when_read_and_the_name_is_cut_at_forty()
    {
        var id = Guid.Parse("01930000-0000-7000-8000-0000000000a1");
        var raw = HintCookie.Encode("k", [("n", 2)], null, new HintItem("item", id));
        Assert.Equal("k|n=2,@item:01930000-0000-7000-8000-0000000000a1", raw);
        var data = HintCookie.Decode(raw)!;
        Assert.Equal([("n", 2)], data.Values);
        Assert.Equal(new HintItem("item", id), data.Item);
        Assert.Null(data.Name);                                             // the name is never in the cookie
        Assert.Equal("k|@item:01930000-0000-7000-8000-0000000000a1", HintCookie.Encode("k", [], null, new HintItem("item", id)));
        Assert.Equal(new HintItem("item", id), HintCookie.Decode(HintCookie.Encode("k", [], new HintAction("/a", "l", true), new HintItem("item", id)))!.Item);
        Assert.Equal(new HintAction("/a", "l", true), HintCookie.Decode(HintCookie.Encode("k", [], new HintAction("/a", "l", true), new HintItem("item", id)))!.Action);

        // hostile or wrong references are dropped, the hint (and its numbers) stays
        foreach (var bad in new[] { "@item:not-a-guid", "@item:01930000-0000-7000-8000-0000000000A1", "@item:{01930000-0000-7000-8000-0000000000a1}", "@item:01930000000070008000-0000000000a1", "@item:00000000-0000-0000-0000-000000000000",
            "@Item:01930000-0000-7000-8000-0000000000a1", "@:01930000-0000-7000-8000-0000000000a1", "@item", "@averyveryverylongkind:01930000-0000-7000-8000-0000000000a1", "@it em:01930000-0000-7000-8000-0000000000a1", "@<b>:01930000-0000-7000-8000-0000000000a1",
            "@item:01930000-0000-7000-8000-0000000000a1x", "@1item:01930000-0000-7000-8000-0000000000a1" })
        {
            var read = HintCookie.Decode("k|n=2," + bad)!;
            Assert.Null(read.Item);
            Assert.Equal([("n", 2)], read.Values);
            Assert.Equal("k", read.Key);
        }
        Assert.Null(HintCookie.Decode("k|@ite|m:01930000-0000-7000-8000-0000000000a1")!.Item);
        Assert.Equal("k", HintCookie.Decode("k|@ite|m:01930000-0000-7000-8000-0000000000a1")!.Key);
        // only the first good one counts; the numbers after it are still read
        Assert.Equal(new HintItem("item", id), HintCookie.Decode("k|@bad:x,@item:01930000-0000-7000-8000-0000000000a1,@item:01930000-0000-7000-8000-0000000000a2,n=1")!.Item);
        Assert.Equal([("n", 1)], HintCookie.Decode("k|@item:01930000-0000-7000-8000-0000000000a1,n=1")!.Values);

        // the code that redirects cannot send a word as a kind
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [], null, new HintItem("It|em", id)));
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [], null, new HintItem("a_very_long_kind_name", id)));
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [], null, new HintItem("item", Guid.Empty)));

        // the name: cut at 40 characters, the last one an ellipsis; no control characters; nothing for nothing
        Assert.Equal("Buy milk", HintNames.Cut("  Buy milk\n"));
        Assert.Equal(new string('a', 40), HintNames.Cut(new string('a', 40)));
        Assert.Equal(new string('a', 39) + "…", HintNames.Cut(new string('a', 41)));
        Assert.Equal(40, HintNames.Cut(new string('b', 500))!.Length);
        Assert.Equal(new string('a', 38) + "…", HintNames.Cut(new string('a', 38) + "😀😀😀"));          // a surrogate pair is not cut in two
        Assert.Null(HintNames.Cut("   "));
        Assert.Null(HintNames.Cut(null));
    }

    [Fact]
    public void A_hint_cookie_carries_whole_numbers_and_one_local_link_and_what_is_read_back_is_checked_again()
    {
        var raw = HintCookie.Encode("catalog.hint.counts", [("changed", 12), ("kept", 0)], new HintAction("/l/undo?id=5", "catalog.hint.undo"));
        var data = HintCookie.Decode(raw)!;
        Assert.Equal("catalog.hint.counts", data.Key);
        Assert.Equal([("changed", 12), ("kept", 0)], data.Values);
        Assert.Equal(new HintAction("/l/undo?id=5", "catalog.hint.undo"), data.Action!.Value);
        Assert.Equal("a.key", HintCookie.Encode("a.key", [], null));                  // the old form is the same cookie
        Assert.Equal("a.key", HintCookie.Decode("a.key")!.Key);
        Assert.Empty(HintCookie.Decode("a.key")!.Values);
        Assert.Null(HintCookie.Decode("a.key")!.Action);

        // read back from a cookie the browser may have changed: what is not a whole number or a local path is dropped, never made into a word
        Assert.Equal([("kept", 3)], HintCookie.Decode("k|changed=12abc,kept=3,x=-1,y=1.5,z= 4,w=1234567890")!.Values);
        Assert.Equal([], HintCookie.Decode("k|changed=<script>,Bad=1,a b=2,=3,n=")!.Values);
        Assert.Equal([("a", 1), ("b", 2), ("c", 3), ("d", 4)], HintCookie.Decode("k|a=1,b=2,c=3,d=4,e=5,f=6")!.Values);          // at most four
        Assert.Equal([("a", 1)], HintCookie.Decode("k|a=1,a=2")!.Values);
        Assert.Null(HintCookie.Decode("k||https://example.com/x|link")!.Action);       // another server
        Assert.Null(HintCookie.Decode("k||//example.com/x|link")!.Action);
        Assert.Null(HintCookie.Decode("k||/x\\y|link")!.Action);
        Assert.Null(HintCookie.Decode("k||/x|")!.Action);
        Assert.Null(HintCookie.Decode("k||/x|link|more")!.Action);
        Assert.Equal("k", HintCookie.Decode("k||/x|link|more")!.Key);                  // the hint stays
        Assert.Null(HintCookie.Decode(""));
        Assert.Null(HintCookie.Decode("|a=1"));
        Assert.Null(HintCookie.Decode(new string('k', 401)));

        // the code that redirects cannot send a word or another server
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [("Name", 1)], null));
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [("n", 1)], new HintAction("https://example.com/", "l")));
        Assert.Throws<ArgumentException>(() => HintCookie.Encode("k", [("n", 1)], new HintAction("/a|b", "l")));
        Assert.Throws<ArgumentOutOfRangeException>(() => HintCookie.Encode("k", [("n", -1)], null));
        Assert.Throws<ArgumentException>(() => PageResult.Redirect("/x", "k", [("n", 1)], new HintAction("//example.com", "l")));
    }

    [Fact]
    public void A_hint_writes_its_numbers_and_its_link_and_a_text_the_numbers_do_not_fill_writes_nothing()
    {
        var data = HintCookie.Decode(HintCookie.Encode("catalog.hint.counts", [("changed", 12), ("kept", 3)], new HintAction("/l/undo?a=1&b=2", "catalog.hint.undo")));
        var html = Render(Hint.Of(data));
        Assert.Contains("<span class=\"toast-text\">12 changed, 3 kept.</span>", html);
        Assert.Contains("<a class=\"btn link toast-action\" href=\"/l/undo?a=1&amp;b=2\">Undo</a>", html);
        Assert.Contains("toast ok hint has-action", html);
        // a tampered cookie that leaves a place empty, or names a link text that does not exist, never fails the page
        Assert.Equal("", Render(Hint.Of(new HintData("catalog.hint.counts", [("changed", 1)], null))));
        Assert.DoesNotContain("<a ", Render(Hint.Of(new HintData("catalog.hint", [], new HintAction("/x", "no.such.key")))));
        Assert.DoesNotContain("<a ", Render(Hint.Of(new HintData("catalog.hint", [], new HintAction("https://example.com/", "catalog.hint.undo")))));
        Assert.Equal("", Render(Hint.Of(null)));
    }

    // ---- the icon of a confirmation ----

    [Fact]
    public void A_confirmation_has_the_icon_the_caller_names_and_a_danger_button_has_none_by_default()
    {
        Assert.DoesNotContain("<svg", Between(Render(new Confirm("catalog.confirm.title", "catalog.confirm.off_question", "name", "x", "catalog.confirm.off", "/x", "/y"))));
        Assert.Contains("<svg", Between(Render(new Confirm("catalog.confirm.title", "catalog.confirm.off_question", "name", "x", "catalog.confirm.off", "/x", "/y") { IconName = Ic.Trash })));
        Assert.Contains("<svg", Between(Render(new Confirm("catalog.confirm.title", "catalog.confirm.off_question", "name", "x", "catalog.confirm.off", "/x", "/y", danger: false))));       // not a danger: the tick
        static string Between(string html) { var at = html.IndexOf("btn dgo", StringComparison.Ordinal); at = at < 0 ? html.IndexOf("btn go", StringComparison.Ordinal) : at; return html[at..html.IndexOf("</button>", at, StringComparison.Ordinal)]; }
    }
}
