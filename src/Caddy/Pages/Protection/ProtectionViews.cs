using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What stands on top of every tab: the span of the address, the numbers of it, the chart, and whether the person may see the countries. A person who may not read the numbers sees the tabs alone.</summary>
internal sealed record ProtectionTop(string Span, ProtectionHead? Head, ChartData? Chart, bool Countries)
{
    /// <summary>The tabs without the card (a dialog's page that only shows the frame again after a failed post).</summary>
    public static ProtectionTop None => new("today", null, null, true);

    /// <summary>The numbers and the chart for the span in the address. A page that has the numbers already passes them.</summary>
    public static async ValueTask<ProtectionTop> Load(PageContext c, ReadProtectionHead numbers, ReadProtectionChart chart, ProtectionHead? head = null)
    {
        var span = ProtectionSpan.Clean(c.Query(BackSpans.Param));
        if (head is null && await c.Run(numbers, new PeriodIn(span)) is { Ok: true } found) head = found.Value;
        var data = await c.Run(chart, new PeriodIn(span));
        return new ProtectionTop(span, head, data.Ok ? data.Value : null, c.Allows("shield.read"));
    }
}

/// <summary>What every protection page shares: the heading with the span beside it, one card with the chart of the refused requests and its numbers, and under it the tabs, one page for each (a tab is a link, so each costs its own read and works without script). Suggestions sit above the blocks, the block lists under the rules, the unknown sign-ins under the exceptions (user test C5); the old addresses lead there.</summary>
internal static class ProtectionFrame
{
    public const string Blocks = "blocks", Events = "events", Rules = "rules", Countries = "countries", Exceptions = "exceptions";

    private static readonly string[] Spans = ["today", "7d", "30d", "90d"];

    private static string Path(string tab) => tab == Blocks ? "/protection" : "/protection/" + tab;

    public static string Keep(string path, string span) => span == "today" ? path : path + (path.Contains('?') ? "&" : "?") + BackSpans.Param + "=" + span;

    public static void Add(PageBody page, string tab, ProtectionTop top)
    {
        page.Title("nav.protection");
        page.HeadTabs(new Capsule("stats.period", [.. Spans.Select(x => new NavLink(Keep(Path(tab), x), x == "today" ? "span.today" : "stats.span." + x, x == top.Span))]));
        if (top.Head is { } head && top.Chart is { } data) page.Add(ProtectionChart.Of(data, new HeadTags(head)));
        // whether the guard runs never depends on the chart: without it the state stands alone
        else page.Add(top.Head is { } alone ? new HeadTags(alone) : new El(Tag.Div, new Deferred("/protection/guard", 40)).Class("st-tags"));
        NavLink To(string name, string key) => new(Keep(Path(name), top.Span), key, tab == name);
        NavLink[] tabs = top.Countries
            ? [To(Blocks, "pr.tab.blocks"), To(Events, "pr.tab.events"), To(Rules, "pr.tab.rules"), To(Countries, "sh.country.title"), To(Exceptions, "pr.tab.exceptions")]
            : [To(Blocks, "pr.tab.blocks"), To(Events, "pr.tab.events"), To(Rules, "pr.tab.rules"), To(Exceptions, "pr.tab.exceptions")];
        page.Add(new El(Tag.Div, new Tabs("nav.protection", tabs)).Class("pr-tabs"));
    }
}

/// <summary>The chart of the refused requests, per hour of today or per day of the span, one layer for each rule: over the rate limit, blocked (the guard's block), block lists and countries.</summary>
internal static class ProtectionChart
{
    public static Chart Of(ChartData data, IComponent? actions = null)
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
        return new Chart("pr-refused", [ChartSeries.Keyed("pr.legend.rate", tone: "warn"), ChartSeries.Keyed("pr.legend.blocked", tone: "danger"), ChartSeries.Keyed("pr.legend.lists", tone: "neutral"), ChartSeries.Keyed("pr.legend.countries", 0)], points)
        {
            TitleKey = today ? "pr.chart" : "pr.chart.days", Height = 160, Actions = actions,
        };
    }
}

/// <summary>The numbers of the head as small tags with a sign, in the head of the chart's card, and whether the guard runs (a tag; only what is wrong is said in words).</summary>
internal sealed class HeadTags(ProtectionHead head) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("st-tags"u8);
        Fact(ref h, "lock", head.ActiveBlocks, "pr.n.active", null);
        Fact(ref h, "x-circle", head.Blocked, "pr.n.blocked", null);
        Fact(ref h, "bolt", head.Limited, "pr.n.limited", null);
        Fact(ref h, "alert", head.Suggestions, "pr.n.suggest", "/protection#suggestions");
        new Deferred(head.FileError is not null ? "/protection/guard?file=1" : "/protection/guard", 40).Write(ref h);
        h.Close(Tag.Div);
    }

    private static void Fact(ref Html h, string icon, int number, string word, string? href)
    {
        if (href is not null) { h.Open(Tag.A); h.Class("pr-tag-link"u8); h.Set(Attr.Href, href); }
        Badge.Of(new Markup((ref Html w) =>
        {
            Icon.Write(ref w, icon);
            w.Open(Tag.Strong); w.Number(number); w.Close(Tag.Strong);
            w.Open(Tag.Span); w.T(word); w.Close(Tag.Span);
        })).Write(ref h);
        if (href is not null) h.Close(Tag.A);
    }
}

internal static class ProtectionWords
{
    public static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>An address, monospace, with the flag of its country when the data knows one (the name is its title).</summary>
    public static void Address(ref Html h, string? address, string? country)
    {
        h.Open(Tag.Span); h.Class("cluster"u8);
        new MonoText(address ?? "").Write(ref h);
        if (country is { Length: 2 }) Country(ref h, country);
        h.Close(Tag.Span);
    }

    public static void Country(ref Html h, string code)
    {
        h.Open(Tag.Span); h.Class("pr-flag"u8);
        var key = "country." + code.ToLowerInvariant();
        if (h.Texts.Has(key)) h.AttrT(Attr.Title, key);
        new Flag(code) { Width = 20, Label = CountryName(h.Texts, code) }.Write(ref h);
        h.Close(Tag.Span);
    }

    /// <summary>The first cell of a row of the lists: the flag of the country (an empty place without one, so the addresses stand under one another) and the address.</summary>
    public static void Flagged(ref Html h, string? address, string? country)
    {
        h.Open(Tag.Span); h.Class("pr-addr"u8); h.Set(Attr.Title, address ?? "");
        h.Open(Tag.Span); h.Class("pr-flag"u8);
        if (country is { Length: 2 }) new Flag(country) { Width = 20, Label = CountryName(h.Texts, country) }.Write(ref h);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("pr-cut"u8); new MonoText(address ?? "").Write(ref h); h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    public static string? CountryName(TextSet texts, string code) =>
        texts.TryGet("country." + code.ToLowerInvariant(), out var words) ? System.Text.Encoding.UTF8.GetString(words) : null;

    /// <summary>The name of the country, empty when the data knows none.</summary>
    public static void Land(ref Html h, string? country)
    {
        if (country is not { Length: 2 }) return;
        h.Open(Tag.Span); h.Class("pr-cut"u8);
        if (CountryName(h.Texts, country) is { } name) h.Text(System.Net.WebUtility.HtmlDecode(name)); else h.Text(country);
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

/// <summary>One setting as a row of a card: its name, its value and what it means, and the way to the page that changes it.</summary>
internal sealed class SettingRow(string titleKey, IComponent value, string textKey, string? editHref, string editKey) : IComponent
{
    public void Write(ref Html h) => new Card(null, new RowList([new Base.Ui.ListRow(null, new T(titleKey),
        new Markup((ref Html w) =>
        {
            w.Open(Tag.Span); w.Class("pr-value"u8); value.Write(ref w); w.Close(Tag.Span);
            w.Open(Tag.Span); w.Class("muted"u8); w.T(textKey); w.Close(Tag.Span);
        }),
        editHref is null ? [] : [new LinkButton(editHref, editKey, ButtonKind.Neutral) { IconName = Ic.Edit, Mini = true }])]))
    { Flush = true }.Write(ref h);
}
