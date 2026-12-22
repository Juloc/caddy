using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

/// <summary>The four states of the parts (UI plan step 5b, decision 810): an empty place is the one EmptyState, what cannot be used now says so in the markup, and a failure of one thing is the mark with its words.</summary>
public class States5bTests
{
    private static readonly (string, string)[] Words =
    [
        ("t.empty", "Nothing here"), ("t.a", "Alpha"), ("t.days", "Days"), ("day.empty", "No day"), ("feed.empty", "No feed"), ("chart.empty", "No chart"), ("spark.empty", "No spark"),
        ("t.label", "Label"), ("t.open", "Open"), ("t.export", "Export"), ("jobpanel.retry", "Try again"), ("err.failed", "It failed"), ("t.name", "Name"),
    ];

    private static string R(IComponent c)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(Words), "token");
        c.Write(ref h);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private sealed record Row(string Name);
    private sealed record Day(DateOnly At);

    [Fact]
    public void An_empty_table_day_list_and_live_feed_write_the_EmptyState()
    {
        var table = R(new Table<Row>([], [new("t.name", static (ref Html h, Row r) => h.Text(r.Name))], "t.empty"));
        Assert.StartsWith("<div class=\"empty\"><div class=\"empty-mark\">", table);
        Assert.Contains("<h2 class=\"empty-title\">Nothing here</h2>", table);
        Assert.DoesNotContain("empty-text", table);

        var days = R(new DayList<Day>([], static r => r.At, "t.days", static (ref Html h, Day r) => { }) { Today = new DateOnly(2026, 12, 1) });
        Assert.StartsWith("<div class=\"empty compact\"><div class=\"empty-mark\">", days);
        Assert.Contains("<p class=\"empty-title\">No day</p>", days);

        var feed = R(new LiveFeed("t.label", []));
        Assert.Contains("<div class=\"feed-empty\"><div class=\"empty compact\">", feed);
        Assert.Contains("<p class=\"empty-title\">No feed</p>", feed);
        Assert.DoesNotContain("<h2", feed);          // the compact size is no heading: the page's outline stays as it was

        Assert.Contains("<div class=\"ch-empty\"><div class=\"empty compact\">", R(new Chart("c", [new ChartSeries("A")], [])));
        Assert.Contains("<div class=\"spark-empty\"><div class=\"empty compact\">", R(new Spark([])));
    }

    [Fact]
    public void A_disabled_chip_and_menu_item_say_so_and_have_no_address()
    {
        var chips = R(new Chips("t.label", new Chip("/x", "t.a"), new Chip("/y", "t.a", Disabled: true)));
        Assert.Contains("<a class=\"chip\" href=\"/x\">Alpha</a>", chips);
        Assert.Contains("<a class=\"chip\" aria-disabled=\"true\">Alpha</a>", chips);
        Assert.DoesNotContain("/y", chips);

        var menu = R(new Menu("t.label", MenuItem.Link("t.open", "/open"), MenuItem.Link("t.export", "/export").Off(), MenuItem.Post("t.export", "/post").Off()));
        Assert.Contains("href=\"/open\"", menu);
        Assert.Contains("<a class=\"menu-item\" aria-disabled=\"true\">", menu);
        Assert.DoesNotContain("/export", menu);
        Assert.Matches("<button class=\"menu-item\" type=\"submit\" disabled>", menu);
    }

    [Fact]
    public void A_notification_panel_waits_as_a_skeleton_not_as_a_pulsing_line()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, HtmlWriterTests.Texts(("notif.loading", "Loading"), ("notif.none", "None"), ("notif.none_text", "Nothing"), ("notif.open", "Open")), "token");
        DeskPanel.Write(ref h, 0);
        var html = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("<div class=\"notice-loading\" role=\"status\" hidden><span class=\"sr-only\">Loading</span><span class=\"skeleton title\"", html);
    }

    [Fact]
    public void A_live_feed_and_a_chart_take_the_apps_own_empty_sentence_in_place_of_the_bases()
    {
        var own = new EmptyState(Ic.Bell, "t.empty") { Compact = true };
        var feed = R(new LiveFeed("t.label", []) { Empty = own });
        Assert.Contains("Nothing here", feed);
        Assert.DoesNotContain("No feed", feed);
        var chart = R(new Chart("c", [new ChartSeries("A")], []) { Empty = own });
        Assert.Contains("Nothing here", chart);
        Assert.DoesNotContain("No chart", chart);
    }
}
