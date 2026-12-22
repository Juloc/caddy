using System.Globalization;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>What the person chooses on the statistics page, in one bar: the period, the host, whether their own requests count and whether the blocked ones are left out. All of it lives in the address (<see cref="StatsParams"/>), so it works without script.</summary>
internal sealed class StatsFilters(StatsParams p, IReadOnlyList<string> hosts) : IComponent
{
    public void Write(ref Html h)
    {
        var spans = StatsParams.Periods.Select(x => new Choice(BackSpans.Name(StatsParams.SpanOf(x)), "stats.p." + x)).ToArray();
        var names = new List<Choice>(hosts.Count + 2) { new("", "stats.all_hosts") };
        foreach (var host in hosts) names.Add(new Choice(host, "stats.host", null, host));
        if (p.Host is { } chosen && !hosts.Contains(chosen)) names.Add(new Choice(chosen, "stats.host", null, chosen));          // a host that has no row (yet) is still the one that was asked for
        var first = BackSpans.Name(StatsParams.SpanOf(StatsParams.DefaultPeriod));
        new FilterBar("stats.period", "/statistics",
        [
            FilterItem.Select(BackSpans.Param, "stats.period", spans, BackSpans.Name(StatsParams.SpanOf(p.Period)), first),
            FilterItem.Select("host", "stats.host", [.. names], p.Host ?? ""),
            FilterItem.Toggle("own", "stats.count_own", p.ShowOwn),
            FilterItem.Toggle("hideblocked", "stats.hide_blocked", p.HideBlocked),
        ]) { Keep = p.List == StatsParams.Hosts ? [] : [("list", p.List)] }.Write(ref h);
    }
}

/// <summary>The whole of what is read from the statistics file: the notices that say how much to trust it, the four numbers, the chart and the four lists. One component for the page and for the part that carries it (see <see cref="StatisticsPage"/>).</summary>
internal sealed class StatsViewBody(StatsView v, ReaderLine? reader, StatsParams p) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        Notices(ref h);
        // nothing counted yet (a new installation, or the owner's own requests hidden and nobody else came): one empty state in place of four zeros and an empty chart
        if (v.Totals.Requests == 0 && p.Host is null && p.Period == StatsParams.DefaultPeriod && v.Hosts.Count == 0)
        {
            new EmptyState("activity", "stats.empty.title", p.HideBlocked ? "stats.empty.blocked" : p.ShowOwn ? "stats.empty.text" : "stats.empty.own").Write(ref h);
            h.Close(Tag.Div);
            return;
        }
        var t = v.Totals; var before = v.Previous;
        var x = h.Texts;
        // four numbers in plain words: how much, how much went wrong, how fast, how much data, each with what it was before in a sentence
        // tiles in colours (the owner): green, amber or red say at once whether errors and answer time are good; the amount and the data are blue and violet, they are neither good nor bad
        var errorTone = t.Requests == 0 ? "ok" : t.ErrorRate < 0.02 ? "ok" : t.ErrorRate < 0.05 ? "warn" : "danger";
        var speedTone = t.P95Ms switch { null => "info", <= 500 => "ok", <= 1500 => "warn", _ => "danger" };
        var strip = new NumberStrip("stats.title",
            new NumberBox("activity", Number(x, t.Requests), "stats.requests") { Tone = "info", Sub = Against(x, StatChange.Of(t.Requests, before?.Requests)) },
            new NumberBox("alert", Share(x, t.ErrorRate), "stats.errors_long") { Tone = errorTone, Sub = Name(x, "stats.verdict.errors." + errorTone) },
            new NumberBox("clock", t.P95Ms is { } ms ? Number(x, ms) + " ms" : "–", "stats.speed") { Tone = speedTone, Sub = t.P95Ms is null ? null : Name(x, "stats.verdict.speed." + speedTone) },
            new NumberBox("download", Bytes(x, t.Bytes), "stats.traffic_long") { Tone = "accent", Sub = Against(x, StatChange.Of(t.Bytes, before?.Bytes)) }) { Many = true };
        // tiles and a small chart side by side at the top, the list below takes the rest of the screen (the owner, 22 Dec)
        new PanelRow((2, strip), (3, new Piece((ref Html w) => Chart(ref w)))).Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The change against the period before as a sentence ("23 % less than before"); null when there is nothing to compare with.</summary>
    private static string? Against(TextSet texts, StatChange c)
    {
        if (c.Kind is StatChange.None or StatChange.New) return null;
        if (c.Kind == StatChange.Flat) return Name(texts, "stats.vs.same");
        Span<char> b = stackalloc char[Format.BufferSize];
        var digits = new string(b[..Format.Number(b, c.Amount, StatChange.Decimals(c.Amount), texts.Format)]);
        return Words(texts, c.Up ? "stats.vs.more" : "stats.vs.less", "v", digits + (c.Kind == StatChange.Points ? " " + Name(texts, "stats.pts") : " %"));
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
        new Chart("st-chart", series, points) { TitleKey = v.Granularity == "day" ? "stats.per_day" : "stats.per_hour", Height = 100 }.Write(ref h);
    }

    internal static string Name(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    internal static string Words(TextSet texts, string key, string name, string value) => Name(texts, key).Replace("{" + name + "}", value, StringComparison.Ordinal);

    internal static string Number(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Number(b, value, 0, texts.Format)]); }
    internal static string Compact(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Compact(b, value, texts.Format)]); }
    internal static string Bytes(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Bytes(b, value, texts.Format)]); }
    internal static string Share(TextSet texts, double rate) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Percent(b, rate, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]); }
    private static string When(TextSet texts, DateTimeOffset at) => StatsSpan.Title("30d", at, texts);
}

/// <summary>The list under the chart: one at a time over the whole width (see <see cref="StatisticsListPart"/>).</summary>
internal sealed class StatsList(StatsView? v, StatsParams p, IReadOnlyList<RefusedCount> refused) : IComponent
{
    /// <summary>How many hosts the list shows (the file keeps fifty; the host filter has them all): paths, slowest requests and clients are ten each by the query.</summary>
    private const int HostRows = 25;

    /// <summary>One line of the list that is open: its name (a host, a path with its host, an address, a block list or a country), the number that ranks it, its data and, for a host, its errors.</summary>
    private sealed record Line(string Name, string Host, long Count, long Bytes, long Errors = 0, string? Country = null);

    /// <summary>One list at a time, over the whole width in the table of the app: a click on a host shows only this host everywhere on the page.</summary>
    public void Write(ref Html h)
    {
        var kind = p.List;
        List<Line> rows = kind switch
        {
            StatsParams.Paths => [.. v!.Paths.Select(r => new Line(r.Key, r.Host, r.Requests, r.Bytes))],
            StatsParams.Slowest => [.. v!.Slowest.Select(r => new Line(r.Key, r.Host, r.Millis, r.Bytes))],
            StatsParams.Clients => [.. v!.Clients.Select(r => new Line(r.Key, "", r.Requests, r.Bytes, 0, r.Country))],
            StatsParams.Refused => [.. refused.Select(r => new Line(r.Key, "", r.Requests, 0))],
            _ => [.. v!.Hosts.Take(HostRows).Select(r => new Line(r.Host, r.Host, r.Requests, r.Bytes, r.Errors))],
        };
        var top = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(static r => r.Count));
        // a phone (or a narrow panel) shows the numbers in the row's second line without the heads of the columns: each says what it is ("228 requests · 2.6 % errors · 625 kB")
        var tx = h.Texts;
        var countWord = kind == StatsParams.Slowest ? "" : " " + StatsViewBody.Name(tx, "stats.requests");
        var columns = new List<Column<Line>>
        {
            new("stats.col." + kind, (ref Html w, Line l) => Title(ref w, l)) { Wrap = true, KeepWide = true, Link = kind is StatsParams.Clients or StatsParams.Refused ? null : (ref Html w, Line l) => { if (l.Host.Length > 0) w.Set(Attr.Href, p.Href(host: l.Host == p.Host ? null : l.Host) + "#list"); } },
            new(kind == StatsParams.Slowest ? "stats.col.time" : kind == StatsParams.Refused ? "sh.refused.col.requests" : "stats.requests", (ref Html w, Line l) =>
            {
                w.Text(kind == StatsParams.Slowest ? StatsViewBody.Number(w.Texts, l.Count) + " ms" : StatsViewBody.Number(w.Texts, l.Count));
            }) { Width = ColumnWidth.Narrow, PhoneText = l => (kind == StatsParams.Slowest ? StatsViewBody.Number(tx, l.Count) + " ms" : StatsViewBody.Number(tx, l.Count)) + countWord },
            new("stats.col.share", (ref Html w, Line l) => new Meter((int)(l.Count * 1000 / top), 1000) { Bare = true, LabelText = l.Name }.Write(ref w)) { PhoneHide = true, From = ColumnFrom.M },
        };
        if (kind == StatsParams.Hosts) columns.Add(new("stats.errors_short", static (ref Html w, Line l) => w.Text(StatsViewBody.Share(w.Texts, l.Count == 0 ? 0 : (double)l.Errors / l.Count))) { Width = ColumnWidth.Narrow, PhoneText = l => StatsViewBody.Share(tx, l.Count == 0 ? 0 : (double)l.Errors / l.Count) + " " + StatsViewBody.Name(tx, "stats.errors_short") });
        if (kind != StatsParams.Refused) columns.Add(new("stats.traffic", static (ref Html w, Line l) => w.Bytes(l.Bytes)) { Width = ColumnWidth.Narrow });
        new Table<Line>(rows, [.. columns], "stats.no_data")
        {
            LabelKey = "stats." + kind,
            Explorer = true,
            Key = "stats-" + kind,
            Empty = new EmptyState(Ic.Activity, kind == StatsParams.Refused ? "sh.refused.none" : "stats.no_data"),
            Actions = kind != StatsParams.Clients ? null : static (ref Html w, Line l) => new Menu("table.row_menu", MenuItem.Link("prot.block", "/statistics/block?address=" + Uri.EscapeDataString(l.Name), Ic.Shield)).Write(ref w),
        }.Write(ref h);
        if (v?.TopSource == "daily" && kind is StatsParams.Paths) new Muted("stats.top_daily").Write(ref h);
    }

    private void Title(ref Html h, Line l)
    {
        if (p.List == StatsParams.Clients) { ProtectionWords.Address(ref h, l.Name, l.Country); return; }
        if (p.List == StatsParams.Refused)
        {
            if (h.Texts.Has("sh.list." + l.Name)) { h.Open(Tag.Strong); h.T("sh.list." + l.Name); h.Close(Tag.Strong); return; }
            if (l.Name == Caddy.Shield.RefusalCounter.Unknown) { h.T("sh.refused.unknown"); return; }
            h.Open(Tag.Span); h.Class("line"u8);
            ProtectionWords.Country(ref h, l.Name);
            h.Open(Tag.Strong); var key = "country." + l.Name.ToLowerInvariant(); if (h.Texts.Has(key)) h.T(key); else h.Text(l.Name); h.Close(Tag.Strong);
            h.Close(Tag.Span);
            return;
        }
        h.Open(Tag.Strong); new AddressText(l.Host.Length > 0 ? l.Host : l.Name).Write(ref h); h.Close(Tag.Strong);
        if (p.List != StatsParams.Hosts && l.Host.Length > 0) new Muted(new AddressText(l.Name)) { Inline = true }.Write(ref h);
    }
}
