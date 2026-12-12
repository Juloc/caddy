using System.Globalization;
using Base.Ui;
using Caddy.Protection;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>Links the stylesheet of the protection pages (tokens only, COLOR-01); a component that writes nothing else.</summary>
internal sealed class ProtectionStyle : IComponent
{
    public void Write(ref Html h) => h.Use("p/Protection.css");
}

/// <summary>What every protection page shares: the heading and the tabs, one page for each (a tab is a link, so each costs its own read and works without script). The block lists and the countries are two of them, as 0.x had them under one tab.</summary>
internal static class ProtectionFrame
{
    public const string Blocks = "blocks", Suggestions = "suggestions", Events = "events", Rules = "rules", Lists = "lists", Countries = "countries", Exceptions = "exceptions", SignIns = "signins";

    public static void Add(PageBody page, string tab)
    {
        page.Title("nav.protection");
        page.Add(new ProtectionStyle());
        page.Add(new Tabs("nav.protection",
            new NavLink("/protection", "pr.tab.blocks", tab == Blocks),
            new NavLink("/protection/suggestions", "pr.tab.suggest", tab == Suggestions),
            new NavLink("/protection/events", "pr.tab.events", tab == Events),
            new NavLink("/protection/rules", "pr.tab.rules", tab == Rules),
            new NavLink("/protection/lists", "pr.tab.block_lists", tab == Lists),
            new NavLink("/protection/countries", "pr.tab.countries", tab == Countries),
            new NavLink("/protection/exceptions", "pr.tab.exceptions", tab == Exceptions),
            new NavLink("/protection/signins", "pr.tab.signins", tab == SignIns)));
    }
}

internal static class ProtectionWords
{
    public static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The flag of a country from its ISO code (regional indicator letters, no image).</summary>
    public static string Flag(string code) => code.Length == 2 && code.All(char.IsAsciiLetterUpper) ? char.ConvertFromUtf32(0x1F1A5 + code[0]) + char.ConvertFromUtf32(0x1F1A5 + code[1]) : "";

    /// <summary>An address, monospace, with the flag and the code of its country when the data knows one (the name is its title).</summary>
    public static void Address(ref Html h, string? address, string? country)
    {
        h.Open(Tag.Span); h.Class("pr-addr-cell"u8);
        h.Open(Tag.Span); h.Class("mono"u8); h.Class("pr-addr"u8); h.Text(address ?? ""); h.Close(Tag.Span);
        if (country is { Length: 2 }) Country(ref h, country);
        h.Close(Tag.Span);
    }

    public static void Country(ref Html h, string code)
    {
        h.Open(Tag.Span); h.Class("sh-flag"u8);
        var key = "country." + code.ToLowerInvariant();
        if (h.Texts.Has(key)) h.AttrT(Attr.Title, key);
        h.Open(Tag.Span); h.Class("sh-flag-icon"u8); h.Set(Attr.AriaHidden, "true"); h.Text(Flag(code)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("sh-flag-code"u8); h.Text(code); h.Close(Tag.Span);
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

/// <summary>The four numbers over the list of blocks: the blocks in force, the refused requests of the span (blocked, over the rate limit) and the open suggestions; the span is in the address.</summary>
internal static class ProtectionHeadView
{
    /// <summary>The spans of the head: today (the UTC calendar day, the chart is per hour) and the last 7, 30 and 90 days (the guard keeps 90), the base's chooser with that subset.</summary>
    public static readonly BackSpan[] Offered = [BackSpan.Today, BackSpan.Week, BackSpan.Month, BackSpan.Quarter];

    public static IComponent Spans(string path, string current) => new WithSwipe(new SpanChooser(path, BackSpans.FromQuery(current, BackSpan.Today, Offered), "stats.period") { Spans = Offered });

    public static IComponent Numbers(ProtectionHead head) => new NumberStrip("pr.numbers",
        new NumberBox("lock", head.ActiveBlocks, "pr.n.active"),
        new NumberBox("x-circle", head.Blocked, "pr.n.blocked"),
        new NumberBox("bolt", head.Limited, "pr.n.limited"),
        new NumberBox("alert", head.Suggestions, "pr.n.suggest", "/protection/suggestions"));

    public static string ChartAddress(string span) => span == "today" ? "/protection/chart" : "/protection/chart?" + BackSpans.Param + "=" + span;

    /// <summary>The place of the chart: a box of a fixed height that the part replaces; the part is a chart, whose look and script the page links itself (the part brings none with it).</summary>
    public static Deferred Chart(string span) => new(ChartAddress(span), 280, 280) { Uses = ["c/Chart.js"] };
}
