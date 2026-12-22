using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Base.Ui;
using Base.Web.Catalogue;

namespace Base.Tests;

/// <summary>
/// Step 7b of 1.0: the chart, the live feed, the day list, the category picker, the side panel and the file drop as server components. Markup (the first state works without script), encoding, the pure logic of the
/// chart, the classes the stylesheets must hold, and the proof that the day list streams its rows. What only a browser shows (the tip, loading in place, choosing, dropping files) is walked by tools/walkthrough.cs.
/// </summary>
public class Parts7bTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);

    private static string Render(IComponent c, string language = "en", string? token = "test-token", PageUses? uses = null, FormatContext? format = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real[language], token, null, uses, format);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void NoInlineStyleOrHandler(string html)
    {
        Assert.DoesNotMatch(@"<[^>]+\sstyle\s*=", html);
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
    }

    // ---- chart: the pure logic ----

    [Fact]
    public void The_scale_has_four_round_steps_whole_for_counts_and_four_for_nothing()
    {
        Assert.Equal(4, ChartMath.NiceMax(0, false));
        Assert.Equal(4, ChartMath.NiceMax(-5, true));
        Assert.Equal(100, ChartMath.NiceMax(100, false));
        Assert.Equal(1000, ChartMath.NiceMax(1000, false));
        Assert.Equal(8, ChartMath.NiceMax(7, true));
        Assert.Equal(8, ChartMath.NiceMax(6, true));                        // 1.5 is no whole step, 2 is
        Assert.Equal(3.2, ChartMath.NiceMax(3, false), 6);                  // a decimal scale for decimal data ...
        Assert.Equal(4, ChartMath.NiceMax(3, true));                        // ... and whole guide numbers for counts
        Assert.Equal(40, ChartMath.NiceMax(33.1, false));
        foreach (var v in new[] { 1.0, 2, 9, 13, 99, 101, 1234, 56789, 0.37 })
            Assert.True(ChartMath.NiceMax(v, false) >= v, $"the scale of {v} holds it");
    }

    [Fact]
    public void The_curve_goes_through_every_point_and_never_swings_past_a_flat_stretch()
    {
        Assert.Empty(ChartMath.Curve([]));
        Assert.Empty(ChartMath.Curve([(0, 0)]));
        var line = ChartMath.Curve([(0, 0), (100, 30)]);
        Assert.Single(line);
        Assert.Equal([100, 30], line[0][4..]);
        // a rise and then a plateau: the curve must not overshoot the plateau (monotone, so a layer never swings below the one under it)
        var pts = new (double X, double Y)[] { (0, 0), (50, 10), (100, 10), (150, 10) };
        var segments = ChartMath.Curve(pts);
        Assert.Equal(3, segments.Length);
        for (var i = 0; i < segments.Length; i++)
        {
            Assert.Equal(pts[i + 1].X, segments[i][4]);
            Assert.Equal(pts[i + 1].Y, segments[i][5]);
            foreach (var y in new[] { segments[i][1], segments[i][3] }) Assert.InRange(y, 0, 10 + 1e-9);
        }
        Assert.Equal(10, segments[1][1]);                                      // the plateau stays flat: both of its control points lie on it
        Assert.Equal(10, segments[1][3]);
    }

    [Fact]
    public void A_layer_path_is_closed_and_numbers_are_short()
    {
        var top = new (double X, double Y)[] { (0, 40), (50, 20.123456), (100, 30) };
        var bottom = new (double X, double Y)[] { (0, 100), (50, 100), (100, 100) };
        var path = ChartMath.LayerPath(top, bottom);
        Assert.StartsWith("M0 40C", path);
        Assert.EndsWith("Z", path);
        Assert.Contains("L100 100C", path);
        Assert.DoesNotMatch(@"\d\.\d{3,}", path);                            // two decimals at most
        Assert.DoesNotContain("E", path);
        Assert.Equal("0", ChartMath.Num(-0.001));
        Assert.Equal("12.35", ChartMath.Num(12.345678));
    }

    [Fact]
    public void Values_are_written_whole_or_with_two_decimals_in_the_languages_own_way()
    {
        Assert.Equal("1,234", ChartMath.Format(1234, "en"));
        Assert.Equal("1.234", ChartMath.Format(1234, "de"));
        Assert.Equal("2.5", ChartMath.Format(2.5, "en"));
        Assert.Equal("2,5", ChartMath.Format(2.5, "de"));
        Assert.Equal("0.33", ChartMath.Format(1.0 / 3, "en"));
    }

    // ---- chart: the markup ----

    private static Chart Sample(int points = 6, int height = Chart.DefaultHeight)
    {
        var data = new ChartPoint[points];
        for (var i = 0; i < points; i++) data[i] = new ChartPoint("M" + (i + 1), [10 + i, 4, 2 * (i % 3)], i == 0 ? "First <month>" : null);
        return new Chart("c1", [new("Rent <&>"), new("Food", 7), new("Fun")], data) { TitleKey = "chart.total", Height = height };
    }

    [Fact]
    public void The_title_of_a_chart_point_may_be_a_text_key_with_values_that_are_encoded_in_the_attribute_and_in_the_language_of_the_request()
    {
        var evil = "<script>x</script>\"";
        ChartPoint[] points = [new("a", [1]) { TitleKey = "chart.summary", TitleValues = [("n", evil), ("from", "00:00"), ("to", "01:00")], Title = "plain" }, new("b", [2], "Plain <b>")];
        var html = Render(new Chart("c9", [new("S")], points));
        Assert.Contains("data-title=\"1 values from 00:00 to 01:00.\"".Replace("1 values", "&lt;script&gt;x&lt;/script&gt;&quot; values"), html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("plain\"", html);      // the key wins over the plain title
        Assert.Contains("data-title=\"Plain &lt;b&gt;\"", html);
        Assert.Contains("data-title=\"Gesamt\"", Render(new Chart("c10", [new("S")], [new ChartPoint("a", [1]) { TitleKey = "chart.total" }]), "de"));
    }

    [Fact]
    public void A_chart_is_drawn_without_script_with_a_layer_per_series_three_guides_and_a_table_for_the_screen_reader()
    {
        var uses = new PageUses();
        var html = Render(Sample(), uses: uses);
        Assert.StartsWith("<figure class=\"panel chart\" id=\"c1\">", html);
        Assert.Equal(["c/Chart.js"], uses.Files);
        Assert.Equal(3, Regex.Matches(html, "<path class=\"ch-layer ch-s").Count);
        Assert.Contains("class=\"ch-layer ch-s0\"", html);
        Assert.Contains("class=\"ch-layer ch-s7\"", html);                   // a colour given to the series is kept
        Assert.Contains("class=\"ch-layer ch-s2\"", html);                   // else the index
        Assert.Equal(3, Regex.Matches(html, "<path class=\"ch-guide\"").Count);
        Assert.Contains("viewbox=\"0 0 100 100\" preserveaspectratio=\"none\"", html);
        // the numbers at the guides: four round steps of the highest sum (15 + 4 + 4 -> 25 is not a step of 6.25; the scale is 4 x 7 = 28? whole data: steps 1..): they are whole numbers
        Assert.Matches(@"<span class=""ch-y-25"">\d+</span><span class=""ch-y-50"">\d+</span><span class=""ch-y-75"">\d+</span>", html);
        // a sentence for the screen reader and the table the script reads
        Assert.Matches(@"<p class=""sr-only"" id=""c1-summary"">6 values from M1 to M6\. Rent &lt;&amp;&gt;: ", html);
        Assert.Equal(6, Regex.Matches(html, "<tr><th scope=\"row\"").Count);
        Assert.Contains("data-title=\"First &lt;month&gt;\"", html);
        Assert.Contains("<th scope=\"col\" data-total>", html);
        // the legend is plain text without script (the script makes buttons of the keys)
        Assert.Contains("<span class=\"ch-key\" data-k=\"0\"><i class=\"ch-swatch ch-s0\"></i>Rent &lt;&amp;&gt;</span>", html);
        Assert.DoesNotContain("<button", html);
        Assert.DoesNotContain("<b>", html);
        NoInlineStyleOrHandler(html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_charts_axis_has_up_to_five_evenly_spaced_labels_and_every_second_one_leaves_a_phone()
    {
        var html = Render(Sample(12));
        var axis = Regex.Match(html, "<div class=\"ch-axis\".*?</div>").Value;
        Assert.Equal(4, Regex.Matches(axis, "<span").Count);
        Assert.Contains("class=\"ch-x-0 first\">M1<", axis);
        Assert.Equal(2, Regex.Matches(axis, "ch-opt").Count);               // a phone keeps M1 and M7
        Assert.Equal(["M1", "M4", "M7", "M10"], Regex.Matches(axis, @">(M\d+)<").Select(m => m.Groups[1].Value).ToArray());
        // a short chart shows all its labels and drops none
        var few = Regex.Match(Render(Sample(3)), "<div class=\"ch-axis\".*?</div>").Value;
        Assert.Equal(3, Regex.Matches(few, "<span").Count);
        Assert.DoesNotContain("ch-opt", few);
        // one place stands in the middle
        Assert.Contains("class=\"ch-x-50\">M1<", Regex.Match(Render(Sample(1)), "<div class=\"ch-axis\".*?</div>").Value);
    }

    [Fact]
    public void The_bars_of_a_point_share_a_slot_side_by_side_and_a_bar_is_as_long_as_its_share_of_the_top()
    {
        // two points, two series: each slot is 50 wide, the pair takes 72 % (36) of it, centred (7 of room each side), side by side
        var (a0, s) = ChartMath.BarSlot(0, 2, 0, 2);
        var (a1, _) = ChartMath.BarSlot(0, 2, 1, 2);
        Assert.Equal(7, a0, 6);
        Assert.Equal(18, s, 6);
        Assert.Equal(a0 + s, a1, 6);
        Assert.Equal(57, ChartMath.BarSlot(1, 2, 0, 2).Start, 6);          // the second slot starts at 50, with the same 7 of room
        Assert.Equal(72, ChartMath.BarSlot(0, 1, 0, 1).Size, 6);            // one bar alone takes the whole group
        Assert.Equal(50, ChartMath.BarLength(40, 80));
        Assert.Equal(0, ChartMath.BarLength(-3, 80));
        Assert.Equal(100, ChartMath.BarLength(200, 80));                    // above the top it is cut
    }

    [Theory]
    [InlineData(ChartKind.Bars, "ch-bars", false)]
    [InlineData(ChartKind.BarsHorizontal, "ch-bars-h", true)]
    public void A_bar_chart_writes_one_rect_per_value_scaled_by_the_highest_single_value_and_works_without_script(ChartKind kind, string cls, bool horizontal)
    {
        var html = Render(new Chart("cb", [new("A", 1), new("B")], [new ChartPoint("x", [30, 40]), new ChartPoint("y", [0, 80])]) { Kind = kind });
        Assert.Contains(cls, html);
        Assert.Equal(3, Regex.Matches(html, "<rect ").Count);               // the zero has no bar
        Assert.DoesNotContain("<path class=\"ch-layer", html);              // no area layer
        Assert.DoesNotContain("data-total", html);                          // a sum of bars means nothing
        Assert.Contains(horizontal ? "width=\"80\"" : "height=\"80\"", html);   // 80 is the highest value, the scale tops at 100 (8 % room above it): the longest bar stays clear of the edge
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", html);
    }

    [Fact]
    public void A_chart_without_data_says_so_and_wrong_data_stops_at_the_writer()
    {
        var empty = Render(new Chart("c2", [new("A")], []) { TitleKey = "chart.total" });
        Assert.Contains("<div class=\"ch-empty\"><div class=\"empty compact\">", empty);
        Assert.Contains("<p class=\"empty-title\">No data for this period.</p>", empty);
        Assert.DoesNotContain("ch-layer", empty);
        Assert.DoesNotContain("<table", empty);
        Assert.Throws<ArgumentException>(() => Render(new Chart("c3", [new("A"), new("B")], [new ChartPoint("x", [1])])));
        Assert.Throws<ArgumentException>(() => Render(new Chart("c4", [], [])));
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(Sample(3, 155)));
        Assert.True(Chart.IsHeight(100) && Chart.IsHeight(400) && !Chart.IsHeight(95) && !Chart.IsHeight(410));
        // a height other than the default is a class
        Assert.Contains("class=\"ch-plot ch-h-240\"", Render(Sample(3, 240)));
        Assert.DoesNotContain("ch-h-", Render(Sample(3)));
    }

    [Fact]
    public void A_chart_writes_its_numbers_by_the_format_it_is_given_and_by_the_language_otherwise()
    {
        var points = new[] { new ChartPoint("a", [1500.5]), new ChartPoint("b", [2500.25]) };
        var german = Render(new Chart("c5", [new("S")], points), "de");
        Assert.Contains(">1.500,5<", german);
        var custom = Render(new Chart("c6", [new("S")], [new ChartPoint("a", [1500]), new ChartPoint("b", [2500])]) { Format = static v => v.ToString("0") + " EUR" });
        Assert.Contains(">1500 EUR<", custom);
        Assert.Contains("EUR</span>", custom);                                   // the guide numbers use it too
    }

    [Fact]
    public void The_stylesheet_of_the_chart_holds_every_class_its_markup_can_use()
    {
        var css = Repo.KitCss();
        for (var i = 0; i < 10; i++) Assert.Contains($".ch-s{i} {{", css);
        for (var p = 0; p <= 100; p++) Assert.Contains($".ch-x-{p} {{ left: {p}%; }}", css);
        for (var w = 2; w <= 12; w++) Assert.Contains($".ch-yw-{w} {{", css);
        for (var px = Chart.MinHeight; px <= Chart.MaxHeight; px += Chart.HeightStep) Assert.Contains($".ch-h-{px} {{ --ch-h: {px}px; }}", css);
        foreach (var g in new[] { 25, 50, 75 }) Assert.Contains($".ch-y-{g} {{", css);
        // the x classes the writer makes are all in range
        foreach (var n in new[] { 1, 2, 3, 5, 7, 31, 365 })
            foreach (Match m in Regex.Matches(Render(Sample(n)), @"ch-x-(\d+)")) Assert.InRange(int.Parse(m.Groups[1].Value), 0, 100);
        // and the yw class is within its range for a wide number too
        Assert.Matches(@"ch-yw-(1[0-2]|[2-9])""", Render(new Chart("c7", [new("S")], [new ChartPoint("a", [123456789012.0])])));
    }

    // ---- live feed ----

    private static readonly FeedItem[] Items =
    [
        new("Backup <done>", FeedTone.Ok, "12 files & more", new DateTimeOffset(2026, 12, 4, 10, 42, 9, TimeSpan.Zero), "192.0.2.1"),
        new("Disk almost full", FeedTone.Warn),
        new("Failed", FeedTone.Danger, At: new DateTimeOffset(2026, 12, 4, 9, 58, 0, TimeSpan.Zero)),
    ];

    [Fact]
    public void A_feed_without_a_stream_is_a_plain_list_with_no_script_and_no_live_dot()
    {
        var uses = new PageUses();
        var html = Render(new LiveFeed("feed.empty", Items) { TitleKey = "chart.total" }, uses: uses);
        Assert.StartsWith("<section class=\"panel feed static\" aria-label=\"Nothing has happened yet.\">", html);
        Assert.Empty(uses.Files);
        Assert.DoesNotContain("live-dot", html);
        Assert.DoesNotContain("<button", html);
        Assert.DoesNotContain("<b-feed", html);
        Assert.Equal(3, Regex.Matches(html, "<li class=\"feed-row\">").Count);
        Assert.Contains("<span class=\"feed-dot ok\"><span class=\"sr-only\">OK</span></span>", html);     // colour is never the only signal
        Assert.Contains("<span class=\"feed-dot danger\"><span class=\"sr-only\">Problem</span></span>", html);
        Assert.Contains("<div class=\"feed-title-line\">Backup &lt;done&gt;</div>", html);
        Assert.Contains("<div class=\"feed-sub\">12 files &amp; more</div>", html);
        Assert.Contains("<span class=\"feed-meta\">192.0.2.1</span>", html);
        Assert.Contains("<span class=\"feed-time\"><time datetime=\"2026-12-04T10:42:09Z\">10:42:09</time></span>", html);     // the moment is ISO, the text is the clock in the page's zone
        Assert.Contains("<div class=\"feed-empty\" hidden>", html);                                           // rows exist: the empty line is hidden
        NoInlineStyleOrHandler(html);
    }

    [Fact]
    public void A_feed_row_may_link_its_title_and_carry_a_mark_and_a_series_may_have_a_tone()
    {
        var html = Render(new LiveFeed("feed.empty", [new FeedItem("Host <a>", Href: "/hosts/1?x=1&y=2", MarkKey: "feed.empty")]));
        Assert.Contains("<div class=\"feed-title-line\"><a href=\"/hosts/1?x=1&amp;y=2\">Host &lt;a&gt;</a> <span class=\"badge no\">Nothing has happened yet.</span></div>", html);
        Assert.Throws<ArgumentException>(() => Render(new LiveFeed("feed.empty", [new FeedItem("x", Href: "javascript:alert(1)")])));
        ChartPoint[] points = [new("a", [1, 2]), new("b", [2, 3])];
        var chart = Render(new Chart("c1", [new ChartSeries("Ok", Tone: "ok"), new ChartSeries("Bad", Tone: "danger")], points));
        Assert.Contains("ch-layer ch-sok", chart);
        Assert.Contains("ch-layer ch-sdanger", chart);
        Assert.Contains("data-s=\"danger\"", chart);
        Assert.Throws<ArgumentException>(() => Render(new Chart("c2", [new ChartSeries("x", Tone: "x\" onclick=\"y")], points)));
    }

    [Fact]
    public void A_legend_key_is_plain_text_with_the_number_of_its_layer_and_a_series_may_be_neutral()
    {
        ChartPoint[] points = [new("a", [1, 2, 3]), new("b", [2, 3, 4])];
        var html = Render(new Chart("c11", [new("Good", Tone: "ok"), new("Other", Tone: "neutral"), new("Free")], points));
        // without script the legend is plain text: spans, no button, no state; the script finds its layer by the number
        Assert.Contains("<span class=\"ch-key\" data-k=\"1\"><i class=\"ch-swatch ch-sneutral\"></i>Other</span>", html);
        Assert.DoesNotContain("<button", html);
        Assert.DoesNotContain("aria-pressed", html);
        Assert.Contains("class=\"ch-layer ch-sneutral\" data-k=\"1\"", html);
        Assert.Contains("data-s=\"neutral\"", html);                              // the table has every series, so a hidden layer loses nothing for a screen reader
        Assert.Equal(3, Regex.Matches(html, "<th scope=\"col\" data-s=").Count);
        Assert.Throws<ArgumentException>(() => Render(new Chart("c12", [new("x", Tone: "grey")], points)));
    }

    [Fact]
    public void A_feed_with_a_stream_is_a_custom_element_around_the_same_list_with_its_words_and_limits()
    {
        var uses = new PageUses();
        var html = Render(new LiveFeed("feed.empty", Items) { TitleKey = "chart.total", Stream = "/events?x=1&y=2", Max = 25 }, uses: uses);
        Assert.Equal(["c/LiveFeed.js"], uses.Files);
        Assert.StartsWith("<b-feed class=\"panel feed\" role=\"region\" aria-label=\"Nothing has happened yet.\" data-stream=\"/events?x=1&amp;y=2\" data-max=\"25\" data-waiting=\"{n} new\" data-pause=\"Pause\" data-resume=\"Resume\"", html);
        Assert.Contains("<span class=\"live-dot\" aria-hidden=\"true\"></span>", html);
        Assert.Contains("class=\"btn sm quiet feed-toggle\" type=\"button\" aria-pressed=\"false\"", html);
        Assert.Equal(3, Regex.Matches(html, "<li class=\"feed-row\">").Count);
        Assert.Throws<ArgumentException>(() => Render(new LiveFeed("feed.empty", Items) { Stream = "javascript:alert(1)" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(new LiveFeed("feed.empty", Items) { Stream = "/e", Max = 0 }));
        // no rows: the empty line shows
        var empty = Render(new LiveFeed("feed.empty", []) { Stream = "/events" });
        Assert.Contains("<div class=\"feed-empty\"><div class=\"empty compact\">", empty);
        Assert.Contains("<p class=\"empty-title\">Nothing has happened yet.</p>", empty);          // the one EmptyState, in its compact size (decision 810)
    }

    [Fact]
    public void A_feed_with_a_stream_tells_the_script_the_zone_and_a_time_is_written_by_the_writer()
    {
        var html = Render(new LiveFeed("feed.empty", Items) { Stream = "/events" }, format: new FormatContext(TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"), new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)));
        Assert.Contains("data-zone=\"Europe/Berlin\"", html);
        Assert.Contains("<time datetime=\"2026-12-04T10:42:09Z\">11:42:09</time>", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_feed_row_takes_words_for_its_title_and_its_second_line_joined_with_a_separator_of_its_own()
    {
        var row = LiveFeed.Row(Real["en"], new FeedItem(Words.Join("; ", Words.Key("feed.empty"), Words.Data("<b>x</b>")), Sub: Words.Join(" / ", Words.Key("chart.total"), Words.Data("a\"b"), Words.Key("feed.tone.ok"))));
        Assert.Contains("<div class=\"feed-title-line\">Nothing has happened yet.; &lt;b&gt;x&lt;/b&gt;</div>", row);
        Assert.DoesNotContain("<b>", row);
        Assert.Contains("Total / a&quot;b / OK</div>", row);
        Assert.Contains("<div class=\"feed-sub\">", row);
        // no separator given: the one of every list of words
        Assert.Contains("<div class=\"feed-title-line\">Nothing has happened yet. · x</div>", LiveFeed.Row(Real["en"], new FeedItem(Words.Join(Words.Separator, Words.Key("feed.empty"), Words.Data("x")))));
    }

    [Fact]
    public void A_null_text_for_the_second_line_writes_no_line_whatever_the_title_is()
    {
        string? none = null;
        Assert.DoesNotContain("feed-sub", LiveFeed.Row(Real["en"], new FeedItem("x", Sub: none)));
        Assert.DoesNotContain("feed-sub", LiveFeed.Row(Real["en"], new FeedItem(Words.Key("feed.empty"))));
        Assert.DoesNotContain("feed-sub", LiveFeed.Row(Real["en"], new FeedItem("x")));
        Assert.Contains("<div class=\"feed-sub\">y</div>", LiveFeed.Row(Real["en"], new FeedItem("x", Sub: "y")));
        Assert.Contains("<div class=\"feed-sub\">Nothing has happened yet.</div>", LiveFeed.Row(Real["en"], new FeedItem(Words.Data("x"), Sub: Words.Key("feed.empty"))));
    }

    [Fact]
    public void One_row_for_a_stream_is_one_line_of_the_same_markup_with_everything_encoded()
    {
        var row = LiveFeed.Row(Real["en"], new FeedItem("<img src=x onerror=alert(1)>", FeedTone.Muted, Sub: "a\"b"));
        Assert.StartsWith("<li class=\"feed-row\">", row);
        Assert.EndsWith("</li>", row);
        Assert.DoesNotContain("\n", row);                                          // an event's data line holds it whole
        Assert.DoesNotContain("<img", row);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", row);
        Assert.Contains("a&quot;b", row);
    }

    // ---- day list ----

    private sealed record Spend(int Id, DateOnly Day, string Name, decimal Amount);

    private static readonly DateOnly Today = new(2026, 11, 30);

    private static Spend[] Rows() =>
    [
        new(1, Today.AddDays(1), "Tomorrow <b>", 5), new(2, Today, "Coffee", -3.5m), new(3, Today, "Book & more", -12), new(4, Today.AddDays(-1), "Train", -20),
        new(5, new DateOnly(2026, 11, 23), "Rent", -800), new(6, new DateOnly(2025, 1, 5), "Old", -1),
    ];

    private static DayList<Spend> Days(IReadOnlyList<Spend> rows) => new(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
    {
        Amount = static (ref Html h, Spend r) => h.Number((int)r.Amount),
        Today = Today,
        DayValue = static (ref Html h, IReadOnlyList<Spend> all, int from, int count) => { var sum = 0m; for (var i = from; i < from + count; i++) sum += all[i].Amount; h.Number((int)sum); },
    };

    [Fact]
    public void Rows_are_grouped_by_day_with_the_words_of_the_day_and_a_value_over_the_rows_of_that_day()
    {
        var uses = new PageUses();
        var html = Render(Days(Rows()), uses: uses);
        Assert.StartsWith("<section class=\"day-list marks-round\" aria-label=\"Total\"><div class=\"day-days\">", html);
        Assert.Equal([], uses.Files);                               // no selection and no way on in place: no script
        Assert.Equal(5, Regex.Matches(html, "<section class=\"day( future)?\" data-day").Count);
        Assert.Contains("<section class=\"day future\" data-day=\"2026-12-01\"", html);
        Assert.Contains("<span class=\"day-label\">Tomorrow</span><span class=\"day-value\">5</span>", html);
        Assert.Contains("<span class=\"day-label today\">Today</span><span class=\"day-value\">-15</span>", html);   // -3.5 and -12: the sum of that day's two rows, written whole
        Assert.Contains("<span class=\"day-label\">Yesterday</span>", html);
        Assert.Contains("<span class=\"day-label\">Mon 23 Nov</span>", html);
        Assert.Contains("<span class=\"day-label\">Sun 5 Jan 2025</span>", html);                             // the year only when it is not this year
        Assert.Contains("<h3 class=\"day-head\" id=\"day-20261130\">", html);
        Assert.Contains("aria-labelledby=\"day-20261130\"", html);
        Assert.Contains("<span class=\"day-title\">Tomorrow &lt;b&gt;</span>", html);
        Assert.Contains("<span class=\"day-title\">Book &amp; more</span>", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Equal(6, Regex.Matches(html, "<li class=\"day-item\">").Count);
        NoInlineStyleOrHandler(html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_dense_day_list_writes_its_columns_and_a_plain_one_is_unchanged()
    {
        Spend[] rows = [new(1, Today, "Coffee", -3)];
        DayList<Spend> Make(bool dense) => new(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
        {
            Today = Today, Sub = static (ref Html h, Spend r) => h.Text("sub"), Amount = static (ref Html h, Spend r) => h.Text("9"), Dense = dense,
            Columns = [new("chart.total", static (ref Html h, Spend r) => h.Text("cat")), new("chart.total", static (ref Html h, Spend r) => { }, DayColumnWidth.Wide)],
            SubHiddenInColumns = static (ref Html h, Spend r) => h.Text("acct"),
        };
        var plain = Render(Make(false));
        Assert.DoesNotContain("day-col", plain); Assert.DoesNotContain("day-dense", plain); Assert.DoesNotContain("day-sub-low", plain); Assert.DoesNotContain("acct", plain);
        Assert.Contains("<span class=\"day-sub\">sub</span>", plain);
        var dense = Render(Make(true));
        Assert.Contains("day-dense", dense);
        Assert.Contains("<span class=\"day-sub\">sub<span class=\"day-sub-low\">acct</span></span>", dense);
        Assert.Matches("</span><span class=\"day-col dc-m\" title=\"[^\"]*\">cat</span><span class=\"day-col dc-w\" title=\"[^\"]*\"></span><span class=\"day-amount\">9</span>", dense);
        NoInlineStyleOrHandler(dense);
    }

    [Fact]
    public void A_linked_day_row_is_named_by_its_title_alone_and_the_ids_are_unique_per_row()
    {
        Spend[] rows = [new(1, Today, "Coffee", -3), new(2, Today, "Coffee", -4), new(3, Today.AddDays(-1), "Train", -20)];
        var html = Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
        {
            Today = Today, Id = "d1", Link = static (ref Html h, Spend r) => h.Set(Attr.Href, "/spend/" + r.Id),
            Sub = static (ref Html h, Spend r) => h.Text("sub"), Amount = static (ref Html h, Spend r) => h.Text(r.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        });
        var ids = Regex.Matches(html, "<a class=\"day-row\" href=\"/spend/\\d\" aria-labelledby=\"([^\"]+)\">").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(3, ids.Length);
        Assert.Equal(3, ids.Distinct().Count());
        foreach (var id in ids) Assert.Single(Regex.Matches(html, "<span class=\"day-title\" id=\"" + id + "\">"));        // the name is the title, not the mark, the line under it or the amount
        Assert.Contains("<span class=\"day-title\" id=\"" + ids[2] + "\">Train</span>", html);
        // a list without links names nothing
        Assert.DoesNotContain("-r1\"", Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Id = "d1" }));
    }

    [Fact]
    public void Rows_without_a_day_are_one_last_group_that_says_no_date_and_the_select_button_can_be_left_to_the_action_bar()
    {
        Spend[] rows = [new(1, Today, "Coffee", -3), new(2, Today.AddDays(-1), "Train", -20), new(3, default, "Insurance", -40), new(4, default, "Gym", -30)];
        var list = new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
        {
            Today = Today, Undated = static r => r.Day == default,
            DayValue = static (ref Html h, IReadOnlyList<Spend> all, int from, int count) => h.Number(count),
        };
        var html = Render(list);
        Assert.Equal(3, Regex.Matches(html, "<section class=\"day( undated)?\" data-day").Count);
        var undated = html.IndexOf("<section class=\"day undated\" data-day=\"none\"", StringComparison.Ordinal);
        Assert.True(undated > html.IndexOf("Yesterday", StringComparison.Ordinal), "the group without a day stands after the oldest day");
        Assert.Contains("<h3 class=\"day-head\" id=\"day-none\"><span class=\"day-label\">No date</span><span class=\"day-value\">2</span></h3>", html);   // both rows in one group, with the value over them
        Assert.DoesNotContain("0001", html);
        Assert.Contains("<span class=\"day-label\">Ohne Datum</span>", Render(list, "de"));

        // the select button of the list can stay out: the page's action bar holds one that names the list
        var selection = new TableSelection<Spend>("/spend", "pick", static (ref Html h, Spend r) => h.Set(Attr.Value, r.Id.ToString()), new BulkAction("chart.total", "x", Ic.Trash, ButtonKind.QuietDanger));
        var own = Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Selection = selection });
        var inBar = Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Selection = selection, SelectInBar = true, Id = "d1" });
        Assert.Contains("data-select", own);
        Assert.DoesNotContain("data-select>", inBar);
        Assert.DoesNotContain("day-tools", inBar);
        Assert.Contains("id=\"d1\"", inBar);
        Assert.Contains("class=\"t-check\"", inBar);                                // the boxes and the plain form are the same
        var button = Render(new DaySelectButton("d1"));
        Assert.Equal("<button class=\"btn ghost\" type=\"button\" aria-pressed=\"false\" data-select-for=\"d1\">Select</button>", button);
        // a row that cannot be chosen keeps the empty place of the box (so rows keep their line) and has no box and no value of its own
        var firstId = rows[0].Id.ToString();
        var plain = Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Selection = selection, Selectable = r => r.Id != rows[0].Id });
        Assert.Contains("<li class=\"day-item sel\"><span class=\"day-check\"></span>", plain);
        Assert.Equal(Regex.Matches(inBar, "class=\"t-check\"").Count - 1, Regex.Matches(plain, "class=\"t-check\"").Count);
        Assert.DoesNotContain("value=\"" + firstId + "\"", plain);
        Assert.Contains(".day-check:not(:has(.t-check)) { min-width: 26px; }", Repo.KitCss());     // the empty place is as wide as a box
    }

    [Fact]
    public void The_words_of_a_day_follow_the_language()
    {
        var html = Render(Days(Rows()), "de");
        Assert.Contains("<span class=\"day-label today\">Heute</span>", html);
        Assert.Contains("<span class=\"day-label\">Gestern</span>", html);
        Assert.Contains("<span class=\"day-label\">Mo., 23. Nov.</span>", html);
        Assert.Contains("<span class=\"day-label\">So., 5. Jan. 2025</span>", html);
        // every weekday and month has a text in both languages
        foreach (var lang in new[] { "en", "de" })
        {
            for (var i = 0; i < 7; i++) Assert.True(Real[lang].Has("day.wd." + i));
            for (var i = 1; i <= 12; i++) Assert.True(Real[lang].Has("day.mon." + i));
        }
    }

    [Fact]
    public void A_row_can_be_a_link_with_a_mark_a_second_line_and_a_quiet_look()
    {
        var rows = new[] { new Spend(7, Today, "Salary", 1000) };
        var list = new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
        {
            Sub = static (ref Html h, Spend r) => h.Text("Employer"), Lead = static (ref Html h, Spend r) => h.Text("S"), Quiet = static r => r.Amount > 0,
            Link = static (ref Html h, Spend r) => h.Set(Attr.Href, "/spend/" + r.Id), Today = Today,
        };
        var html = Render(list);
        Assert.Contains("<a class=\"day-row day-expected\" href=\"/spend/7\" aria-labelledby=\"day-20261130-r1\"><span class=\"day-lead has-mark\">S</span><span class=\"day-text\"><span class=\"day-title\" id=\"day-20261130-r1\">Salary</span><span class=\"day-sub\">Employer</span></span></a>", html);
        Assert.Contains("<div class=\"day-row\">", Render(Days(rows)));            // without a link a row is a plain block
        Assert.Contains("marks-square", Render(new DayList<Spend>(rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Square = true, Today = Today }));
    }

    [Fact]
    public void Earlier_and_later_are_real_links_and_a_part_makes_the_list_scripted()
    {
        var plain = Render(new DayListFor(Rows(), new DayMore("/spend?before=2026-11-01"), null).Build());
        Assert.Contains("<div class=\"day-more day-earlier\"><a class=\"btn ghost wide\" href=\"/spend?before=2026-11-01\" rel=\"next\">Earlier days</a></div>", plain);
        Assert.StartsWith("<section", plain);
        Assert.DoesNotContain("data-part", plain);

        var uses = new PageUses();
        var scripted = Render(new DayListFor(Rows(), new DayMore("/spend?before=2026-11-01", "/spend/days?before=2026-11-01"), new DayMore("/spend?after=2026-12-01", "/spend/days?after=2026-12-01")).Build(), uses: uses);
        Assert.Equal(["c/DayList.js"], uses.Files);
        Assert.StartsWith("<b-days class=\"day-list marks-round\" aria-label=\"Total\" role=\"region\">", scripted);
        Assert.Contains("href=\"/spend?before=2026-11-01\" rel=\"next\" data-part=\"/spend/days?before=2026-11-01\"", scripted);
        Assert.Contains("href=\"/spend?after=2026-12-01\" rel=\"prev\" data-part=\"/spend/days?after=2026-12-01\"", scripted);
        Assert.True(scripted.IndexOf("day-later", StringComparison.Ordinal) < scripted.IndexOf("day-days", StringComparison.Ordinal));        // later above, earlier below
        Assert.True(scripted.IndexOf("day-earlier", StringComparison.Ordinal) > scripted.IndexOf("day-days", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => Render(new DayListFor(Rows(), new DayMore("javascript:alert(1)"), null).Build()));
        Assert.Throws<ArgumentException>(() => Render(new DayListFor(Rows(), new DayMore("/ok", "javascript:alert(1)"), null).Build()));
    }

    // a tiny builder so the tests above read; the class itself is built by object initializers
    private sealed record DayListFor(Spend[] Rows, DayMore? Earlier, DayMore? Later)
    {
        public DayList<Spend> Build() => new(Rows, static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Earlier = Earlier, Later = Later };
    }

    [Fact]
    public void Choosing_rows_is_the_plain_form_of_the_table_a_check_box_in_every_row_and_the_actions_under_the_list()
    {
        var uses = new PageUses();
        var list = new DayList<Spend>(Rows(), static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name))
        {
            Today = Today,
            Selection = new TableSelection<Spend>("/spend/bulk", "id", static (ref Html h, Spend r) => h.Set(Attr.Value, r.Id.ToString()), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)),
        };
        var html = Render(list, uses: uses);
        Assert.Equal(["c/DayList.js"], uses.Files);
        // the form stands beside the list with the session's token; the boxes and the buttons name it
        Assert.StartsWith("<form id=\"bulk-id\" method=\"post\" action=\"/spend/bulk\"><input type=\"hidden\" name=\"_token\" value=\"test-token\"></form><b-days class=\"day-list marks-round has-select\"", html);
        Assert.Equal(6, Regex.Matches(html, "<input class=\"t-check\" type=\"checkbox\" name=\"id\" value=\"\\d\" form=\"bulk-id\"").Count);
        Assert.Contains("<div class=\"day-tools\"><button class=\"btn sm\" type=\"button\" aria-pressed=\"false\" data-select>Select</button></div>", html);
        Assert.Contains("<div class=\"day-bulk\"><button class=\"btn ghost dgo\" type=\"submit\" form=\"bulk-id\" name=\"do\" value=\"delete\">", html);
        Assert.Contains("data-selected=\"{n} selected\" data-done=\"Done\" data-clear=\"Clear the selection\"", html);
        // a row that is chosen from is not one big link: the box is beside it
        Assert.Contains("<li class=\"day-item sel\"><span class=\"day-check\"><input", html);
        // a fragment (the answer of a part) holds no form and no tools
        var fragment = Render(new DayList<Spend>(Rows(), static r => r.Day, "chart.total", static (ref Html h, Spend r) => h.Text(r.Name)) { Today = Today, Fragment = true, Earlier = new DayMore("/x", "/x") });
        Assert.StartsWith("<div class=\"day-fragment\"><div class=\"day-days\">", fragment);
        Assert.DoesNotContain("day-tools", fragment);
        Assert.DoesNotContain("<form", fragment);
        Assert.Contains("class=\"day-more day-earlier\"", fragment);
    }

    [Fact]
    public void A_day_list_without_rows_is_an_empty_state_and_a_part_that_continues_may_hold_none()
    {
        Assert.Contains("<div class=\"empty compact\">", Render(Days([])));
        Assert.Contains("<p class=\"empty-title\">Nothing planned for this day.</p>", Render(Days([])));
        Assert.Contains("class=\"empty\"", Render(new DayList<Spend>([], static r => r.Day, "chart.total", static (ref Html h, Spend r) => { }) { Empty = new EmptyState(Ic.Inbox, "chart.empty"), Today = Today }));
        Assert.Contains("<div class=\"day-fragment\"><div class=\"day-days\"></div></div>", Render(new DayList<Spend>([], static r => r.Day, "chart.total", static (ref Html h, Spend r) => { }) { Fragment = true, Today = Today }));
    }

    private sealed record Line(DateOnly Day, string Name);

    [Fact]
    public void A_day_list_of_200_rows_allocates_no_more_than_one_of_2_rows()
    {
        var day = new DateOnly(2026, 11, 29);
        var rows = Enumerable.Range(1, 200).Select(i => new Line(day, "Row <" + i + ">")).ToList();
        var texts = Real["en"];
        long Allocated(IReadOnlyList<Line> sample, out int bytes)
        {
            var list = new DayList<Line>(sample, static r => r.Day, "chart.total", static (ref Html h, Line r) => h.Text(r.Name))
            {
                Today = new DateOnly(2026, 11, 30), Sub = static (ref Html h, Line r) => h.Text(r.Name),
                Link = static (ref Html h, Line r) => h.Set(Attr.Href, "/lines"),
                Selection = new TableSelection<Line>("/bulk", "id", static (ref Html h, Line r) => h.Set(Attr.Value, "1"), new BulkAction("common.delete", "delete", Ic.Trash)),
            };
            using var buffer = new PooledBuffer(1024 * 1024);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var h = new Html(buffer, texts, "token");
            list.Write(ref h);
            var after = GC.GetAllocatedBytesForCurrentThread();
            bytes = buffer.WrittenCount;
            return after - before;
        }
        var small = rows.Take(2).ToList();
        for (var i = 0; i < 5; i++) { Allocated(small, out _); Allocated(rows, out _); }
        var a2 = Allocated(small, out var bytes2);
        var a200 = Allocated(rows, out var bytes200);
        Assert.True(bytes200 > 40 * bytes2 / 2, "the 200 rows were really written");
        Assert.True(a200 <= a2 + 256, $"2 rows allocated {a2} bytes, 200 rows {a200} bytes: rows are not streamed");
    }

    // ---- category picker ----

    private static readonly PickerItem[] Tree =
    [
        new("food", "Food <b>", Colour: 2, Icon: "cart"),
        new("groceries", "Groceries", "food", 2),
        new("bakery", "Bakery", "food", 2),
        new("home", "Home", Colour: 0),
        new("rent", "Rent", "home", 0, "house-loan"),
        new("orphan", "Orphan", "gone", 5),
    ];

    [Fact]
    public void A_single_choice_is_a_plain_form_of_radio_buttons_with_no_category_first_and_the_latest_as_chips()
    {
        var uses = new PageUses();
        var html = Render(new CategoryPicker("/pick", "category", Tree) { SearchAction = "/pick", Value = "bakery", Recent = ["rent", "nobody", "bakery"], NewHref = "/categories/new", CancelHref = "/back" }, uses: uses);
        Assert.Equal(["c/CategoryPicker.js"], uses.Files);
        Assert.StartsWith("<b-picker class=\"cp\" data-fold=\"Fold {name}\"", html);
        // the search is a form of its own that asks
        Assert.Contains("<form class=\"cp-search\" method=\"get\" action=\"/pick\" role=\"search\">", html);
        Assert.Contains("type=\"search\" name=\"q\" value=\"\"", html);
        // the choice is a post with the token
        Assert.Contains("<form class=\"stack\" method=\"post\" action=\"/pick\"><input type=\"hidden\" name=\"_token\" value=\"test-token\">", html);
        // no category: a radio with an empty value, not chosen because a value is
        Assert.Contains("<input class=\"sr-only\" type=\"radio\" name=\"category\" value=\"\"><span class=\"cp-none\">", html);
        // the tree: roots then their children, a name with markup is encoded, a category whose parent is not in the list is a root
        Assert.Contains("<div class=\"cp-row root\" data-id=\"food\">", html);
        Assert.Contains("<div class=\"cp-row child\" data-id=\"bakery\" data-parent=\"food\">", html);
        Assert.Contains("<span>Food &lt;b&gt;</span>", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("<div class=\"cp-row root\" data-id=\"orphan\">", html);
        Assert.True(html.IndexOf("data-id=\"food\"", StringComparison.Ordinal) < html.IndexOf("data-id=\"groceries\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("data-id=\"groceries\"", StringComparison.Ordinal) < html.IndexOf("data-id=\"home\"", StringComparison.Ordinal));
        // the chosen one is checked, once in the tree and once among the chips
        Assert.Equal(2, Regex.Matches(html, "value=\"bakery\" checked").Count);
        Assert.DoesNotContain("value=\"groceries\" checked", html);
        // the latest: only ids that exist, as chips of the same group
        Assert.Equal(2, Regex.Matches(html, "<label class=\"chip\"><input class=\"sr-only\" type=\"radio\" name=\"category\"").Count);
        Assert.DoesNotContain("nobody", html);
        // the marks: the symbol on the colour, else the first letter
        Assert.Contains("<span class=\"avatar cat-2 cat-soft\" aria-hidden=\"true\"><svg", html);
        Assert.Contains("<span class=\"avatar cat-5 cat-soft\" aria-hidden=\"true\">O</span>", html);
        Assert.Contains("<a class=\"cp-row cp-plain cp-new\" href=\"/categories/new\">", html);
        Assert.Contains("<a class=\"btn ghost\" href=\"/back\">Cancel</a>", html);
        Assert.Contains("<button class=\"btn go cp-submit\" type=\"submit\">Choose</button>", html);
        Assert.Contains("<p class=\"cp-nothing\" hidden>", html);
        NoInlineStyleOrHandler(html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void A_search_answers_with_the_flat_list_of_matches_and_the_parents_name_in_grey()
    {
        var html = Render(new CategoryPicker("/pick", "category", Tree) { SearchAction = "/pick", Query = "  FOOD " });
        Assert.Contains("name=\"q\" value=\"FOOD\"", html);
        // "Food" itself and both its children match (a child by its parent's name); nothing else, no "No category", no chips
        Assert.Matches(@"data-id=""food""", html);
        Assert.Contains("<div class=\"cp-row child\" data-id=\"groceries\" data-parent=\"food\">", html);
        Assert.Contains("<span class=\"cp-path\">Food &lt;b&gt;</span>", html);
        Assert.DoesNotContain("data-id=\"rent\"", html);
        Assert.DoesNotContain("value=\"\"><span class=\"cp-none\">", html.Replace("name=\"q\" value=\"FOOD\"", ""));
        Assert.DoesNotContain("cp-recent", html);
        Assert.Contains("<p class=\"cp-nothing\" hidden>", html);
        // nothing matches: the line says so and is not hidden
        var none = Render(new CategoryPicker("/pick", "category", Tree) { SearchAction = "/pick", Query = "zzz" });
        Assert.Contains("<p class=\"cp-nothing\">No category matches.</p>", none);
        Assert.DoesNotContain("data-id=", none);
        // a picker without a search has no search form
        Assert.DoesNotContain("cp-search", Render(new CategoryPicker("/pick", "category", Tree)));
    }

    [Fact]
    public void A_choice_of_several_is_check_boxes_with_a_tick_and_a_count_on_the_button_and_an_always_box()
    {
        var html = Render(new CategoryPicker("/pick", "cats", Tree) { Multiple = true, Selected = ["groceries", "rent"], AlwaysKey = "picker.always", AlwaysChecked = true, Recent = ["rent"] });
        Assert.Contains("data-multiple", html);
        Assert.Equal(6, Regex.Matches(html, "type=\"checkbox\" name=\"cats\"").Count);
        Assert.Equal(2, Regex.Matches(html, "type=\"checkbox\" name=\"cats\" value=\"(groceries|rent)\" checked").Count);
        Assert.Equal(6, Regex.Matches(html, "<span class=\"cp-tick\"").Count);
        Assert.DoesNotContain("type=\"radio\"", html);                                   // no "No category" and no chips in a choice of several
        Assert.DoesNotContain("cp-recent", html);
        Assert.Contains("<label class=\"check cp-always\"><input type=\"checkbox\" name=\"always\" checked><span>Always like this</span></label>", html);
        Assert.Contains(">Done (2)</button>", html);
        Assert.Contains("role=\"group\"", html);
    }

    // ---- side panel ----

    [Fact]
    public void A_side_panel_is_an_aside_on_the_page_with_a_close_link_that_is_the_address_without_it()
    {
        var uses = new PageUses();
        var html = Render(new SidePanel("/items?x=1&y=2", new El(Tag.P, new Text("<Body>"))) { Title = "Help <1>", Foot = new El(Tag.P, new Text("foot")) }, uses: uses);
        Assert.Equal(["c/SidePanel.js"], uses.Files);
        Assert.StartsWith("<b-panel><aside class=\"side-panel\" role=\"complementary\" tabindex=\"-1\" aria-labelledby=\"side-panel-title\">", html);
        Assert.Equal(2, Regex.Matches(html, "<a class=\"btn ghost icon-only side-panel-(back|x)\" href=\"/items\\?x=1&amp;y=2\"").Count);
        Assert.Contains("aria-label=\"Back\"", html);
        Assert.Contains("aria-label=\"Close\"", html);
        Assert.Contains("<h2 class=\"side-panel-title\" id=\"side-panel-title\">Help &lt;1&gt;</h2>", html);
        Assert.Contains("<div class=\"side-panel-body\"><p>&lt;Body&gt;</p></div><div class=\"side-panel-foot\"><p>foot</p></div>", html);
        Assert.DoesNotContain("<button", html);                                            // closing is a link: it works without script
        NoInlineStyleOrHandler(html);
        // a panel without a title (a coach) is named by its label
        Assert.Contains("aria-label=\"Legend\"", Render(new SidePanel("/items") { LabelKey = "chart.legend" }));
        Assert.DoesNotContain("side-panel-foot", Render(new SidePanel("/items") { LabelKey = "chart.legend" }));
        Assert.Throws<InvalidOperationException>(() => Render(new SidePanel("/items")));
        Assert.Throws<ArgumentException>(() => Render(new SidePanel("javascript:alert(1)") { LabelKey = "chart.legend" }));
        Assert.Contains("side-panel held", Render(new SidePanel("/items") { LabelKey = "chart.legend", Held = true }));
        Assert.DoesNotContain("held", html);
    }

    // ---- file drop ----

    [Fact]
    public void A_file_drop_is_a_real_file_input_in_a_multipart_form_with_the_token_first()
    {
        var uses = new PageUses();
        var html = Render(new FileDrop("/import", "file") { HintKey = "chart.total", Accept = ".csv,.txt", Multiple = true, Id = "import-file" }, uses: uses);
        Assert.Equal(["c/FileDrop.js"], uses.Files);
        Assert.StartsWith("<form class=\"drop-form\" method=\"post\" action=\"/import\" enctype=\"multipart/form-data\"><input type=\"hidden\" name=\"_token\" value=\"test-token\"><b-drop class=\"drop\" role=\"group\" aria-label=\"Drop a file here\"", html);
        Assert.True(html.IndexOf("name=\"_token\"", StringComparison.Ordinal) < html.IndexOf("type=\"file\"", StringComparison.Ordinal));
        Assert.Contains("<input class=\"drop-input\" id=\"import-file\" type=\"file\" name=\"file\" accept=\".csv,.txt\" multiple>", html);
        Assert.Contains("<label class=\"btn go drop-pick\" for=\"import-file\">", html);
        Assert.Contains("<span>Choose files</span>", html);
        Assert.Contains("data-accept=\".csv,.txt\" data-multiple", html);
        Assert.Contains("data-refused=\"{name}: this kind of file does not fit here.\" data-remove=\"Remove {name}\" data-size-b=\"{n} B\" data-size-k=\"{n} KB\" data-size-m=\"{n} MB\"", html);
        Assert.Contains("<ul class=\"drop-files\" hidden></ul>", html);
        Assert.Contains("<p class=\"drop-error line-error\" role=\"alert\" hidden><svg", html);
        Assert.Contains("<button class=\"btn go drop-send\" type=\"submit\">Upload</button>", html);
        Assert.Contains("<p class=\"drop-hint\">Total</p>", html);
        NoInlineStyleOrHandler(html);
        // a single file: no multiple, no accept
        var single = Render(new FileDrop("/import", "file"));
        Assert.DoesNotContain(" multiple", single);
        Assert.DoesNotContain("accept=", single);
        Assert.Contains("<span>Choose a file</span>", single);
        // a page without a session has no token to write
        Assert.DoesNotContain("_token", Render(new FileDrop("/import", "file"), token: null));
    }

    // ---- shared ----

    [Fact]
    public void The_icons_the_parts_use_are_in_the_sprite_and_every_part_names_files_that_exist()
    {
        foreach (var name in new[] { "upload", "file", "pause", "play", "down", "x", "left", "search", "plus", "check", "cart", "fork", "house-loan", "bolt", "bus", "fuel", "ticket" })
            Assert.True(IconSprite.Has(name), name);
        var assets = new Assets(typeof(Page).Assembly);
        foreach (var file in new[] { "Chart", "LiveFeed", "DayList", "CategoryPicker", "SidePanel", "FileDrop" })
        {
            Assert.True(assets.Has("kit.css"), file + ".css");
            Assert.True(assets.Has($"c/{file}.js"), file + ".js");
        }
    }

    [Fact]
    public void Every_part_has_an_entry_in_the_catalogue_with_its_code()
    {
        var ids = Catalogue.Entries.Select(e => e.Id).ToHashSet();
        foreach (var id in new[] { "live-feed", "day-list", "category-picker", "side-panel", "file-drop" }) Assert.Contains(id, ids);
        foreach (var e in Catalogue.Entries.Where(e => e.Id is "live-feed" or "day-list" or "category-picker" or "side-panel" or "file-drop"))
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Code), e.Title);
            Assert.Equal("Parts with script", e.Group);
            var html = Render(e.Make(), token: "t");                                       // the example renders
            Assert.DoesNotContain("<script", html);
            NoInlineStyleOrHandler(html);
        }
        // the part that answers the earlier days of the catalogue's day list is a fragment that continues the list
        var days = Render(new CatalogueDaysPart().Define());
        Assert.StartsWith("<div class=\"day-fragment\"><div class=\"day-days\">", days);
        Assert.Equal(4, Regex.Matches(days, "<section class=\"day\" data-day").Count);
        Assert.DoesNotContain("day-earlier", days);                                        // the last page: no further link
    }
}
