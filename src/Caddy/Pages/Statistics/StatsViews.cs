using System.Globalization;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// What the person chooses on the statistics page, in one bar: the period as a segmented choice (links), the host and the two yes-or-no choices (a plain GET form; the base's <c>FilterBar.js</c> sends it at once, without script its button does).
/// The base's <c>FilterBar</c> always has a search field, so the bar is made of its own controls here. All of it lives in the address (<see cref="StatsParams"/>).
/// </summary>
internal sealed class StatsFilters(StatsParams p, IReadOnlyList<string> hosts) : IComponent
{
    private static readonly string[] Spans = ["24h", "7d", "30d", "90d", "365d"];

    public void Write(ref Html h)
    {
        var names = new List<Choice>(hosts.Count + 2) { new("", "stats.all_hosts") };
        foreach (var host in hosts) names.Add(new Choice(host, "stats.host", null, host));
        if (p.Host is { } chosen && !hosts.Contains(chosen)) names.Add(new Choice(chosen, "stats.host", null, chosen));          // a host that has no row (yet) is still the one that was asked for
        h.Use("c/FilterBar.js");
        h.Open(Tag.Div); h.Class("cluster"u8);
        new Tabs("stats.period", [.. Spans.Select(x => new NavLink(p.Href(period: x), "stats.span." + x, x == p.Period))]).Write(ref h);
        new Form("/statistics", new Piece((ref Html w) => Choices(ref w, names))) { Get = true, Layout = "fb-stack" }.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Choices(ref Html h, List<Choice> names)
    {
        if (p.Period != StatsParams.DefaultPeriod) Hidden(ref h, BackSpans.Param, BackSpans.Name(StatsParams.SpanOf(p.Period)));
        if (p.List != StatsParams.Hosts) Hidden(ref h, "list", p.List);
        h.Open(Tag.Div); h.Class("cluster"u8);
        new FormSelect("host", "stats.host", FormState.Empty, [.. names], p.Host ?? "") { Dropdown = true, Id = "st-host", LabelInside = true }.Write(ref h);
        new FormCheck("own", "stats.count_own", FormState.Empty, p.ShowOwn).Write(ref h);
        new FormCheck("hideblocked", "stats.hide_blocked", FormState.Empty, p.HideBlocked).Write(ref h);
        h.Open(Tag.Div); h.Class("fb-actions"u8); new Button("filterbar.apply", ButtonKind.Primary) { Size = ButtonSize.FieldHigh }.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);

        static void Hidden(ref Html h, string name, string value) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); }
    }
}

/// <summary>A number as a small tag in the head of a chart card: icon, the bold number, its word and, when there is one, the change. A tag with a tone has the icon of its tone (the base's), so it takes none of its own.</summary>
internal static class ChartTag
{
    public static void Write(ref Html h, string? icon, BadgeKind kind, string number, string word, string? change = null) => Badge.Of(new Piece((ref Html w) =>
    {
        if (icon is not null) Icon.Write(ref w, icon);
        w.Open(Tag.Strong); w.Text(number); w.Close(Tag.Strong);
        w.Open(Tag.Span); w.T(word); w.Close(Tag.Span);
        if (change is not null) { w.Open(Tag.Span); w.Text(change); w.Close(Tag.Span); }
    }), kind).Write(ref h);
}

/// <summary>The top of what the statistics file says: the notices that say how much to trust it and the one card: the chart with the four numbers as small tags in its head.</summary>
internal sealed class StatsViewBody(StatsView v, ReaderLine? reader, StatsParams p) : IComponent
{
    /// <summary>Nothing counted yet (a new installation, or the owner's own requests hidden and nobody else came): one empty state in place of the chart and the lists.</summary>
    public bool Nothing => v.Totals.Requests == 0 && p.Host is null && p.Period == StatsParams.DefaultPeriod && v.Hosts.Count == 0;

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        Notices(ref h);
        if (Nothing) new EmptyState("activity", "stats.empty.title", p.HideBlocked ? "stats.empty.blocked" : p.ShowOwn ? "stats.empty.text" : "stats.empty.own").Write(ref h);
        else Chart(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The four numbers against the period before, as small tags; only the errors carry a tone (green, amber, red).</summary>
    private void Tags(ref Html h)
    {
        var t = v.Totals; var before = v.Previous;
        var x = h.Texts;
        var errors = t.Requests == 0 || t.ErrorRate < 0.02 ? BadgeKind.Ok : t.ErrorRate < 0.05 ? BadgeKind.Gone : BadgeKind.Danger;
        h.Open(Tag.Div); h.Class("cluster"u8);
        ChartTag.Write(ref h, "activity", BadgeKind.Neutral, Number(x, t.Requests), "stats.requests", Against(x, StatChange.Of(t.Requests, before?.Requests)));
        ChartTag.Write(ref h, "file", BadgeKind.Neutral, Number(x, t.PageViews), "stats.page_views", Against(x, StatChange.Of(t.PageViews, before?.PageViews)));
        ChartTag.Write(ref h, "download", BadgeKind.Neutral, Bytes(x, t.Bytes), "stats.traffic", Against(x, StatChange.Of(t.Bytes, before?.Bytes)));
        ChartTag.Write(ref h, null, errors, Share(x, t.ErrorRate), "stats.errors_short", Against(x, StatChange.OfShare(t.ErrorRate, before?.ErrorRate, badWhenUp: true)));
        h.Close(Tag.Div);

    }

    /// <summary>The change against the period before, short ("+8 %", "−4.3 pts"); null when there is nothing to compare with.</summary>
    private static string? Against(TextSet texts, StatChange c)
    {
        if (c.Kind == StatChange.None) return null;
        if (c.Kind == StatChange.New) return Name(texts, "stats.new");
        if (c.Kind == StatChange.Flat) return "±0 %";
        Span<char> b = stackalloc char[Format.BufferSize];
        var digits = new string(b[..Format.Number(b, c.Amount, StatChange.Decimals(c.Amount), texts.Format)]);
        return (c.Up ? "+" : "−") + digits + (c.Kind == StatChange.Points ? " " + Name(texts, "stats.pts") : " %");
    }

    private void Notices(ref Html h)
    {
        if (reader is { Enabled: false }) new Notice("warn", new T("stats.off")).Write(ref h);
        if (v.CondensedEarly) new Notice("warn", new T("stats.early")).Write(ref h);
        if (v.GapAt is { } gap && DateTimeOffset.TryParse(gap, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)) new Notice("info", new Say("stats.gap", ("when", When(h.Texts, when)))).Write(ref h);
        if (!p.ShowOwn && v.OwnSince is { } since && DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from) && v.Series.Count > 0 && v.Series[0].At < from)
            new Notice("info", new Say("stats.own_since", ("when", When(h.Texts, from)))).Write(ref h);
        // before the proxy marked its refusals nothing could be told apart: those requests are still among the client errors (and cannot be hidden)
        if (v.BlockedSince is { } blockedSince && DateTimeOffset.TryParse(blockedSince, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var blockedFrom) && v.Series.Count > 0 && v.Series[0].At < blockedFrom)
            new Notice("info", new Say("stats.blocked_since", ("when", When(h.Texts, blockedFrom)))).Write(ref h);
    }

    private void Chart(ref Html h)
    {
        var texts = h.Texts;
        // the layers say what they are by their tone (ok, warn, danger), not by a category colour: a server error is the app's raspberry, a client error amber
        ChartSeries[] series = [new(Name(texts, "stats.kind.ok"), Tone: "ok"), new(Name(texts, "stats.kind.redirect"), 0), new(Name(texts, "stats.kind.client"), Tone: "warn"), new(Name(texts, "stats.kind.server"), Tone: "danger"), new(Name(texts, "stats.kind.blocked"), Tone: "neutral")];
        var points = new ChartPoint[v.Series.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var s = v.Series[i];
            points[i] = new ChartPoint(StatsSpan.Label(v.Period, s.At, texts), [Math.Max(0, s.Requests - s.S3 - s.S4 - s.S5 - s.Blocked), s.S3, s.S4, s.S5, s.Blocked], StatsSpan.Title(v.Period, s.At, texts));
        }
        new Chart("st-chart", series, points) { TitleKey = v.Granularity == "day" ? "stats.per_day" : "stats.per_hour", Height = 160, Actions = new Piece((ref Html w) => Tags(ref w)) }.Write(ref h);
    }

    internal static string Name(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    internal static string Words(TextSet texts, string key, string name, string value) => Name(texts, key).Replace("{" + name + "}", value, StringComparison.Ordinal);

    internal static string Number(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Number(b, value, 0, texts.Format)]); }
    internal static string Compact(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Compact(b, value, texts.Format)]); }
    internal static string Bytes(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Bytes(b, value, texts.Format)]); }
    internal static string Share(TextSet texts, double rate) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Percent(b, rate, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]); }
    private static string When(TextSet texts, DateTimeOffset at) => StatsSpan.Title("30d", at, texts);
}

/// <summary>One of the two lists under the chart: each row has its name with its share as a bar under it, its requests, its errors (hosts) and its data or time.</summary>
internal sealed class StatsList(StatsView v, StatsParams p, string kind, IReadOnlyList<RefusedCount> refused) : IComponent
{
    /// <summary>How many hosts the list shows (the file keeps fifty; the host filter has them all): paths, slowest requests and clients are ten each by the query.</summary>
    internal const int HostRows = 25;

    /// <summary>One line of a list: its name (a host, a path with its host, an address, a block list or a country), the number that ranks it, its data and, for a host, its errors.</summary>
    private sealed record Line(string Name, string Host, long Count, long Bytes, long Errors = 0, string? Country = null);

    public void Write(ref Html h)
    {
        List<Line> rows = kind switch
        {
            StatsParams.Paths => [.. v.Paths.Select(r => new Line(r.Key, r.Host, r.Requests, r.Bytes))],
            StatsParams.Slowest => [.. v.Slowest.Select(r => new Line(r.Key, r.Host, r.Millis, r.Bytes))],
            StatsParams.Clients => [.. v.Clients.Select(r => new Line(r.Key, "", r.Requests, r.Bytes, 0, r.Country))],
            StatsParams.Refused => [.. refused.Select(r => new Line(r.Key, "", r.Requests, 0))],
            _ => [.. v.Hosts.Take(HostRows).Select(r => new Line(r.Host, r.Host, r.Requests, r.Bytes, r.Errors))],
        };
        var top = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(static r => r.Count));
        var tx = h.Texts;
        // a narrow panel shows the numbers in the row's second line without the heads of the columns: each says what it is
        var countWord = kind == StatsParams.Slowest ? " ms" : " " + StatsViewBody.Name(tx, kind == StatsParams.Refused ? "sh.refused.col.requests" : "stats.requests");
        var columns = new List<Column<Line>>
        {
            new("stats.col." + kind, (ref Html w, Line l) =>
            {
                Title(ref w, l);
                new Meter((int)(l.Count * 1000 / top), 1000) { Bare = true, LabelText = l.Name }.Write(ref w);
            }) { KeepWide = true, Link = kind is StatsParams.Clients or StatsParams.Refused ? null : (ref Html w, Line l) => { if (l.Host.Length > 0) w.Set(Attr.Href, p.Href(host: l.Host == p.Host ? null : l.Host)); } },
            new(kind == StatsParams.Slowest ? "stats.col.time" : kind == StatsParams.Refused ? "sh.refused.col.requests" : "stats.requests", (ref Html w, Line l) =>
            {
                w.Text(kind == StatsParams.Slowest ? StatsViewBody.Number(w.Texts, l.Count) + " ms" : StatsViewBody.Number(w.Texts, l.Count));
            }) { End = true, Width = ColumnWidth.Narrow, PhoneText = l => StatsViewBody.Number(tx, l.Count) + countWord },
        };
        if (kind == StatsParams.Hosts) columns.Add(new("stats.errors_short", static (ref Html w, Line l) => w.Text(StatsViewBody.Share(w.Texts, l.Count == 0 ? 0 : (double)l.Errors / l.Count))) { End = true, Width = ColumnWidth.Narrow, PhoneText = l => StatsViewBody.Share(tx, l.Count == 0 ? 0 : (double)l.Errors / l.Count) + " " + StatsViewBody.Name(tx, "stats.errors_short") });
        if (kind != StatsParams.Refused) columns.Add(new("stats.traffic", static (ref Html w, Line l) => w.Bytes(l.Bytes)) { End = true, Width = ColumnWidth.Narrow });
        new Table<Line>(rows, [.. columns], "stats.no_data")
        {
            LabelKey = "stats." + kind,
            Explorer = true,
            Key = "stats2-" + kind,
            Empty = new EmptyState(Ic.Activity, kind == StatsParams.Refused ? "sh.refused.none" : "stats.no_data"),
            Actions = kind != StatsParams.Clients ? null : static (ref Html w, Line l) => new Menu("table.row_menu", MenuItem.Link("prot.block", "/statistics/block?address=" + Uri.EscapeDataString(l.Name), Ic.Shield)).Write(ref w),
        }.Write(ref h);
        if (v.TopSource == "daily" && kind is StatsParams.Paths) new Muted("stats.top_daily").Write(ref h);
    }

    private void Title(ref Html h, Line l)
    {
        if (kind == StatsParams.Clients) { ProtectionWords.Address(ref h, l.Name, l.Country); return; }
        if (kind == StatsParams.Refused)
        {
            if (h.Texts.Has("sh.list." + l.Name)) { h.Open(Tag.Strong); h.T("sh.list." + l.Name); h.Close(Tag.Strong); return; }
            if (l.Name == Caddy.Shield.RefusalCounter.Unknown) { h.T("sh.refused.unknown"); return; }
            h.Open(Tag.Span); h.Class("line"u8);
            ProtectionWords.Country(ref h, l.Name);
            h.Open(Tag.Strong); var key = "country." + l.Name.ToLowerInvariant(); if (h.Texts.Has(key)) h.T(key); else h.Text(l.Name); h.Close(Tag.Strong);
            h.Close(Tag.Span);
            return;
        }
        // a host by its name; a path first and its host quiet behind it
        h.Open(Tag.Strong); new AddressText(l.Name).Write(ref h); h.Close(Tag.Strong);
        if (kind != StatsParams.Hosts && l.Host.Length > 0) { h.Text(" "); new Muted(new AddressText(l.Host)) { Inline = true }.Write(ref h); }
    }
}
