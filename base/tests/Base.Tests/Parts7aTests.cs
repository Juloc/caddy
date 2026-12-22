using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Base.Ui;

namespace Base.Tests;

/// <summary>
/// The small parts that need no script (1.0 step 7a): the markup against the classes of 0.x, what is encoded, the edge cases, and the pure logic (the period arithmetic, the paths of a spark, the addresses of chips) tested properly.
/// A size is a class, never a style, and no part writes an inline handler.
/// </summary>
public partial class Parts7aTests
{
    private static readonly (string, string)[] Words =
    [
        ("t.label", "Label"), ("spark.empty", "No data yet"), ("number.up", "up"), ("number.down", "down"), ("number.flat", "same"), ("t.a", "Alpha <&>"), ("t.b", "Beta"), ("ring.of", "{value} of {max}"), ("timeline.ok", "OK"), ("timeline.warn", "Warning"), ("timeline.danger", "Failed"), ("timeline.details", "Show the details"), ("t.left", "{value} left of {max}"), ("t.dns", "Record {name}"), ("t.cnt.one", "{n} change"), ("t.cnt.other", "{n} changes"), ("t.meta", "by {actor}"),
        ("steps.done", "(done)"), ("toolbar.active", "Active filters"), ("toolbar.remove", "Remove the filter {name}"), ("common.search", "Search"), ("common.more_choices", "More choices"),
        ("period.label", "Period"), ("period.previous", "Previous period"), ("period.next", "Next period"), ("period.choose", "Choose the kind"), ("period.month", "Month"), ("period.quarter", "Quarter"),
        ("period.year", "Year"), ("period.quarter_short", "Q{q} {year}"), ("period.m1", "Jan"), ("period.m2", "Feb"), ("period.m11", "Nov"), ("period.m12", "Dec"), ("months.m1", "J"), ("months.m2", "F"), ("months.label", "Done in {n} of the last 12 months"), ("t.dlg", "New"), ("common.close", "Close"),
    ];

    private static string R(IComponent c, string? token = null, IconSet? icons = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), token, icons);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void NoScriptHooks(string html)
    {
        Assert.DoesNotMatch(@"\sstyle=", html);                    // a size is a class (SEC-02)
        Assert.DoesNotMatch(@"\son[a-z]+=", html);                 // no inline handler
    }

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    // ---- the period arithmetic ----

    [Theory]
    [InlineData(PeriodKind.Month, 2026, 11, 15, 0, "2026-11-01", "2026-11-30")]
    [InlineData(PeriodKind.Month, 2026, 12, 31, 0, "2026-12-01", "2026-12-31")]
    [InlineData(PeriodKind.Month, 2024, 2, 10, 0, "2024-02-01", "2024-02-29")]      // a leap year
    [InlineData(PeriodKind.Month, 2026, 2, 10, 0, "2026-02-01", "2026-02-28")]
    [InlineData(PeriodKind.Month, 2026, 1, 5, -1, "2025-12-01", "2025-12-31")]      // a step back over the new year
    [InlineData(PeriodKind.Month, 2026, 12, 5, 1, "2027-01-01", "2027-01-31")]
    [InlineData(PeriodKind.Month, 2026, 3, 31, -13, "2025-02-01", "2025-02-28")]
    [InlineData(PeriodKind.Quarter, 2026, 11, 15, 0, "2026-10-01", "2026-12-31")]
    [InlineData(PeriodKind.Quarter, 2026, 1, 1, 0, "2026-01-01", "2026-03-31")]
    [InlineData(PeriodKind.Quarter, 2026, 3, 31, 0, "2026-01-01", "2026-03-31")]
    [InlineData(PeriodKind.Quarter, 2026, 4, 1, -1, "2026-01-01", "2026-03-31")]
    [InlineData(PeriodKind.Quarter, 2026, 1, 20, -1, "2025-10-01", "2025-12-31")]
    [InlineData(PeriodKind.Quarter, 2026, 12, 20, 1, "2027-01-01", "2027-03-31")]
    [InlineData(PeriodKind.Year, 2026, 6, 15, 0, "2026-01-01", "2026-12-31")]
    [InlineData(PeriodKind.Year, 2026, 12, 31, -1, "2025-01-01", "2025-12-31")]
    [InlineData(PeriodKind.Year, 2024, 1, 1, 2, "2026-01-01", "2026-12-31")]
    public void A_period_holds_its_whole_days_and_steps_by_whole_periods(PeriodKind kind, int y, int m, int d, int step, string from, string to)
    {
        var p = Period.Of(kind, D(y, m, d), step);
        Assert.Equal(kind, p.Kind);
        Assert.Equal(DateOnly.Parse(from), p.From);
        Assert.Equal(DateOnly.Parse(to), p.To);
    }

    [Fact]
    public void Stepping_forth_and_back_returns_to_the_same_period_and_the_edges_of_time_say_null()
    {
        foreach (var kind in Enum.GetValues<PeriodKind>())
        {
            var p = Period.Of(kind, D(2026, 8, 17));
            Assert.Equal(p, p.TryStep(5)!.Value.TryStep(-5));
            Assert.Equal(p.To.AddDays(1), p.TryStep(1)!.Value.From);                 // no gap and no overlap
        }
        Assert.Null(Period.TryOf(PeriodKind.Month, D(1, 1, 1), -1));
        Assert.Null(Period.TryOf(PeriodKind.Year, D(1, 6, 1), -1));
        Assert.NotNull(Period.TryOf(PeriodKind.Month, D(1, 1, 1)));
        Assert.Null(Period.TryOf(PeriodKind.Month, D(9999, 12, 31), 1));
        Assert.Null(Period.TryOf(PeriodKind.Quarter, D(9999, 11, 1), 1));
        Assert.Equal(D(9999, 12, 31), Period.Of(PeriodKind.Year, D(9999, 5, 5)).To);
        Assert.Throws<ArgumentOutOfRangeException>(() => Period.Of(PeriodKind.Month, D(1, 1, 1), -1));
    }

    [Fact]
    public void The_next_period_cannot_be_reached_past_max_and_a_kind_switch_keeps_the_day_in_view()
    {
        var nov = Period.Of(PeriodKind.Month, D(2026, 11, 15));
        Assert.True(nov.IsLast(D(2026, 11, 30)));                                     // December starts after the 30th of November
        Assert.False(nov.IsLast(D(2026, 12, 1)));
        Assert.False(nov.IsLast(null));
        Assert.True(Period.Of(PeriodKind.Month, D(9999, 12, 1)).IsLast(null));       // nothing after year 9999
        // to a quarter: the one that holds the first day of the month; to a year likewise
        Assert.Equal(D(2026, 10, 1), nov.SwitchTo(PeriodKind.Quarter).From);
        Assert.Equal(D(2026, 1, 1), nov.SwitchTo(PeriodKind.Year).From);
        // back from a quarter to a month: the first month of it
        Assert.Equal(D(2026, 10, 1), Period.Of(PeriodKind.Quarter, D(2026, 11, 15)).SwitchTo(PeriodKind.Month).From);
        // a switch never goes past max
        var q3 = Period.Of(PeriodKind.Quarter, D(2026, 7, 1));
        Assert.Equal(D(2026, 7, 1), q3.SwitchTo(PeriodKind.Month, D(2026, 8, 20)).From);
        var future = Period.Of(PeriodKind.Year, D(2027, 1, 1));
        Assert.Equal(D(2026, 11, 1), future.SwitchTo(PeriodKind.Month, D(2026, 11, 30)).From);     // January 2027 is past max: the month that holds max
    }

    [Fact]
    public void The_address_is_read_back_and_a_bad_one_is_the_default()
    {
        var today = D(2026, 11, 30);
        var p = Period.FromQuery("quarter", "2026-02-14", today);
        Assert.Equal((PeriodKind.Quarter, D(2026, 1, 1)), (p.Kind, p.From));
        Assert.Equal((PeriodKind.Month, D(2026, 11, 1)), (Period.FromQuery(null, null, today).Kind, Period.FromQuery(null, null, today).From));
        Assert.Equal(PeriodKind.Month, Period.FromQuery("decade", "2026-02-14", today).Kind);
        Assert.Equal(PeriodKind.Year, Period.FromQuery("decade", "2026-02-14", today, fallback: PeriodKind.Year).Kind);
        Assert.Equal(D(2026, 11, 1), Period.FromQuery("month", "2026-13-40", today).From);       // not a day: today
        Assert.Equal(D(2026, 11, 1), Period.FromQuery("month", "<script>", today).From);
        Assert.Equal(D(2026, 11, 1), Period.FromQuery("month", "2026-11-15 ", today).From);
        Assert.Equal(PeriodKind.Month, Period.FromQuery("year", "2026-05-05", today, kinds: [PeriodKind.Month, PeriodKind.Quarter]).Kind);   // a kind the page does not offer
        Assert.Equal(D(2026, 11, 1), Period.FromQuery("month", "2027-03-01", today, max: today).From);                                         // past max: the one that holds max
    }

    [Fact]
    public void The_stepper_writes_links_with_the_state_in_the_address_and_a_disabled_arrow_at_the_end()
    {
        var html = R(new PeriodStepper("/report", Period.Of(PeriodKind.Month, D(2026, 11, 15))) { Max = D(2026, 11, 30), Keep = [("q", "a b&c")] });
        Assert.Contains("class=\"step\" role=\"group\" aria-label=\"Period\"", html);
        Assert.Contains("href=\"/report?q=a%20b%26c&amp;kind=month&amp;day=2026-10-01\"", html);        // the arrow back
        Assert.Matches(@"<button class=""btn icon-only"" type=""button"" disabled aria-label=""Next period""", html);   // past max: not a link
        Assert.Contains("<span class=\"period-text\">Nov 2026</span>", html);
        Assert.Contains("kind=year&amp;day=2026-01-01", html);
        Assert.Contains("<a class=\"menu-item\" href=\"/report?q=a%20b%26c&amp;kind=month&amp;day=2026-11-01\" aria-current=\"true\">", html);
        Assert.Contains("<summary class=\"period-name\"", html);
        NoScriptHooks(html);

        var quarter = R(new PeriodStepper("/report?x=1", Period.Of(PeriodKind.Quarter, D(2026, 11, 15)))).ToString();
        Assert.Contains("Q4 2026", quarter);
        Assert.Contains("href=\"/report?x=1&amp;kind=quarter&amp;day=2026-07-01\"", quarter);           // a path with a query gets &
        Assert.DoesNotContain("disabled", quarter);                                                    // no max: the next one is reachable
        Assert.Contains("2026</span>", R(new PeriodStepper("/r", Period.Of(PeriodKind.Year, D(2026, 5, 5)))));

        // one kind: the name is plain text, not a menu
        var single = R(new PeriodStepper("/r", Period.Of(PeriodKind.Month, D(2026, 11, 5))) { Kinds = [PeriodKind.Month] });
        Assert.Contains("<span class=\"period-name\"><span class=\"period-text\">Nov 2026</span></span>", single);
        Assert.DoesNotContain("<details", single);

        // the first period that exists has no arrow back
        var first = R(new PeriodStepper("/r", Period.Of(PeriodKind.Month, D(1, 1, 1))));
        Assert.Contains("disabled aria-label=\"Previous period\"", first);
    }

    // ---- chips ----

    [Fact]
    public void A_chip_is_a_link_and_the_chosen_ones_are_marked_for_the_eye_and_the_screen_reader()
    {
        var html = R(new Chips("t.label", new Chip("/x?kind=a", "t.b", On: true), new Chip("/x?kind=<b>", null, Text: "Tom & <Jerry>", IconName: Ic.Check)));
        Assert.StartsWith("<div class=\"chips swipe\" role=\"group\" aria-label=\"Label\">", html);
        Assert.Contains("<a class=\"chip on\" href=\"/x?kind=a\" aria-current=\"true\">Beta</a>", html);
        Assert.Contains("href=\"/x?kind=&lt;b&gt;\">", html);
        Assert.Contains("Tom &amp; &lt;Jerry&gt;</a>", html);
        Assert.Contains("icons.svg#check", html);
        Assert.DoesNotContain("<Jerry>", html);
        Assert.Throws<ArgumentException>(() => R(new Chips("t.label", new Chip("javascript:alert(1)", "t.b"))));          // an address is checked where it is set
    }

    [Fact]
    public void A_chip_may_carry_a_tone_and_a_row_may_wrap_instead_of_swiping()
    {
        var html = R(new Chips("t.label", new Chip("/x", null, Text: "Torrent · no tunnel", Tone: "warn"), new Chip("/y", null, Text: "Bad", Tone: "danger"), new Chip("/z", null, Text: "Fine", Tone: "ok"), new Chip("/w", "t.a")) { Wrap = true });
        Assert.StartsWith("<div class=\"chips wraps\" role=\"group\"", html);                // wraps: no swipe class, no swipe element, no script
        Assert.DoesNotContain("swipe", html);
        Assert.Contains("<a class=\"chip warn\" href=\"/x\">Torrent · no tunnel</a>", html);
        Assert.Contains("class=\"chip danger\"", html);
        Assert.Contains("class=\"chip ok\"", html);
        Assert.Contains("<a class=\"chip\" href=\"/w\">", html);
        Assert.Throws<ArgumentException>(() => R(new Chips("t.label", new Chip("/x", "t.a", Tone: "pink"))));
        Assert.Contains("chips swipe", R(new Chips("t.label", new Chip("/x", "t.a"))));      // the default is unchanged
    }

    [Fact]
    public void Tabs_may_wrap_instead_of_swiping_and_a_number_box_may_carry_a_ready_text_label()
    {
        NavLink[] items = [new("/a", "t.a", Current: true), new("/b", "t.b")];
        var wrapped = R(new Tabs("t.label", items) { Wrap = true });
        Assert.StartsWith("<nav class=\"tabbar wraps\"", wrapped);
        Assert.DoesNotContain("swipe", wrapped);                                            // no swipe class, no swipe element
        Assert.Contains("aria-current=\"page\"", wrapped);
        var plain = R(new Tabs("t.label", items));
        Assert.Contains("tabbar swipe", plain);                                              // the default is unchanged
        Assert.Contains("swipe", plain);
        Assert.DoesNotContain("wraps", plain);

        var box = R(new NumberBox("clock", 7, "t.a"));
        Assert.Contains("<span>Alpha &lt;&amp;&gt;</span>", box);                                          // the default writes the key
        var named = R(NumberBox.OfText("clock", 7, "Jularr <Usenet>", "/x"));
        Assert.Contains("<span>Jularr &lt;Usenet&gt;</span>", named);
        Assert.DoesNotContain("<Usenet>", named);
        Assert.Contains("<b>7</b>", named);
        var viaInit = R(new NumberBox("clock", "1.3 GB", "t.a") { LabelText = "Name" });
        Assert.Contains("<span>Name</span>", viaInit);                                       // the text wins over the key
        Assert.DoesNotContain("Alpha", viaInit);
        Assert.Contains("<span>Name</span>", R(NumberBox.OfText("clock", "9 %", "Name")));
    }

    [Fact]
    public void A_badge_and_a_state_chip_take_a_ready_text_and_a_state_chip_may_be_paused()
    {
        var badge = R(Badge.OfText("VPN · <NL>", BadgeKind.Ok));
        Assert.Contains("class=\"badge ok\"", badge);
        Assert.Contains("icons.svg#check-circle", badge);
        Assert.Contains("VPN · &lt;NL&gt;</span>", badge);
        Assert.DoesNotContain("<NL>", badge);
        Assert.Contains("class=\"badge no\"", R(Badge.OfText("Plain")));
        var chip = R(StateChip.OfText("VPN · NL", "ok"));
        Assert.Contains("<span class=\"schip ok\">", chip);
        Assert.Contains("VPN · NL</span>", chip);
        var paused = R(new StateChip("t.b", "paused"));
        Assert.Contains("<span class=\"schip paused\">", paused);
        Assert.Contains("icons.svg#pause", paused);
        Assert.Contains("Beta</span>", paused);
        Assert.Throws<ArgumentException>(() => R(new StateChip("t.a", "sleeping")));
    }

    [Fact]
    public void A_meter_for_a_row_goes_in_Extra_under_the_second_line_inside_the_text_column()
    {
        var row = R(new ListRow(null, new Text("movie.mkv"), new Text("12 GB"), Badge.Ok("t.a")) { Extra = [new Meter(40, 100) { LabelText = "Progress" }] });
        var g = row.IndexOf("<div class=\"g\">", StringComparison.Ordinal);
        Assert.True(g >= 0);
        Assert.True(row.IndexOf("<span class=\"rm\">", StringComparison.Ordinal) is var rm && rm > g);
        var meter = row.IndexOf("role=\"meter\"", StringComparison.Ordinal);
        Assert.True(meter > rm && meter < row.IndexOf("</div> <span class=\"badge", StringComparison.Ordinal) , "the meter is inside the text column, after the second line, before the tags");
    }

    [Fact]
    public void A_chip_may_carry_a_count_and_a_group_may_show_its_label()
    {
        // decision 439
        var html = R(new Chips("t.label", new Chip("/x", "t.b", true, Count: 14), new Chip("/x?a=1", null, Text: "Home", Count: 3), new Chip("/x?a=2", "t.a")) { ShowLabel = true });
        Assert.StartsWith("<div class=\"chips swipe\" role=\"group\" aria-label=\"Label\"><span class=\"chips-label\" aria-hidden=\"true\">Label</span>", html);
        Assert.Contains("Beta <span class=\"chip-count\">14</span></a>", html);
        Assert.Contains("Home <span class=\"chip-count\">3</span></a>", html);
        Assert.Single(Regex.Matches(html, "chip-count\">14"));
        Assert.Equal(2, Regex.Matches(html, "chip-count").Count);
        Assert.DoesNotContain("chips-label", R(new Chips("t.label", new Chip("/x", "t.b"))));
    }

    [Fact]
    public void Twelve_months_are_squares_with_the_initial_of_who_did_it_and_one_sentence_for_a_screen_reader()
    {
        var html = R(new MonthSquares(new MonthSquare(new DateOnly(2026, 1, 1), 2, "<alex>"), new MonthSquare(new DateOnly(2026, 2, 1), 0, null)));
        Assert.StartsWith("<div class=\"month-squares\" role=\"img\" aria-label=\"Done in 1 of the last 12 months\">", html);
        Assert.Contains("<span class=\"ms on\">&lt;</span><span class=\"ms\"></span>", html);
        Assert.Contains("<span class=\"mn\" aria-hidden=\"true\">J</span><span class=\"mn\" aria-hidden=\"true\">F</span>", html);
    }

    [Fact]
    public void A_dialog_over_the_page_has_a_scrim_and_is_no_page_of_its_own()
    {
        var over = R(new DialogCard("t.dlg", "/items", [], [], []) { Over = true });
        Assert.StartsWith("<div class=\"sheet-scrim\"></div><dialog class=\"sheet\" ", over);
        Assert.DoesNotContain("as-page", over);
        var page = R(new DialogCard("t.dlg", "/items", [], [], []));
        Assert.StartsWith("<dialog class=\"sheet as-page\" ", page);
        Assert.DoesNotContain("sheet-scrim", page);
    }

    [Fact]
    public void The_address_of_a_chip_switches_one_value_and_keeps_the_others_in_order()
    {
        Assert.Equal("/list", Chips.Pick("/list", "kind", null));
        Assert.Equal("/list?kind=a%26b", Chips.Pick("/list", "kind", "a&b"));
        Assert.Equal("/list?x=1&kind=a", Chips.Pick("/list?x=1", "kind", "a"));
        Assert.Equal("/list?t=a&t=b&t=c", Chips.Toggle("/list", "t", ["a", "b"], "c"));
        Assert.Equal("/list?t=a&t=c", Chips.Toggle("/list", "t", ["a", "b", "c"], "b"));
        Assert.Equal("/list", Chips.Toggle("/list", "t", ["a"], "a"));                                // the last one off: the plain address
        Assert.Equal("/list?t=a%20b", Chips.Toggle("/list", "t", [], "a b"));
        Assert.Equal("/list?q=1&t=a", Chips.Toggle("/list?q=1", "t", [], "a"));
    }

    // ---- avatar ----

    [Fact]
    public void An_avatar_shows_the_picture_else_the_symbol_else_the_first_letter()
    {
        Assert.Equal("<span class=\"avatar av-row\" aria-hidden=\"true\">M</span>", R(new Avatar("  Maria Example")));
        Assert.Equal("<span class=\"avatar av-row cat-3 cat-soft\" aria-hidden=\"true\">C</span>", R(new Avatar("Corner Bakery") { Cat = 3 }));
        Assert.Equal("<span class=\"avatar av-row\" aria-hidden=\"true\"></span>", R(new Avatar("   ")));                           // no name, nothing to show
        Assert.Equal("<span class=\"avatar\" aria-hidden=\"true\">Ö</span>", R(new Avatar("Ö Test") { Size = AvatarSize.Small }));
        Assert.Contains("class=\"avatar av-head av-square\"", R(new Avatar("x") { Size = AvatarSize.Head, Square = true }));
        // a letter is a whole letter: an emoji with its modifier and a combining accent stay together
        Assert.Contains(">\U0001F44D\U0001F3FD</span>", R(new Avatar("\U0001F44D\U0001F3FD thumbs")));
        Assert.Contains(">é</span>", R(new Avatar("école")));
        // the category colour wraps around ten, also for a negative number
        Assert.Contains("cat-2 cat-soft", R(new Avatar("a") { Cat = 12 }));
        Assert.Contains("cat-9 cat-soft", R(new Avatar("a") { Cat = -1 }));
        // a symbol; and a name for a screen reader turns the mark into an image
        var icon = R(new Avatar { IconName = Ic.Bookmark, Cat = 6, Label = "Saved <3" });
        Assert.Contains("role=\"img\" aria-label=\"Saved &lt;3\"", icon);
        Assert.Contains("icons.svg#bookmark", icon);
        Assert.DoesNotContain("aria-hidden=\"true\">", icon.Split("<svg")[0]);
        // the picture: no category colour behind it, and the address is checked
        var image = R(new Avatar("A") { Image = "/img/a.png", Cat = 2 });
        Assert.Contains("class=\"avatar av-row av-image\"", image);
        Assert.Contains("<img src=\"/img/a.png\" alt=\"\" loading=\"lazy\" decoding=\"async\"></span>", image);
        Assert.DoesNotContain("cat-", image);
        Assert.Throws<ArgumentException>(() => R(new Avatar("A") { Image = "javascript:alert(1)" }));
    }

    // ---- ring, meter, spark ----

    [Theory]
    [InlineData(21, 30, 70)]
    [InlineData(0, 30, 0)]
    [InlineData(30, 30, 100)]
    [InlineData(45, 30, 100)]       // over the total is full
    [InlineData(-3, 30, 0)]
    [InlineData(5, 0, 0)]           // no total: empty, not a division by zero
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 67)]
    public void A_ring_draws_its_share_as_a_class_of_whole_percent(int value, int max, int percent)
    {
        var html = R(new Ring(value, max));
        Assert.Contains($"class=\"dial dial-p-{percent}\"", html);
        Assert.Contains($"aria-label=\"{value} of {max}\"", html);
        Assert.Contains($"<span class=\"dial-text\" aria-hidden=\"true\">{value}</span>", html);
        NoScriptHooks(html);
    }

    [Fact]
    public void A_meter_over_fractions_draws_them_with_a_whole_width_class_and_says_them_with_two_decimals()
    {
        var html = R(new Meter(3.2, 10) { LabelKey = "t.label" });
        Assert.Contains("aria-valuemax=\"10\" aria-valuenow=\"3.2\" aria-valuetext=\"32 %\"", html);
        Assert.Contains("meter-w-32\"", html);
        Assert.Contains("aria-valuenow=\"0.33\"", R(new Meter(1 / 3.0, 1.5)));
        Assert.Contains("meter-w-2\"", R(new Meter(0.001, 10)));                      // a tiny share is still seen
        Assert.Contains("aria-valuenow=\"10\"", R(new Meter(12.5, 10)));              // clamped
        Assert.Throws<ArgumentOutOfRangeException>(() => R(new Meter(double.NaN, 1)));
        Assert.Equal(R(new Meter(50, 100)), R(new Meter(50.0, 100.0)));                 // whole values written as whole ones
        Assert.Throws<ArgumentException>(() => R(new Meter(1.5, 2) { Tone = "x" }));
    }

    [Fact]
    public void A_number_box_takes_a_text_and_a_change_with_an_arrow_a_word_and_a_tone()
    {
        var html = R(new NumberBox("clock", "1.3 <GB>", "t.label") { Change = new NumberChange("+12 %", ChangeDirection.Up, "warn") });
        Assert.Contains("<b>1.3 &lt;GB&gt;<span class=\"number-change up warn\">", html);
        Assert.Contains("+12 %</span>", html);
        Assert.Contains("class=\"sr-only\">", html);                                  // the direction is said in words too
        Assert.DoesNotContain("number-change", R(new NumberBox("clock", 5, "t.label")));
        Assert.Contains("number-change flat", R(new NumberBox("clock", 5, "t.label") { Change = new NumberChange("0 %", ChangeDirection.Flat) }));
        Assert.Throws<ArgumentException>(() => R(new NumberBox("clock", 5, "t.label") { Change = new NumberChange("1", ChangeDirection.Up, "x\" onclick=\"y") }));
    }

    [Fact]
    public void A_number_box_takes_a_tag_a_second_line_and_a_selected_state_and_the_old_markup_is_unchanged()
    {
        Assert.Equal("<div><b>5</b><span>Label</span></div>", R(new NumberBox("clock", 5, "t.label")));
        var link = R(new NumberBox("clock", 5, "t.label", "/x") { Badge = new StateTag("ok") { Text = "Done" }, Sub = "of <9>", Selected = true });
        Assert.Contains("<a class=\"selected\" href=\"/x\" aria-current=\"true\"><span class=\"number-tag\">", link);
        Assert.Contains("class=\"badge ok", link);
        Assert.Contains("<span class=\"number-sub\">of &lt;9&gt;</span></a>", link);
        var plain = R(new NumberBox("clock", 5, "t.label") { Selected = true });
        Assert.StartsWith("<div class=\"selected\">", plain);
        Assert.DoesNotContain("aria-current", plain);
    }

    [Fact]
    public void A_number_strip_of_many_boxes_is_a_tile_grid_and_one_to_four_keep_their_layouts()
    {
        NumberBox B() => new("clock", 1, "t.label");
        Assert.Throws<ArgumentException>(() => R(new NumberStrip("t.label", B(), B(), B(), B(), B())));
        Assert.Throws<ArgumentException>(() => R(new NumberStrip("t.label")));
        Assert.StartsWith("<div class=\"trio many\"", R(new NumberStrip("t.label", B(), B(), B(), B(), B(), B()) { Many = true }));
        Assert.StartsWith("<div class=\"trio\" role", R(new NumberStrip("t.label", B(), B(), B())));
        Assert.StartsWith("<div class=\"trio n1\"", R(new NumberStrip("t.label", B())));
        Assert.StartsWith("<div class=\"trio n2\"", R(new NumberStrip("t.label", B(), B())));
        Assert.StartsWith("<div class=\"trio n4\"", R(new NumberStrip("t.label", B(), B(), B(), B())));
    }

    [Fact]
    public void A_panel_row_gives_every_panel_its_weight_and_refuses_a_bad_one()
    {
        var html = R(new PanelRow((2, new Text("a")), (1, new Text("b"))));
        Assert.Equal("<div class=\"panel-row\"><div class=\"panel-row-item w2\">a</div><div class=\"panel-row-item w1\">b</div></div>", html);
        Assert.Throws<ArgumentOutOfRangeException>(() => R(new PanelRow((0, new Text("a")))));
        Assert.Throws<ArgumentOutOfRangeException>(() => R(new PanelRow((7, new Text("a")))));
        Assert.Throws<ArgumentException>(() => R(new PanelRow()));
    }

    [Fact]
    public void A_ring_takes_a_state_a_text_and_a_label_and_refuses_another_state()
    {
        var html = R(new Ring(7, 30) { State = "warn", Text = "7 <d>", Label = "7 days <left>" });
        Assert.Contains("class=\"dial warn dial-p-23\"", html);
        Assert.Contains("aria-label=\"7 days &lt;left&gt;\"", html);
        Assert.Contains("7 &lt;d&gt;</span>", html);
        Assert.Throws<ArgumentException>(() => R(new Ring(1, 2) { State = "red\" onclick=\"x" }));
    }

    [Fact]
    public void A_meter_has_its_numbers_for_a_screen_reader_a_least_width_and_the_share_as_a_class()
    {
        var html = R(new Meter(3200, 10000) { LabelKey = "t.label", Text = "3.2 of 10 GB" });
        Assert.Contains("class=\"meter-row\" role=\"meter\" aria-label=\"Label\" aria-valuemin=\"0\" aria-valuemax=\"10000\" aria-valuenow=\"3200\" aria-valuetext=\"3.2 of 10 GB\"", html);
        Assert.Contains("<span class=\"meter-label\">Label</span><span class=\"meter-text\">3.2 of 10 GB</span>", html);
        Assert.Contains("<i class=\"mfill meter-w-32\"></i>", html);
        // the default words are the percent
        Assert.Contains("aria-valuetext=\"50 %\"", R(new Meter(50, 100)));
        Assert.Contains("<span class=\"meter-text\">50 %</span>", R(new Meter(50, 100)));
        // a value above zero is never thinner than the least width; zero is empty; over the total is full
        Assert.Contains("meter-w-2\"", R(new Meter(1, 1000)));
        Assert.Contains("meter-w-0\"", R(new Meter(0, 1000)));
        Assert.Contains("meter-w-5\"", R(new Meter(1, 1000) { MinPercent = 5 }));
        var over = R(new Meter(150, 100));
        Assert.Contains("meter-w-100\"", over);
        Assert.Contains("aria-valuenow=\"100\"", over);
        // no total: nothing to divide by
        Assert.Contains("aria-valuemax=\"1\"", R(new Meter(5, 0)));
        // the bare bar of a table cell has only the bar, and its label is its name
        var bare = R(new Meter(10, 100) { Bare = true, LabelText = "Disk <1>", Tone = "warn", Cat = 4 });
        Assert.Contains("class=\"meter-row bare warn cat-4\"", bare);
        Assert.Contains("aria-label=\"Disk &lt;1&gt;\"", bare);
        Assert.DoesNotContain("meter-head", bare);
        Assert.Throws<ArgumentException>(() => R(new Meter(1, 2) { Tone = "x\" onclick=\"y" }));
        NoScriptHooks(html + bare);
    }

    [Fact]
    public void The_path_of_a_spark_follows_the_rules_of_0x()
    {
        // 0 to 340 on a grid of 100 by 32: the line stays between y 4 (the highest) and y 30 (the lowest)
        Assert.Equal("M0 30 L50 17 L100 4", Spark.Line([0, 170, 340], 0, out var area));
        Assert.Equal("M0 30 L50 17 L100 4 L100 32 L0 32 Z", area);
        // a value of one point is a flat line of two
        Assert.Equal("M0 30 L100 30", Spark.Line([5], null, out _));
        Assert.Equal("M0 4 L100 4", Spark.Line([5], 0, out _));                  // against the bottom 0 the one value is the top
        // no min: the smallest value is the bottom
        Assert.Equal("M0 30 L100 4", Spark.Line([10, 20], null, out _));
        // min 0 for values above it is the bottom
        Assert.Equal("M0 17 L100 4", Spark.Line([10, 20], 0, out _));
        // numbers that are not numbers are left out, and none at all is nothing
        Assert.Equal("M0 30 L100 4", Spark.Line([double.NaN, 0, double.PositiveInfinity, 10], 0, out _));
        Assert.Equal("", Spark.Line([], 0, out var none));
        Assert.Equal("", none);
        Assert.Equal("", Spark.Line([double.NaN], 0, out _));
        // the fractions are cut to two places, with a point whatever the language
        Assert.Equal("M0 30 L33.33 21.33 L66.67 12.67 L100 4", Spark.Line([0, 1, 2, 3], 0, out _));
    }

    [Fact]
    public void A_spark_is_decoration_without_a_label_and_an_image_with_one()
    {
        var plain = R(new Spark([1, 2, 3]));
        Assert.StartsWith("<svg class=\"spark\" viewbox=\"0 0 100 32\" preserveaspectratio=\"none\" focusable=\"false\" aria-hidden=\"true\">", plain);
        Assert.Contains("<path class=\"sp-area\" d=\"M0 ", plain);
        Assert.Contains("<path class=\"sp-line\" d=\"M0 ", plain);
        Assert.DoesNotContain("<title>", plain);
        var named = R(new Spark([1, 2, 3]) { Label = "Requests <24h>: 1 to 3", Tone = "danger", Cat = 4 });
        Assert.Contains("class=\"spark danger cat-4\"", named);
        Assert.Contains("role=\"img\" aria-label=\"Requests &lt;24h&gt;: 1 to 3\"", named);
        Assert.Contains("<title>Requests &lt;24h&gt;: 1 to 3</title>", named);
        Assert.DoesNotContain("aria-hidden", named);
        NoScriptHooks(plain + named);
        // no values: the two paths are empty and nothing breaks
        Assert.Contains("<div class=\"spark-empty\"><div class=\"empty compact\">", R(new Spark([])));
        Assert.Contains("<p class=\"empty-title\">No data yet</p>", R(new Spark([])));
    }

    // ---- timeline ----

    [Fact]
    public void A_timeline_groups_the_entries_by_the_day_written_on_them_and_tells_the_state_in_words()
    {
        TimelineEntry[] entries =
        [
            new("Today", "ok", "Backup <done>", Time: "02:10", Meta: "3 files & 48 MB", IconName: Ic.Clock),
            new("Today", "warn", "Certificate", Body: "Renews by <itself>."),
            new("Yesterday", "danger", "Sync failed"),
        ];
        var html = R(new Timeline("t.label", entries));
        Assert.StartsWith("<div class=\"timeline\" role=\"list\" aria-label=\"Label\">", html);
        Assert.Equal(2, Regex.Matches(html, "class=\"timeline-day\" role=\"listitem\"").Count);
        Assert.Equal(3, Regex.Matches(html, "<li class=\"timeline-item ").Count);
        Assert.Contains("<h3 class=\"timeline-heading\">Today</h3>", html);
        Assert.Contains("<h3 class=\"timeline-heading\">Yesterday</h3>", html);
        Assert.Contains("<strong>Backup &lt;done&gt;</strong><span class=\"sr-only\">OK</span><span class=\"timeline-time\">02:10</span>", html);
        Assert.Contains("<div class=\"timeline-meta\">3 files &amp; 48 MB</div>", html);
        Assert.Contains("<div class=\"timeline-body\">Renews by &lt;itself&gt;.</div>", html);
        Assert.Contains("class=\"timeline-item warn\"", html);
        Assert.Contains("<span class=\"sr-only\">Warning</span>", html);
        Assert.Contains("<span class=\"sr-only\">Failed</span>", html);
        Assert.Contains("icons.svg#x\"", html);                                   // the icon of a failure
        Assert.Contains("icons.svg#alert\"", html);
        Assert.Contains("icons.svg#clock\"", html);                               // an icon of its own
        Assert.DoesNotContain("icons.svg#check\"", html);
        Assert.DoesNotContain("<done>", html);
        // balanced: every list and day is closed
        Assert.Equal(Regex.Matches(html, "<ol ").Count, Regex.Matches(html, "</ol>").Count);
        Assert.Equal(Regex.Matches(html, "<div").Count, Regex.Matches(html, "</div>").Count);
        NoScriptHooks(html);
        // an empty list is the empty list; a day that comes back later is a new heading, as written
        Assert.Equal("<div class=\"timeline\" role=\"list\" aria-label=\"Label\"></div>", R(new Timeline("t.label", [])));
        Assert.Equal(3, Regex.Matches(R(new Timeline("t.label", [entries[0], entries[2], entries[1]])), "timeline-day\"").Count);
        Assert.Throws<ArgumentException>(() => R(new Timeline("t.label", [new("Today", "great", "x")])));
    }

    /// <summary>
    /// The least number of bytes of several measurements of the same work (TEST-01). The counter of a thread is also moved by what the runtime does around it while the full suite runs in parallel (a collection that another thread
    /// triggers, a method promoted to optimised code, a refill of the allocation context, which counts in blocks): that only ever ADDS bytes, so the smallest of many runs is the work itself, and an entry that allocates anything
    /// still shows in every run, which is what the tests check. A warm-up of 10 comes first.
    /// </summary>
    private static long Least(Func<long> measure)
    {
        for (var i = 0; i < 10; i++) measure();
        var least = long.MaxValue;
        for (var i = 0; i < 25; i++) least = Math.Min(least, measure());
        return least;
    }

    [Fact]
    public void A_timeline_of_200_entries_allocates_no_more_than_one_of_2()
    {
        var entries = Enumerable.Range(0, 200).Select(i => new TimelineEntry("Day " + i / 20, i % 3 == 0 ? "ok" : i % 3 == 1 ? "warn" : "danger", "Entry <" + i + ">", Time: "10:00", Meta: "meta")).ToArray();
        var texts = HtmlWriterTests.Texts(Words);
        long Allocated(Timeline t)
        {
            using var buffer = new PooledBuffer(512 * 1024);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var h = new Html(buffer, texts);
            t.Write(ref h);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var small = new Timeline("t.label", entries.Take(2).ToArray());
        var large = new Timeline("t.label", entries);
        var a2 = Least(() => Allocated(small));
        var a200 = Least(() => Allocated(large));
        Assert.True(a200 <= a2 + 128, $"2 entries allocated {a2} bytes, 200 entries {a200} bytes: the entries are not streamed");
    }

    [Fact]
    public void A_timeline_entry_may_have_a_title_that_is_a_link_link_buttons_and_a_folding_part_all_encoded()
    {
        var html = R(new Timeline("t.label",
        [
            new("Today", "ok", "Run <1>") { Href = "/runs/1?a=1&b=2", Actions = [new TimelineAction("/runs/1", "t.a", Ic.Refresh), new TimelineAction("/runs/1/retry", "t.b")], Detail = new Text("Log <line>"), DetailOpen = true },
            new("Today", "warn", "Plain") { Detail = new Text("x"), DetailKey = "t.b" },
        ]));
        Assert.Contains("<strong><a href=\"/runs/1?a=1&amp;b=2\">Run &lt;1&gt;</a></strong>", html);
        Assert.Contains("<div class=\"timeline-actions\"><a class=\"btn ghost sm\" href=\"/runs/1\">", html);
        Assert.Contains("Alpha &lt;&amp;&gt;</a><a class=\"btn ghost sm\" href=\"/runs/1/retry\">Beta</a></div>", html);
        Assert.Contains("<details class=\"timeline-fold\" open><summary>", html);
        Assert.Contains("<span>Show the details</span>", html);                    // the default text of the fold
        Assert.Contains("<span>Beta</span></summary><div class=\"timeline-fold-body\">x</div></details>", html);   // its own text
        Assert.Contains("<div class=\"timeline-fold-body\">Log &lt;line&gt;</div>", html);
        Assert.Single(Regex.Matches(html, "<strong><a "));
        Assert.Equal(Regex.Matches(html, "<div").Count, Regex.Matches(html, "</div>").Count);
        Assert.Equal(Regex.Matches(html, "<details").Count, Regex.Matches(html, "</details>").Count);
        Assert.Throws<ArgumentException>(() => R(new Timeline("t.label", [new("Today", "ok", "x") { Href = "javascript:alert(1)" }])));
        Assert.Throws<ArgumentException>(() => R(new Timeline("t.label", [new("Today", "ok", "x") { Actions = [new TimelineAction("javascript:alert(1)", "t.a")] }])));
        NoScriptHooks(html);
        // an entry without any of it writes what it wrote before
        Assert.DoesNotContain("timeline-actions", R(new Timeline("t.label", [new("Today", "ok", "x")])));
        Assert.DoesNotContain("timeline-fold", R(new Timeline("t.label", [new("Today", "ok", "x")])));
    }

    [Fact]
    public void A_timeline_of_200_entries_with_links_actions_and_a_fold_allocates_no_more_than_one_of_2()
    {
        TimelineAction[] shared = [new("/x", "t.a"), new("/y", "t.b", Ic.Refresh)];     // one array for every entry: the page's choice
        var detail = new Text("Log <line>");
        var entries = Enumerable.Range(0, 200).Select(i => new TimelineEntry("Day " + i / 20, i % 3 == 0 ? "ok" : i % 3 == 1 ? "warn" : "danger", "Entry <" + i + ">", Time: "10:00", Meta: "meta")
            { Href = "/runs/" + i, Actions = shared, Detail = detail }).ToArray();
        var texts = HtmlWriterTests.Texts(Words);
        long Allocated(Timeline t)
        {
            using var buffer = new PooledBuffer(2 * 1024 * 1024);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var h = new Html(buffer, texts);
            t.Write(ref h);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var small = new Timeline("t.label", entries.Take(2).ToArray());
        var large = new Timeline("t.label", entries);
        var a2 = Least(() => Allocated(small));
        var a200 = Least(() => Allocated(large));
        Assert.True(a200 <= a2 + 128, $"2 entries allocated {a2} bytes, 200 entries {a200} bytes: the entries are not streamed");
    }

    [Fact]
    public void Parts_that_take_a_label_also_take_a_text_key_that_wins_over_the_plain_text()
    {
        var ring = R(new Ring(7, 30) { LabelKey = "t.left", Label = "plain", TextKey = "t.left", Text = "plain" });
        Assert.Contains("aria-label=\"7 left of 30\"", ring);
        Assert.Contains("aria-hidden=\"true\">7 left of 30</span>", ring);
        Assert.DoesNotContain("plain", ring);
        var meter = R(new Meter(3, 10) { LabelKey = "t.label", TextKey = "t.left", Text = "plain" });
        Assert.Contains("aria-valuetext=\"3 left of 10\"", meter);
        Assert.Contains("<span class=\"meter-text\">3 left of 10</span>", meter);
        Assert.DoesNotContain("plain", meter);
        var spark = R(new Spark([1, 2]) { LabelKey = "t.b", Label = "plain" });
        Assert.Contains("role=\"img\" aria-label=\"Beta\"", spark);
        Assert.Contains("<title>Beta</title>", spark);
        Assert.DoesNotContain("plain", spark);
        var avatar = R(new Avatar("Maria") { LabelKey = "t.a" });
        Assert.Contains("role=\"img\" aria-label=\"Alpha &lt;&amp;&gt;\"", avatar);
        var timeline = R(new Timeline("t.label", [new(null, "ok", null) { DayKey = "t.a", TitleKey = "t.b", MetaKey = "t.label", BodyKey = "t.left" }, new("Plain", "ok", "Plain") { DayKey = "t.a" }, new(null, "ok", "x") { DayKey = "t.label" }]));
        Assert.Contains("<h3 class=\"timeline-heading\">Alpha &lt;&amp;&gt;</h3>", timeline);
        Assert.Contains("<strong>Beta</strong>", timeline);
        Assert.Contains("<div class=\"timeline-meta\">Label</div>", timeline);
        Assert.Equal(3, Regex.Matches(timeline, "timeline-day\"").Count);     // the day is the key and the plain text together: three different days
        Assert.Contains("<h3 class=\"timeline-heading\">Label</h3>", timeline);
        // without a key everything stays as it was
        Assert.Contains("aria-label=\"plain\"", R(new Ring(1, 2) { Label = "plain" }));
    }

    [Fact]
    public void A_timeline_title_and_meta_line_of_several_pieces_are_joined_in_order_and_the_data_in_them_is_encoded()
    {
        var evil = "<script>x</script>\"";
        var html = R(new Timeline("t.label",
        [
            new("Today", "ok", "ignored") { TitleKey = "t.b", TitleParts = [Base.Ui.Words.Key("t.dns", ("name", evil)), Base.Ui.Words.Count("t.cnt", 1), Base.Ui.Words.Count("t.cnt", 3), Base.Ui.Words.Data(evil)], MetaParts = [Base.Ui.Words.Data(evil), Base.Ui.Words.Key("t.b"), Base.Ui.Words.Key("t.label")], MetaKey = "t.a" },
            new("Today", "ok", "x") { MetaKey = "t.meta", MetaValues = [("actor", evil)] },
        ]));
        const string safe = "&lt;script&gt;x&lt;/script&gt;&quot;";
        Assert.Contains($"<strong>Record {safe} · 1 change · 3 changes · {safe}</strong>", html);      // the parts win over the key and the plain text
        Assert.Contains($"<div class=\"timeline-meta\">{safe} · Beta · Label</div>", html);
        Assert.Contains($"<div class=\"timeline-meta\">by {safe}</div>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("ignored", html);
    }

    [Fact]
    public void A_timeline_action_and_a_row_link_may_open_in_a_new_tab_and_the_unsafe_address_is_still_refused()
    {
        var timeline = R(new Timeline("t.label", [new("Today", "ok", "x") { Actions = [new TimelineAction("https://example.com/log", "t.a", null, NewTab: true), new TimelineAction("/y", "t.b")] }]));
        Assert.Contains("href=\"https://example.com/log\" target=\"_blank\" rel=\"noopener noreferrer\">", timeline);
        Assert.Single(Regex.Matches(timeline, "target=\"_blank\""));
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words));
        RowAction.Link(ref h, "/items/", id, "/log", "t.b", Ic.Edit, RowKind.Quiet, newTab: true);
        Assert.Contains("href=\"/items/11111111-2222-3333-4444-555555555555/log\" target=\"_blank\" rel=\"noopener noreferrer\"", Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Throws<ArgumentException>(() => R(new Timeline("t.label", [new("Today", "ok", "x") { Actions = [new TimelineAction("javascript:alert(1)", "t.a", null, true)] }])));
        NoScriptHooks(timeline);
    }

    // ---- post button ----

    [Fact]
    public void A_post_button_with_NewTab_opens_its_answer_in_a_new_tab_form_and_link_alike()
    {
        var html = R(new PostButton("/items/1/preview", "t.a") { NewTab = true, Fields = [("id", "1")] }, token: "tok");
        Assert.StartsWith("<form method=\"post\" action=\"/items/1/preview\" target=\"_blank\" rel=\"noopener noreferrer\"><input type=\"hidden\" name=\"_token\"", html);
        Assert.DoesNotContain("target", R(new PostButton("/items/1/preview", "t.a"), token: "tok"));
        var ask = R(new PostButton("/items/1/forget", "t.b") { NewTab = true, ConfirmHref = "/items/1/forget-ask" });
        Assert.Contains("href=\"/items/1/forget-ask\" target=\"_blank\" rel=\"noopener noreferrer\"", ask);
        var confirming = R(new PostButton("/items/1/forget", "t.b") { NewTab = true, Confirms = "forget" }, token: "tok");
        Assert.Contains("target=\"_blank\"", confirming);
        Assert.Contains("name=\"_confirms\"", confirming);
        NoScriptHooks(html + ask + confirming);
    }

    [Fact]
    public void A_post_button_is_a_form_with_the_token_hidden_values_and_one_button_or_a_link_to_the_page_that_asks_first()
    {
        var html = R(new PostButton("/items/1/resume", "t.a") { Kind = ButtonKind.Tonal, IconName = Ic.Refresh, Fields = [("id", "<1>"), ("next", "/list?a=1&b=2")], Name = "do", Value = "x\"y" }, token: "tok");
        Assert.StartsWith("<form method=\"post\" action=\"/items/1/resume\"><input type=\"hidden\" name=\"_token\"", html);
        Assert.Contains("value=\"tok\"", html);
        Assert.Contains("<input type=\"hidden\" name=\"id\" value=\"&lt;1&gt;\">", html);
        Assert.Contains("name=\"next\" value=\"/list?a=1&amp;b=2\"", html);
        Assert.Contains("<button class=\"btn sm\" type=\"submit\" name=\"do\" value=\"x&quot;y\">", html);
        Assert.EndsWith("Alpha &lt;&amp;&gt;</button></form>", html);
        // a step that cannot be undone leads to the page that asks: a link, no form, no token
        var ask = R(new PostButton("/items/1/forget", "t.b") { ConfirmHref = "/items/1/forget-ask", Kind = ButtonKind.QuietDanger, IconOnly = true, IconName = Ic.Trash }, token: "tok");
        Assert.DoesNotContain("<form", ask);
        Assert.DoesNotContain("tok", ask);
        Assert.Contains("<a class=\"btn ghost dgo icon-only sm\" href=\"/items/1/forget-ask\" aria-label=\"Beta\" title=\"Beta\">", ask);
        Assert.Throws<ArgumentException>(() => R(new PostButton("javascript:alert(1)", "t.a")));
        Assert.Throws<ArgumentException>(() => R(new PostButton("/x", "t.a") { ConfirmHref = "javascript:alert(1)" }));
        NoScriptHooks(html + ask);
    }

    [Fact]
    public void A_row_button_can_name_the_step_it_confirms_so_its_button_is_the_confirmation_and_the_others_do_not()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "tok");
        PostButton.WriteConfirming(ref h, "things.delete", "/items/", id, "/delete", "t.b", ButtonKind.QuietDanger, null, false, ("next", "/list"));
        PostButton.WriteConfirming(ref h, "things.wipe", "/wipe", "t.b");
        RowAction.Post(ref h, "/items/", id, "/remove", "t.b", Ic.Trash, RowKind.Danger, "do", "1", "/list", "things.remove");
        RowAction.Post(ref h, "/items/", "key", "/remove", "t.b", Ic.Trash, RowKind.Danger, "do", "1", "/list", "things.key");
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        foreach (var purpose in new[] { "things.delete", "things.wipe", "things.remove", "things.key" })
            Assert.Contains($"<input type=\"hidden\" name=\"_confirms\" value=\"{purpose}\">", html);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(html, "name=\"_confirms\"").Count);
        // the instance form and a row without a purpose
        var one = R(new PostButton("/items/1/go", "t.a") { Confirms = "things.go" }, token: "tok");
        Assert.Contains("name=\"_confirms\" value=\"things.go\"", one);
        Assert.DoesNotContain("_confirms", R(new PostButton("/items/1/go", "t.a"), token: "tok"));
        var plain = new ArrayBufferWriter<byte>();
        var h2 = new Html(plain, HtmlWriterTests.Texts(Words), "tok");
        RowAction.Post(ref h2, "/items/", id, "/done", "t.b", Ic.Check, RowKind.Main, "done", "1", "/list");
        Assert.DoesNotContain("_confirms", Encoding.UTF8.GetString(plain.WrittenSpan));
    }

    [Fact]
    public void The_static_post_button_of_a_list_makes_the_same_form_and_200_of_them_allocate_what_2_do()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "tok");
        PostButton.Write(ref h, "/items/", id, "/resume", "t.b", ButtonKind.Tonal, null, false, ("next", "/list"));
        PostButton.Write(ref h, "/resume", "t.b");
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("action=\"/items/11111111-2222-3333-4444-555555555555/resume\"", html);
        Assert.Contains("name=\"next\" value=\"/list\"", html);
        Assert.Contains("<form method=\"post\" action=\"/resume\">", html);
        var texts = HtmlWriterTests.Texts(Words);
        long Allocated(int n)
        {
            using var big = new PooledBuffer(2 * 1024 * 1024);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var w = new Html(big, texts, "tok");
            for (var i = 0; i < n; i++) PostButton.Write(ref w, "/items/", id, "/resume", "t.b", ButtonKind.Quiet, Ic.Refresh, false, ("next", "/list"), ("id", "x"));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var a2 = Least(() => Allocated(2));
        var a200 = Least(() => Allocated(200));
        Assert.True(a200 <= a2 + 128, $"2 buttons allocated {a2} bytes, 200 buttons {a200} bytes");
    }

    // ---- folding card, steps ----

    [Fact]
    public void A_folding_card_is_a_details_whose_summary_is_the_head()
    {
        var html = R(new FoldCard("t.a", new Text("Body <1>")) { SubText = "Sub & more", Open = true, Lead = new Ring(1, 2), Actions = [new LinkButton("/x", "t.b", ButtonKind.Quiet)] });
        Assert.StartsWith("<details class=\"panel fold-card\" open><summary class=\"fold-toggle\">", html);
        Assert.Contains("<span class=\"fold-text\"><strong>Alpha &lt;&amp;&gt;</strong><span>Sub &amp; more</span></span>", html);
        Assert.Contains("fold-chevron", html);
        Assert.Contains("<div class=\"fold-extra\"><a class=\"btn ghost\" href=\"/x\">", html);
        Assert.Contains("</summary><div class=\"fold-body\">Body &lt;1&gt;</div></details>", html);
        Assert.Contains("class=\"dial ", html);                                   // the lead stands in the head
        NoScriptHooks(html);
        var closed = R(new FoldCard("t.a", new Text("x")) { TitleText = "Own <title>" });
        Assert.StartsWith("<details class=\"panel fold-card\"><summary", closed);
        Assert.Contains("<strong>Own &lt;title&gt;</strong>", closed);
        Assert.DoesNotContain("fold-extra", closed);
        Assert.DoesNotContain("fold-values", closed);
        Assert.DoesNotContain("has-values", closed);                              // only a head with figures may wrap
        // values stand inside the summary (so they show when folded), after the text and before the actions, encoded
        var valued = R(new FoldCard("t.a", new Text("x")) { Values = new Text("1 <EUR>"), Actions = [new LinkButton("/x", "t.b", ButtonKind.Quiet)] });
        Assert.Contains("<summary class=\"fold-toggle has-values\">", valued);
        Assert.Matches("</span><span class=\"fold-values\">1 &lt;EUR&gt;</span><div class=\"fold-extra\">.*</summary>", valued);
    }

    [Fact]
    public void Text_steps_are_numbered_and_flow_steps_mark_done_now_and_next()
    {
        var text = R(new TextSteps(new T("t.a"), new Text("Second")) { LabelKey = "t.label" });
        Assert.StartsWith("<ol class=\"text-steps\" aria-label=\"Label\">", text);
        Assert.Contains("<li class=\"text-step\"><span class=\"text-step-n\" aria-hidden=\"true\">1</span><span class=\"text-step-body\">Alpha &lt;&amp;&gt;</span></li>", text);
        Assert.Contains("<span class=\"text-step-n\" aria-hidden=\"true\">2</span><span class=\"text-step-body\">Second</span>", text);
        Assert.Equal("<ol class=\"text-steps\"></ol>", R(new TextSteps()));

        var flow = R(new FlowSteps("t.label", "mid", new FlowStep("a", "t.a", "/back/a"), new FlowStep("mid", "t.b", "/back/mid"), new FlowStep("c", "t.label", "/back/c")));
        Assert.StartsWith("<ol class=\"flow-steps\" aria-label=\"Label\">", flow);
        Assert.Contains("<li class=\"flow-step done\"><a class=\"step-in\" href=\"/back/a\"><span class=\"step-mark\" aria-hidden=\"true\"><svg", flow);   // a done step with an address is a link, with a check
        Assert.Contains("<span class=\"sr-only\">(done)</span></a>", flow);
        Assert.Contains("<li class=\"flow-step now\" aria-current=\"step\"><span class=\"step-in\"><span class=\"step-mark\" aria-hidden=\"true\">2</span>", flow);
        Assert.Contains("<li class=\"flow-step next\"><span class=\"step-in\"><span class=\"step-mark\" aria-hidden=\"true\">3</span>", flow);
        Assert.DoesNotContain("/back/mid", flow);                                  // only done steps lead back
        Assert.DoesNotContain("/back/c", flow);
        // a done step without an address is not a link; an unknown current step is the first
        Assert.DoesNotContain("<a ", R(new FlowSteps("t.label", "b", new FlowStep("a", "t.a"), new FlowStep("b", "t.b"))));
        Assert.Contains("flow-step now", R(new FlowSteps("t.label", "nope", new FlowStep("a", "t.a"), new FlowStep("b", "t.b"))).Split("flow-step next")[0]);
    }

    // ---- toolbar ----

    [Fact]
    public void A_toolbar_is_a_form_that_only_asks_and_keeps_the_rest_of_the_address()
    {
        var html = R(new Toolbar("t.label", "/items")
        {
            SearchPlaceholderKey = "t.b",
            SearchValue = "pa\"sta <1>",
            Keep = [("sort", "new"), ("a&b", "c<d")],
            Filters = [new ToolbarFilter("/items/filter", "t.a", Ic.Sliders, Count: 2), new ToolbarFilter("/items/other", "t.b")],
            Chips = [new ToolbarChip("Paid & <due>", "/items?x=1")],
        }, token: "tok-1");
        Assert.StartsWith("<form class=\"list-bar\" method=\"get\" action=\"/items\" role=\"search\" aria-label=\"Label\">", html);
        Assert.DoesNotContain("tok-1", html);                                      // a form that only asks carries no token
        Assert.Contains("<input type=\"hidden\" name=\"sort\" value=\"new\">", html);
        Assert.Contains("name=\"a&amp;b\" value=\"c&lt;d\"", html);
        Assert.Contains("<input class=\"input\" type=\"search\" name=\"q\" value=\"pa&quot;sta &lt;1&gt;\" placeholder=\"Beta\" aria-label=\"Beta\" enterkeyhint=\"search\" autocomplete=\"off\">", html);
        Assert.Contains("<a class=\"btn\" href=\"/items/filter\"><svg", html);
        Assert.Contains("<span class=\"list-bar-count\">2</span>", html);
        Assert.Single(Regex.Matches(html, "list-bar-count"));               // no count for none
        Assert.Contains("<div class=\"list-bar-chips\" role=\"list\" aria-label=\"Active filters\">", html);
        Assert.Contains("<span class=\"chip on list-bar-chip\" role=\"listitem\"><span>Paid &amp; &lt;due&gt;</span><a class=\"chip-x\" href=\"/items?x=1\">", html);
        Assert.Contains("<span class=\"sr-only\">Remove the filter Paid &amp; &lt;due&gt;</span>", html);
        Assert.EndsWith("</form>", html);
        NoScriptHooks(html);
        // no filters, no chips, no search: the row alone; the search field names itself "Search" without a placeholder
        var bare = R(new Toolbar("t.label", "/items") { Search = false });
        Assert.DoesNotContain("list-bar-chips", bare);
        Assert.DoesNotContain("type=\"search\"", bare);
        Assert.Contains("<span class=\"grow\"></span>", bare);
        Assert.Contains("aria-label=\"Search\"", R(new Toolbar("t.label", "/items")));
        Assert.DoesNotContain("placeholder", R(new Toolbar("t.label", "/items")));
        // a menu of its own sits in the row
        Assert.Contains("<b-menu><details class=\"menu-wrap\">", R(new Toolbar("t.label", "/items") { Menu = new Menu("t.label", MenuItem.Link("t.a", "/x")) }));
    }

    // ---- menu, split button, tick button ----

    [Fact]
    public void A_menu_is_a_details_with_links_posting_buttons_lines_and_headings()
    {
        var html = R(new Menu("t.label",
            MenuItem.Heading("t.a"),
            MenuItem.Link("t.b", "/rename", Ic.Edit, current: true),
            MenuItem.Link(null, "/own", text: "Own <text>"),
            MenuItem.Separator(),
            MenuItem.Post("t.b", "/delete", Ic.Trash, danger: true, ("id", "7&8"))), token: "tok-9");
        Assert.StartsWith("<b-menu><details class=\"menu-wrap\"><summary class=\"btn ghost icon-only\" aria-label=\"Label\" title=\"Label\"><svg", html);
        Assert.Contains("<div class=\"menu\"><div class=\"menu-label\">Alpha &lt;&amp;&gt;</div>", html);
        Assert.Contains("<a class=\"menu-item\" href=\"/rename\" aria-current=\"true\"><svg", html);
        Assert.Contains("icons.svg#check", html);                                  // the mark of the current choice
        Assert.Contains("<span class=\"grow\">Own &lt;text&gt;</span>", html);
        Assert.Contains("<div class=\"menu-sep\" role=\"separator\"></div>", html);
        Assert.Contains("<form method=\"post\" action=\"/delete\"><input type=\"hidden\" name=\"_token\" value=\"tok-9\"><input type=\"hidden\" name=\"id\" value=\"7&amp;8\"><button class=\"menu-item danger\" type=\"submit\">", html);
        Assert.EndsWith("</div></details></b-menu>", html);
        Assert.DoesNotContain("role=\"menu\"", html);                              // no menu role without the arrow keys it promises
        NoScriptHooks(html);
        Assert.Contains("menu-wrap start", R(new Menu("t.label", MenuItem.Link("t.a", "/x")) { AlignStart = true }));
        Assert.Throws<ArgumentException>(() => R(new Menu("t.label", MenuItem.Link("t.a", "javascript:alert(1)"))));
    }

    [Fact]
    public void A_split_button_has_its_main_action_and_the_alternatives_in_a_details()
    {
        var html = R(new SplitButton(
            new SplitChoice("t.a", Name: "do", Value: "apply", IconName: Ic.Check),
            new SplitChoice("t.b", Name: "do", Value: "save"),
            new SplitChoice("t.label", Href: "/discard", Danger: true)) { FormId = "f1" });
        Assert.StartsWith("<b-menu><div class=\"btn-split\"><button class=\"btn go split-main\" type=\"submit\" form=\"f1\" name=\"do\" value=\"apply\"><svg", html);
        Assert.Contains("<details class=\"split-wrap\"><summary class=\"btn go split-more\" aria-label=\"More choices\" title=\"More choices\"><svg", html);
        Assert.Contains("<div class=\"split-pop\" role=\"group\" aria-label=\"More choices\">", html);
        Assert.Contains("<button class=\"btn go\" type=\"submit\" form=\"f1\" name=\"do\" value=\"save\"><span>Beta</span></button>", html);
        Assert.Contains("<a class=\"btn dgo\" href=\"/discard\"><span>Label</span></a>", html);
        Assert.DoesNotContain("below", html);
        Assert.Contains("btn-split below", R(new SplitButton(new SplitChoice("t.a"), new SplitChoice("t.b")) { Below = true }));
        // a link as the main action
        Assert.Contains("<div class=\"btn-split\"><a class=\"btn go split-main\" href=\"/go\">", R(new SplitButton(new SplitChoice("t.a", Href: "/go"), new SplitChoice("t.b"))));
        NoScriptHooks(html);
    }

    [Fact]
    public void A_tick_button_is_a_small_post_form_that_asks_for_the_opposite_state()
    {
        var open = R(new TickButton("/items/5/done", done: false, "t.a") { Fields = [("back", "/list?x=1&y=2")] }, token: "tok-2");
        Assert.StartsWith("<form method=\"post\" action=\"/items/5/done\"><input type=\"hidden\" name=\"_token\" value=\"tok-2\">", open);
        Assert.Contains("<input type=\"hidden\" name=\"back\" value=\"/list?x=1&amp;y=2\">", open);
        Assert.Contains("<input type=\"hidden\" name=\"done\" value=\"true\">", open);
        Assert.Contains("<button class=\"tick-button\" type=\"submit\" aria-label=\"Alpha &lt;&amp;&gt;\" title=\"Alpha &lt;&amp;&gt;\" aria-pressed=\"false\"><svg", open);
        var done = R(new TickButton("/items/5/done", done: true, "t.a"), token: "tok-2");
        Assert.Contains("name=\"done\" value=\"false\"", done);
        Assert.Contains("<button class=\"tick-button done\"", done);
        Assert.Contains("aria-pressed=\"true\"", done);
        // for a row of a list: the address is made of a start, the id and an end
        var id = Guid.Parse("0194f0a0-0000-7000-8000-000000000001");
        var row = HtmlWriterTests.Render((ref Html h) => TickButton.Write(ref h, "/items/", id, "/done", done: false, "t.a"), HtmlWriterTests.Texts(Words));
        Assert.Contains("action=\"/items/0194f0a0-0000-7000-8000-000000000001/done\"", row);
        // what the page that answers reads
        Assert.True(TickButton.Wanted(Posted("done", "true")));
        Assert.False(TickButton.Wanted(Posted("done", "false")));
        Assert.False(TickButton.Wanted(Posted("done", "TRUE ")));
        Assert.False(TickButton.Wanted(FormData.Empty));
        NoScriptHooks(open + done);
    }

    private static FormData Posted(string name, string value) =>
        new(new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { [name] = value }));

    // ---- choice tiles, flash ----

    [Fact]
    public void Choice_tiles_are_radio_buttons_in_a_group_and_the_entered_value_wins_after_a_failed_post()
    {
        Tile[] tiles = [new("a", "t.a", "t.b"), new("b", "t.b")];
        var html = R(new ChoiceTiles("mode", "t.label", FormState.Empty, tiles, start: "b"));
        Assert.Contains("<div class=\"choices\" role=\"radiogroup\" aria-label=\"Label\">", html);
        Assert.Contains("<label class=\"choice\"><input type=\"radio\" name=\"mode\" value=\"a\"><span class=\"choice-title\">Alpha &lt;&amp;&gt;</span><span class=\"choice-line\">Beta</span></label>", html);
        Assert.Contains("<input type=\"radio\" name=\"mode\" value=\"b\" checked>", html);            // the start
        Assert.Single(Regex.Matches(html, " checked"));
        var failed = R(new ChoiceTiles("mode", "t.label", FormState.Failed(new Dictionary<string, string> { ["mode"] = "a" }, new Dictionary<string, string>()), tiles, start: "b"));
        Assert.Contains("value=\"a\" checked", failed);
        Assert.DoesNotContain("value=\"b\" checked", failed);
        Assert.Throws<ArgumentException>(() => R(new ChoiceTiles("m", "t.label", FormState.Empty, [new Tile("a", "t.a")])));
        Assert.Throws<ArgumentException>(() => R(new ChoiceTiles("m", "t.label", FormState.Empty, [new("a", "t.a"), new("b", "t.a"), new("c", "t.a"), new("d", "t.a"), new("e", "t.a")])));
    }

    [Fact]
    public void A_flash_wraps_its_content_in_the_class_that_glows()
    {
        Assert.Equal("<div class=\"flash\"><p>Hello &lt;you&gt;</p></div>", R(new Flash(new El(Tag.P, new Text("Hello <you>")))));
        Assert.Equal("<div class=\"flash\"></div>", R(new Flash()));
    }

    // ---- the files beside the parts ----

    [Fact]
    public void The_files_of_the_ring_and_the_meter_have_a_class_for_every_whole_percent_and_the_parts_name_their_files()
    {
        var ring = Repo.KitCss();
        var meter = Repo.Read("src", "Base.Ui", "Components", "Meter", "Meter.css");
        for (var i = 0; i <= 100; i++)
        {
            Assert.Contains($".dial-p-{i} {{ --ring-p: {i}; }}", ring);
            Assert.Contains($".meter-w-{i} {{ width: {i}%; }}", meter);
        }
        var uses = new PageUses();
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), uses: uses);
        new Ring(1, 2).Write(ref h);
        new Meter(1, 2).Write(ref h);
        new Menu("t.label", MenuItem.Link("t.a", "/x")).Write(ref h);
        new FoldCard("t.a").Write(ref h);
        Assert.Equal(["c/Meter.css", "c/Menu.js"], uses.Files);       // the meter names its bar; the ring is the kit's
    }
}
