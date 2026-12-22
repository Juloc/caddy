using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Base.Service;
using Base.Ui;
using Base.Web.Catalogue;
using Base.Web.Settings;

namespace Base.Tests;

/// <summary>
/// 1.0.0 release candidate, item 2: what the pilot left. The main action of a row on a phone, a form id for each card of a page, a span chooser with a subset and a calendar "today", a timeline entry with its own moment and a title with values,
/// a chart series named by a text key.
/// </summary>
public class ReleaseCandidatePartsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Real = Texts.Load(typeof(Page).Assembly, typeof(Catalogue).Assembly);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static string Render(IComponent c, string language = "en", FormatContext? ctx = null, FormState? posted = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real[language], "tok", null, null, ctx, posted);
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ---- the main action of a row ----

    [Fact]
    public void The_main_action_of_a_row_has_its_text_in_a_span_and_a_title_so_a_phone_can_show_the_icon_alone()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Real["en"], "tok");
        RowAction.Link(ref h, "/blocks/", "a-1", "/release", "common.save", Ic.Right, RowKind.Main);
        RowAction.Link(ref h, "/blocks/", "a-1", "/tick", "common.save", Ic.Check, RowKind.Main);
        RowAction.Link(ref h, "/blocks/", "a-1", "/edit", "common.save", Ic.Edit);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("<a class=\"btn tbl\" href=\"/blocks/a-1/release\" title=\"Save\"><svg", html);
        Assert.Contains("<span class=\"btn-text\">Save</span></a>", html);
        Assert.Contains("<a class=\"row-tick\" href=\"/blocks/a-1/tick\" aria-label=\"Save\" title=\"Save\">", html);       // a check mark as the main action is the round tick of the row, a part of its own
        Assert.Single(Regex.Matches(html, "btn-text"));                                       // the quiet one and the tick are icons with their label already
        Assert.Contains("aria-label=\"Save\" title=\"Save\"", html);

        // on a phone (the container's narrow rule) the text leaves the row and the button is as wide as a finger needs; on a wide table nothing changes
        var css = Repo.AllCss();
        var phone = css[css.IndexOf("@container t-table (max-width: 639px) {\n  .table-wrap", StringComparison.Ordinal)..];
        var narrow = css[css.IndexOf("@container t-table (max-width: 639px) {\n  .btn.tbl", StringComparison.Ordinal)..];            // the table size of the button (Button.css) holds the rule of the narrow table
        Assert.Matches(@"\.btn\.tbl:not\(\.quiet\):is\(\.icon-only, :has\(> \.btn-text\)\) \{[^}]*min-width: var\(--control-h\)", narrow);   // only an icon-only button or one with a .btn-text turns round; a plain word keeps its padding
        Assert.Matches(@"\.btn\.tbl:not\(\.quiet\) \.btn-text \{ position: absolute;", narrow);
        // a first column that is content may break instead of ending in dots (opt in; the default stays one line)
        Assert.Contains(".t-text.wrap { overflow: visible; white-space: normal; overflow-wrap: anywhere; }", phone);
        var table = Render(new Table<string>(["2001:db8::1"], [new("catalog.table.address", static (ref Html h, string s) => h.Text(s)) { Wrap = true }], "catalog.empty.title"));
        Assert.Contains("<span class=\"t-text wrap\">2001:db8::1</span>", table);
        Assert.Contains("<span class=\"t-text\">x</span>", Render(new Table<string>(["x"], [new("catalog.table.address", static (ref Html h, string s) => h.Text(s))], "catalog.empty.title")));
    }

    // ---- several cards on a page ----

    [Fact]
    public void A_settings_card_with_an_id_posts_it_and_only_the_card_that_was_sent_shows_what_was_entered_and_its_failure()
    {
        var fields = new[] { SettingField.Text("a.name", "common.save", 10), SettingField.Text("b.name", "common.save", 10) };
        var failed = FormState.Failed(new Dictionary<string, string> { ["_form"] = "card-a", ["a.name"] = "typed" }, new Dictionary<string, string> { ["a.name"] = "too_long" }, focus: false);
        IComponent[] Cards(FormState state) =>
        [
            new SettingsGroup("common.save", [fields[0]], new Dictionary<string, string> { ["a.name"] = "\"stored a\"" }, state, "/settings/a") { Id = "card-a" },
            new SettingsGroup("common.close", [fields[1]], new Dictionary<string, string> { ["b.name"] = "\"stored b\"" }, state, "/settings/b") { Id = "card-b" },
        ];
        string Both(FormState state) => string.Concat(Cards(state).Select(c => Render(c, posted: state)));

        var html = Both(failed);
        Assert.Contains("<form class=\"stack\" id=\"card-a\"", html);
        Assert.Contains("<form class=\"stack\" id=\"card-b\"", html);
        Assert.Contains("name=\"_form\" value=\"card-a\"", html);
        Assert.Contains("name=\"_form\" value=\"card-b\"", html);
        Assert.Contains("value=\"typed\"", html);                       // the card that was sent shows what was entered ...
        Assert.Contains("value=\"stored b\"", html);                   // ... the other keeps its own value
        Assert.DoesNotContain("value=\"stored a\"", html);
        Assert.Single(Regex.Matches(html, "class=\"field has-error|field error|aria-invalid=\"true\""));   // the error stands at one field only
        // without an id a card is what it was: one form, and nothing says which
        var plain = Render(new SettingsGroup("common.save", [fields[0]], new Dictionary<string, string>(), FormState.Empty, "/settings/a"));
        Assert.DoesNotContain("_form", plain);
        Assert.DoesNotContain(" id=\"card", plain);
    }

    // ---- the span chooser ----

    [Fact]
    public void A_span_chooser_offers_the_subset_it_is_given_and_an_address_cannot_ask_for_another()
    {
        BackSpan[] offered = [BackSpan.Today, BackSpan.Week, BackSpan.Month, BackSpan.Quarter];
        var html = Render(new SpanChooser("/stats", BackSpan.Today) { Spans = offered });
        Assert.Equal(4, Regex.Matches(html, "<a ").Count);
        Assert.Contains("chip on\" href=\"/stats?span=today\" aria-current=\"true\">Today<", html);
        Assert.DoesNotContain("span=1y", html);
        Assert.DoesNotContain("span=all", html);
        Assert.Equal(BackSpan.Quarter, BackSpans.FromQuery("90d", BackSpan.Week, offered));
        Assert.Equal(BackSpan.Today, BackSpans.FromQuery("today", BackSpan.Week, offered));
        Assert.Equal(BackSpan.Week, BackSpans.FromQuery("1y", BackSpan.Week, offered));          // a real span, but not offered: the fallback
        Assert.Equal(BackSpan.Week, BackSpans.FromQuery("junk", BackSpan.Week, offered));
        Assert.Equal(BackSpan.Today, BackSpans.FromQuery("today", BackSpan.Week));               // the one without a subset knows it too
        Assert.Equal(6, Regex.Matches(Render(new SpanChooser("/stats", BackSpan.Week)), "<a ").Count);       // the default offer is the six, as before
        Assert.Contains(">Heute<", Render(new SpanChooser("/stats", BackSpan.Today) { Spans = offered }, "de"));
    }

    [Fact]
    public void Today_starts_at_the_midnight_of_the_persons_zone_also_where_daylight_saving_skips_it()
    {
        var now = new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero);                      // 00:30 on 1 December in Berlin
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Today, now));          // UTC when no zone is given
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Today, now, Berlin)); // 00:00 on the 1st in Berlin is 23:00 UTC
        Assert.Equal(now.AddHours(-24), BackSpans.Start(BackSpan.Day, now, Berlin));               // the other spans are counted back and need no zone
        Assert.Null(BackSpans.Start(BackSpan.All, now, Berlin));
        // the longest and the shortest day: Berlin on 2026-10-25 (25 hours) and 2027-03-28 (23 hours)
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Today, new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero), Berlin));
        Assert.Equal(new DateTimeOffset(2027, 3, 27, 23, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Today, new DateTimeOffset(2027, 3, 28, 12, 0, 0, TimeSpan.Zero), Berlin));
        // a zone whose clocks skip midnight (Havana, 2026-03-08, 00:00 becomes 01:00): the day starts at 01:00 local, 05:00 UTC
        var havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero), BackSpans.Start(BackSpan.Today, new DateTimeOffset(2026, 3, 8, 18, 0, 0, TimeSpan.Zero), havana));
    }

    // ---- the timeline ----

    [Fact]
    public void A_timeline_entry_with_its_own_moment_shows_it_in_the_persons_zone_and_a_title_with_values_fills_them_encoded()
    {
        var now = new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero);                      // the 1st in Berlin, the 30th in UTC
        var tonight = new DateTimeOffset(2026, 11, 30, 22, 15, 0, TimeSpan.Zero);                  // 23:15 on the 30th in Berlin
        var after = new DateTimeOffset(2026, 11, 30, 23, 10, 0, TimeSpan.Zero);                    // 00:10 on the 1st in Berlin, still the 30th in UTC
        TimelineEntry[] entries =
        [
            new(null, "ok", null) { At = after, TitleKey = "toolbar.remove", TitleValues = [("name", "<host>")] },
            new(null, "warn", null) { At = tonight, TitleKey = "common.save" },
        ];
        var berlin = Render(new Timeline("common.save", entries), ctx: new FormatContext(Berlin, now));
        Assert.Equal(2, Regex.Matches(berlin, "timeline-day\"").Count);                              // two days in Berlin ...
        Assert.Contains("<time datetime=\"2026-11-30T23:10:00Z\" title=\"2026-12-01 00:10\">Today</time>", berlin);
        Assert.Contains("title=\"2026-11-30 23:15\">Yesterday</time>", berlin);
        Assert.Contains("<span class=\"timeline-time\"><time datetime=\"2026-11-30T23:10:00Z\">00:10</time></span>", berlin);
        Assert.Contains("<strong>Remove the filter &lt;host&gt;</strong>", berlin);                  // the values are encoded
        var utc = Render(new Timeline("common.save", entries), ctx: FormatContext.Utc(now));
        Assert.Single(Regex.Matches(utc, "timeline-day\""));                                 // ... and one day in UTC
        Assert.Contains("<span class=\"timeline-time\"><time datetime=\"2026-11-30T23:10:00Z\">23:10</time></span>", utc);
        // an entry that names its own day keeps it, and its own text of time; a moment wins over the plain time
        var own = Render(new Timeline("common.save", [new("Monday", "ok", "x", Time: "09:00"), new("Monday", "ok", "y", Time: "10:00") { At = tonight }]), ctx: new FormatContext(Berlin, now));
        Assert.Single(Regex.Matches(own, "timeline-day\""));
        Assert.Contains("<span class=\"timeline-time\">09:00</span>", own);
        Assert.DoesNotContain("10:00", own);
        Assert.Contains(">23:15<", own);
    }

    // ---- the chart ----

    [Fact]
    public void A_chart_series_named_by_a_text_key_stands_in_the_legend_the_sentence_and_the_table_in_the_persons_language()
    {
        ChartPoint[] points = [new("Mon", [3, 2]), new("Tue", [5, 1])];
        var keyed = new Chart("k1", [ChartSeries.Keyed("span.all", 1), new ChartSeries("Plain <&>", 2)], points) { TitleKey = "chart.total" };
        var en = Render(keyed);
        Assert.Contains("<span class=\"ch-key\" data-k=\"0\"><i class=\"ch-swatch ch-s1\"></i>All</span>", en);
        Assert.Contains("<span class=\"ch-key\" data-k=\"1\"><i class=\"ch-swatch ch-s2\"></i>Plain &lt;&amp;&gt;</span>", en);
        Assert.Contains("All: 8 in total, at most 5.", en);                                         // the sentence has the words of the key (and the data's words, encoded, the same way)
        Assert.Contains("Plain &lt;&amp;&gt;: 3 in total, at most 2.", en);
        Assert.Contains(">All</th>", en);                                                              // the table of values for a screen reader and the tip
        var de = Render(keyed, "de");
        Assert.Contains("></i>Alles</span>", de);
        Assert.Contains("Alles", Regex.Match(de, "<p class=\"sr-only\" id=\"k1-summary\">.*?</p>").Value);
        // a series without a key is what it was
        Assert.Null(new ChartSeries("x").LabelKey);
    }
}
