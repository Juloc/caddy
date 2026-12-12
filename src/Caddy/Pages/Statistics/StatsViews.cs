using System.Globalization;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// What the person chooses on the statistics page: the period (chips, each a link), the host (a list with a search, sent as a form that only asks), whether their own requests are counted (a chip that switches), and the way back from a host (a chip with a cross).
/// All of it lives in the address (<see cref="StatsParams"/>), so it works without script and a reload shows the same.
/// </summary>
internal sealed class StatsFilters(StatsParams p, IReadOnlyList<string> hosts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/StatisticsPage.css");
        h.Open(Tag.Div); h.Class("st-filters"u8);
        new WithSwipe(new SpanChooser("/statistics", StatsParams.SpanOf(p.Period), "stats.period", p.Keep())).Write(ref h);

        // the host: a list with a search (script), a form that only asks (method get): what is chosen lands in the address; the period and the choice about the owner's requests travel along
        var choices = new List<Choice>(hosts.Count + 2) { new("", "stats.all_hosts") };
        foreach (var host in hosts) choices.Add(new Choice(host, "stats.host", null, host));
        if (p.Host is { } chosen && !hosts.Contains(chosen)) choices.Add(new Choice(chosen, "stats.host", null, chosen));          // a host that has no row (yet) is still the one that was asked for
        h.Open(Tag.Form); h.Class("st-host"u8); h.Set(Attr.Method, "get"); h.Set(Attr.Action, "/statistics");
        Hidden(ref h, BackSpans.Param, BackSpans.Name(StatsParams.SpanOf(p.Period)));
        if (p.ShowOwn) Hidden(ref h, "own", "1");
        if (p.HideBlocked) Hidden(ref h, "hideblocked", "1");
        new FormSelect("host", "stats.host", FormState.Empty, [.. choices], p.Host ?? "") { Search = true }.Write(ref h);
        new Button("stats.show", ButtonKind.Tonal).Write(ref h);
        h.Close(Tag.Form);

        h.Open(Tag.Div); h.Class("st-switches"u8);
        new Chips("stats.hide_own_group", new Chip(p.Href(showOwn: !p.ShowOwn), "stats.hide_own", !p.ShowOwn, IconName: p.ShowOwn ? null : Ic.Check)).Write(ref h);
        new Chips("stats.hide_blocked_group", new Chip(p.Href(hideBlocked: !p.HideBlocked), "stats.hide_blocked", p.HideBlocked, IconName: p.HideBlocked ? Ic.Check : null)).Write(ref h);
        if (p.Host is not null)
        {
            h.Open(Tag.A); h.Class("chip"u8); h.Class("on"u8); h.Set(Attr.Href, p.Href(host: null)); h.Set(Attr.Role, "button");
            h.T("stats.only_host", "host", p.Host); Icon.Write(ref h, Ic.X);
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Hidden(ref Html h, string name, string value) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); }
}

/// <summary>The whole of what is read from the statistics file: the notices that say how much to trust it, the four numbers, the chart and the four lists. One component for the page and for the part that carries it (see <see cref="StatisticsPage"/>).</summary>
internal sealed class StatsViewBody(StatsView v, ReaderLine? reader, StatsParams p) : IComponent
{
    /// <summary>How many rows the list of hosts shows (the file keeps fifty; the host list of the filters has them all): the lists of paths, slowest requests and clients are ten each by the query.</summary>
    public const int HostRows = 15;

    public void Write(ref Html h)
    {
        h.Use("p/StatisticsPage.css");
        h.Open(Tag.Div); h.Class("st-main"u8); h.Class("stack"u8);
        Notices(ref h);
        // nothing counted yet (a new installation, or the owner's own requests hidden and nobody else came): one empty state in place of four zeros and an empty chart
        if (v.Totals.Requests == 0 && p.Host is null && p.Period == StatsParams.DefaultPeriod && v.Hosts.Count == 0)
        {
            new EmptyState("activity", "stats.empty.title", p.HideBlocked ? "stats.empty.blocked" : p.ShowOwn ? "stats.empty.text" : "stats.empty.own").Write(ref h);
            if (reader is not null) { h.Open(Tag.P); h.Class("st-reader"u8); WriteReaderLine(ref h, reader); h.Close(Tag.P); }
            h.Close(Tag.Div);
            return;
        }
        var t = v.Totals; var before = v.Previous;
        new NumberStrip("stats.title",
            new NumberBox("activity", Number(h.Texts, t.Requests), "stats.requests") { Change = Change(h.Texts, StatChange.Of(t.Requests, before?.Requests)) },
            new NumberBox("file", Number(h.Texts, t.PageViews), "stats.page_views") { Change = Change(h.Texts, StatChange.Of(t.PageViews, before?.PageViews)) },
            new NumberBox("download", Bytes(h.Texts, t.Bytes), "stats.traffic") { Change = Change(h.Texts, StatChange.Of(t.Bytes, before?.Bytes)) },
            new NumberBox("alert", Share(h.Texts, t.ErrorRate), "stats.errors_short") { Change = Change(h.Texts, StatChange.OfShare(t.ErrorRate, before?.ErrorRate, badWhenUp: true)) }).Write(ref h);
        if (t.P95Ms is { } ms) { h.Open(Tag.P); h.Class("st-note"u8); h.Text(Words(h.Texts, "stats.p95", "ms", ms.ToString(CultureInfo.InvariantCulture))); h.Close(Tag.P); }
        Chart(ref h);
        Lists(ref h);
        if (reader is not null) { h.Open(Tag.P); h.Class("st-reader"u8); WriteReaderLine(ref h, reader); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }

    /// <summary>The change against the period before as the base's box writes it: the text with its sign, the direction (an arrow and words) and the tone (more errors are bad, fewer are good).</summary>
    private static NumberChange? Change(TextSet texts, StatChange c)
    {
        if (c.Kind == StatChange.None) return null;
        var tone = c.Tone switch { "bad" => "danger", "good" => "ok", _ => "" };
        if (c.Kind == StatChange.New) return new NumberChange(Name(texts, "stats.new"), ChangeDirection.Flat, tone);
        if (c.Kind == StatChange.Flat) return new NumberChange("± 0", ChangeDirection.Flat, tone);
        Span<char> b = stackalloc char[Format.BufferSize];
        var digits = new string(b[..Format.Number(b, c.Amount, StatChange.Decimals(c.Amount), texts.Format)]);
        return new NumberChange((c.Up ? "+" : "−") + digits + (c.Kind == StatChange.Points ? " " + Name(texts, "stats.pts") : " %"), c.Up ? ChangeDirection.Up : ChangeDirection.Down, tone);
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
        new Chart("st-chart", series, points) { TitleKey = v.Granularity == "day" ? "stats.per_day" : "stats.per_hour", Height = 200 }.Write(ref h);
    }

    private void Lists(ref Html h)
    {
        var texts = h.Texts;
        h.Open(Tag.Div); h.Class("st-cols"u8);
        List("hosts", ref h, v.Hosts.Take(HostRows).Select(r => new Rank(r.Host, null, r.Requests, r.Bytes, null, null, Host: null, HostLink: r.Host)).ToList(), r => Compact(texts, r.Count));
        List("paths", ref h, v.Paths.Select(r => new Rank(r.Key, null, r.Requests, r.Bytes, null, null, r.Host, r.Host.Length > 0 ? r.Host : null)).ToList(), r => Compact(texts, r.Count));
        List("slowest", ref h, v.Slowest.Select(r => new Rank(r.Key, null, r.Millis, r.Bytes, null, null, r.Host, r.Host.Length > 0 ? r.Host : null)).ToList(), r => Number(texts, r.Count) + " ms");
        List("clients", ref h, v.Clients.Select(r => new Rank(r.Key, r.Country, r.Requests, r.Bytes, r.Key, null, null, null)).ToList(), r => Compact(texts, r.Count));
        h.Close(Tag.Div);
        if (v.TopSource == "daily") { h.Open(Tag.P); h.Class("st-note"u8); h.T("stats.top_daily"); h.Close(Tag.P); }
    }

    /// <summary>One line of a list: the name (a host, a path, an address), the number that ranks it, its traffic, the host a path belongs to and whether a click on that host filters the page.</summary>
    private readonly record struct Rank(string Name, string? Country, long Count, long Bytes, string? BlockAddress, string? Unused, string? Host, string? HostLink);

    private void List(string kind, ref Html h, List<Rank> rows, Func<Rank, string> number)
    {
        h.Open(Tag.Section); h.Class("st-colbox"u8);
        h.Open(Tag.H3); h.Class("st-coltitle"u8); h.T("stats." + kind); h.Close(Tag.H3);
        if (rows.Count == 0) { h.Open(Tag.P); h.Class("st-none"u8); h.T("stats.no_data"); h.Close(Tag.P); h.Close(Tag.Section); return; }
        var top = 1L;
        foreach (var r in rows) top = Math.Max(top, r.Count);
        h.Open(Tag.Ol); h.Class("st-rank"u8);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var active = kind == "hosts" && r.HostLink is not null && r.HostLink == p.Host;
            h.Open(Tag.Li); h.Class("st-row"u8); if (active) h.Class("on"u8);
            h.Open(Tag.Span); h.Class("st-n"u8); h.Number(i + 1); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("st-name"u8);
            if (kind == "hosts")
            {
                h.Open(Tag.A); h.Class("st-hostname"u8); h.Set(Attr.Href, p.Href(host: active ? null : r.HostLink)); h.Text(r.Name); h.Close(Tag.A);
            }
            else if (kind == "clients")
            {
                h.Open(Tag.Span); h.Class("mono"u8); h.Text(r.Name); h.Close(Tag.Span);
                if (r.Country is { Length: 2 } cc) { h.Open(Tag.Span); h.Class("st-sub"u8); h.Text(LogFeed.Flag(cc)); h.Text(" "); h.Text(cc); h.Close(Tag.Span); }
            }
            else
            {
                // a path comes with its host in front of it; a click on the host filters the page to it (a list made before the host was kept has the path only)
                h.Open(Tag.Span); h.Class("mono"u8); h.Class("st-hostpath"u8);
                if (r.HostLink is not null) { h.Open(Tag.A); h.Class("st-pathhost"u8); h.Set(Attr.Href, p.Href(host: r.HostLink)); h.Text(r.HostLink); h.Close(Tag.A); }
                h.Text(r.Name);
                h.Close(Tag.Span);
            }
            new Meter((int)(r.Count * 1000 / top), 1000) { Bare = true, LabelText = r.Name }.Write(ref h);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("st-num"u8); h.Text(number(r)); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("st-two"u8);
            if (kind == "clients" && r.BlockAddress is not null) { h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Set(Attr.Href, "/statistics/block?address=" + Uri.EscapeDataString(r.BlockAddress)); h.T("prot.block"); h.Close(Tag.A); }
            else Bytes(ref h, r.Bytes);
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ol);
        h.Close(Tag.Section);
    }

    private static void Bytes(ref Html h, long bytes) => h.Bytes(bytes);

    private static void WriteReaderLine(ref Html h, ReaderLine r) =>
        h.T("stats.reader_line", [("lines", Number(h.Texts, r.Meters.Lines)), ("size", Bytes(h.Texts, r.Sizes.Total)), ("ceiling", Bytes(h.Texts, r.CeilingMegabytes * 1048576)), ("days", r.Sizes.Level1Days.ToString(CultureInfo.InvariantCulture)), ("skipped", Number(h.Texts, r.Meters.Skipped + r.Meters.Unparsed))]);

    private static string Name(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    private static string Words(TextSet texts, string key, string name, string value) => Name(texts, key).Replace("{" + name + "}", value, StringComparison.Ordinal);

    internal static string Number(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Number(b, value, 0, texts.Format)]); }
    internal static string Compact(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Compact(b, value, texts.Format)]); }
    internal static string Bytes(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Bytes(b, value, texts.Format)]); }
    internal static string Share(TextSet texts, double rate) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Percent(b, rate, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]); }
    private static string When(TextSet texts, DateTimeOffset at) => StatsSpan.Title("30d", at, texts);
}
