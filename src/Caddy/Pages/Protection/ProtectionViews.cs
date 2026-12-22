using System.Globalization;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What every protection page shares: the heading, the span choice, one card with the chart of the refused requests and its numbers, and under it the five tabs, one page for each (a tab is a link, so each costs its own read and works without script). Suggestions sit under the blocks, the block lists under the rules, the unknown sign-ins under the exceptions (user test C5); the old addresses lead there.</summary>
internal static class ProtectionFrame
{
    public const string Blocks = "blocks", Events = "events", Rules = "rules", Countries = "countries", Exceptions = "exceptions";

    private static string Path(string tab) => tab == Blocks ? "/protection" : "/protection/" + tab;

    public static void Add(PageBody page, string tab, ProtectionTop top)
    {
        page.Title("nav.protection");
        if (top.Head is { } head && top.Chart is { } chart)
        {
            page.Add(new Tabs("stats.period", [.. ProtectionHeadView.Offered.Select(x => new NavLink(Keep(Path(tab), BackSpans.Name(x)), x == BackSpan.Today ? "span.today" : "stats.span." + BackSpans.Name(x), BackSpans.Name(x) == top.Span))]));
            page.Add(new ProtectionCard(head, chart));
        }
        NavLink To(string name, string key) => new(Keep(Path(name), top.Span), key, tab == name);
        page.Add(new Tabs("nav.protection",
            To(Blocks, "pr.tab.blocks"), To(Events, "pr.tab.events"), To(Rules, "pr.tab.rules"), To(Countries, "sh.country.title"), To(Exceptions, "pr.tab.exceptions")));
    }

    private static string Keep(string path, string span) => span == "today" ? path : path + "?" + BackSpans.Param + "=" + span;
}

/// <summary>What stands on top of every tab: the span of the address, the numbers of it and the chart. A person who may not read them sees the tabs alone.</summary>
internal sealed record ProtectionTop(string Span, ProtectionHead? Head, ChartData? Chart)
{
    public static ProtectionTop None => new("today", null, null);

    /// <summary>The numbers and the chart for the span in the address. A page that has the numbers already passes them.</summary>
    public static async ValueTask<ProtectionTop> Load(PageContext c, ReadBlocksPage numbers, ReadProtectionChart chart, ProtectionHead? head = null)
    {
        var span = ProtectionSpan.Clean(c.Query(BackSpans.Param));
        if (head is null && await c.Run(numbers, new BlocksQuery(span, null)) is { Ok: true } found) head = found.Value.Head;
        var data = await c.Run(chart, new PeriodIn(span));
        return new ProtectionTop(span, head, data.Ok ? data.Value : null);
    }
}

/// <summary>The one card: the refused requests as a chart (per hour of today or per day of the span, one layer for each rule), the four numbers as small tags in its head.</summary>
internal sealed class ProtectionCard(ProtectionHead head, ChartData data) : IComponent
{
    public void Write(ref Html h)
    {
        var today = data.Span == "today";
        var points = new ChartPoint[data.Blocked.Length];
        for (var i = 0; i < points.Length; i++)
        {
            double[] values = [data.Limited[i], data.Blocked[i], data.Lists[i], data.Countries[i]];
            if (today)
            {
                // the tip of an hour says its span in the reader's language (TitleKey of base 1.0.1: "00–01 Uhr" / "00–01 h")
                var from = i.ToString("00", CultureInfo.InvariantCulture);
                points[i] = new ChartPoint(from, values) { TitleKey = "pr.hour_span", TitleValues = [("from", from), ("to", ((i + 1) % 24).ToString("00", CultureInfo.InvariantCulture))] };
            }
            else
            {
                var day = data.First.AddDays(i);
                points[i] = new ChartPoint(day.Day.ToString(CultureInfo.InvariantCulture) + "." + day.Month.ToString(CultureInfo.InvariantCulture) + ".", values, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }
        new Chart("pr-refused", [ChartSeries.Keyed("pr.legend.rate", tone: "warn"), ChartSeries.Keyed("pr.legend.blocked", tone: "danger"), ChartSeries.Keyed("pr.legend.lists", tone: "neutral"), ChartSeries.Keyed("pr.legend.countries", 4)], points)
        {
            TitleKey = today ? "pr.chart" : "pr.chart.days", Height = 160, Actions = new Piece((ref Html w) => Tags(ref w)),
        }.Write(ref h);
    }

    private void Tags(ref Html h)
    {
        var x = h.Texts;
        // on a phone the four tags stand in one line that swipes, on a wide screen they wrap
        h.Use("c/Swipe.js");
        h.Open(Tag.Div); h.Class("chips"u8); h.Class("swipe"u8);
        ChartTag.Write(ref h, "lock", BadgeKind.Neutral, StatsViewBody.Number(x, head.ActiveBlocks), "pr.n.active");
        ChartTag.Write(ref h, "x-circle", BadgeKind.Neutral, StatsViewBody.Number(x, head.Blocked), "pr.n.blocked");
        ChartTag.Write(ref h, "bolt", BadgeKind.Neutral, StatsViewBody.Number(x, head.Limited), "pr.n.limited");
        h.Open(Tag.A); h.Set(Attr.Href, "/protection#suggestions"); ChartTag.Write(ref h, "alert", BadgeKind.Neutral, StatsViewBody.Number(x, head.Suggestions), "pr.n.suggest"); h.Close(Tag.A);
        h.Open(Tag.BSwipe); h.Close(Tag.BSwipe);
        h.Close(Tag.Div);
    }
}

internal static class ProtectionWords
{
    public static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>An address, monospace, with the flag of its country before it when the data knows one (the name is its title and its words for a screen reader).</summary>
    public static void Address(ref Html h, string? address, string? country)
    {
        h.Open(Tag.Span); h.Class("cluster"u8);
        if (country is { Length: 2 }) Country(ref h, country);
        new MonoText(address ?? "").Write(ref h);
        h.Close(Tag.Span);
    }

    public static void Country(ref Html h, string code)
    {
        var key = "country." + code.ToLowerInvariant();
        var name = h.Texts.Has(key) ? System.Text.Encoding.UTF8.GetString(h.Texts.Get(key)) : null;
        h.Open(Tag.Span); h.Set(Attr.Title, name ?? code);
        new Flag(code) { Width = 20, Label = name }.Write(ref h);
        h.Close(Tag.Span);
    }

    /// <summary>"12 min", "3 h", "2 days".</summary>
    public static void Span(ref Html h, TimeSpan span)
    {
        var m = Math.Max(1, (int)Math.Round(span.TotalMinutes));
        if (m < 60) { h.T("pr.u.min", ("n", m)); return; }
        var hours = (int)Math.Round(m / 60.0);
        if (hours < 48) h.T("pr.u.hour", ("n", hours)); else h.T("pr.u.day", ("n", (int)Math.Round(hours / 24.0)));
    }

    public static void Minutes(ref Html h, int minutes)
    {
        if (minutes < 60) h.T("pr.u.min", ("n", minutes));
        else if (minutes < 2880) h.T("pr.u.hour", ("n", (int)Math.Round(minutes / 60.0)));
        else h.T("pr.u.day", ("n", (int)Math.Round(minutes / 1440.0)));
    }

    /// <summary>The sentence of a rule that fired, with its numbers ("300 requests a minute for 3 minutes").</summary>
    public static void Hit(ref Html h, string rule, int a, int b) => h.T("prot.rule." + rule, ("a", a), ("b", b));

    /// <summary>The sentence of a rule that fired as plain text in the reader's language (for a field that is filled in, as "7 requests for paths that only scanners ask for").</summary>
    public static string Sentence(TextSet texts, string rule, int a, int b) =>
        System.Text.Encoding.UTF8.GetString(texts.Get("prot.rule." + rule)).Replace("{a}", Number(a), StringComparison.Ordinal).Replace("{b}", Number(b), StringComparison.Ordinal);

    /// <summary>Why a block is there, in the reader's language: an automatic block by its rule's words and numbers, the block of the statistics' page by its text (it is stored as English with a fixed wording), else what the person wrote.</summary>
    public static void Why(ref Html h, string source, string? rule, int[] numbers, string reason)
    {
        if (source == "auto" && rule is not null && h.Texts.Has("prot.rule." + rule)) Hit(ref h, rule, numbers.Length > 0 ? numbers[0] : 0, numbers.Length > 1 ? numbers[1] : 0);
        else if (reason == StatisticsBlockPage.Reason) h.T("stats.block_reason");
        else h.Text(reason);
    }

    public static bool Forever(DateTimeOffset until) => until.Year >= 9999;
}

/// <summary>The spans of the head: today (the UTC calendar day, the chart is per hour) and the last 7, 30 and 90 days (the guard keeps 90).</summary>
internal static class ProtectionHeadView
{
    public static readonly BackSpan[] Offered = [BackSpan.Today, BackSpan.Week, BackSpan.Month, BackSpan.Quarter];
}
