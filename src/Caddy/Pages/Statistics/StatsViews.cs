using System.Globalization;
using Base.Ui;
using Caddy.Live;
using Caddy.Services;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>
/// What the person chooses on the statistics page, in one row: the period (tabs, links), the host (a list with a search in a GET form that the base's <c>FilterBar.js</c> sends at once; without script its button does) and the two yes-or-no choices as switches.
/// A switch is a link (its on state is not the same as the value of its parameter, which a box of a form could not say). On a phone the host and the switches are behind the filter key, in a sheet. All of it lives in the address (<see cref="StatsParams"/>).
/// </summary>
internal sealed class StatsFilters(StatsParams p, IReadOnlyList<string> hosts) : IComponent
{
    private const string Sheet = "st-filter";
    private static readonly string[] Spans = ["24h", "7d", "30d", "90d", "365d", "all"];

    public void Write(ref Html h)
    {
        var names = new List<Choice>(hosts.Count + 2) { new("", "stats.all_hosts") };
        foreach (var host in hosts) names.Add(new Choice(host, "stats.host", null, host));
        if (p.Host is { } chosen && !hosts.Contains(chosen)) names.Add(new Choice(chosen, "stats.host", null, chosen));          // a host that has no row (yet) is still the one that was asked for
        h.Use("c/FilterBar.js");

        h.Open(Tag.Div); h.Class("st-bar"u8);
        new Tabs("stats.period", [.. Spans.Select(x => new NavLink(p.Href(period: x), "stats.span." + x, x == p.Period))]).Write(ref h);
        h.Open(Tag.Div); h.Class("st-key"u8);
        new LinkButton("#" + Sheet, "filterbar.title", ButtonKind.Tonal) { IconName = Ic.Sliders, IconOnly = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("st-choose"u8);
        Choices(ref h, names, "st-host", "fb-form", sheet: false);
        h.Close(Tag.Div);
        h.Close(Tag.Div);

        // what is chosen behind the key is said under the row (phone only), each with its way out
        var chips = new List<Chip>(3);
        if (p.Host is { } only) chips.Add(new Chip(p.Href(host: null), null, true, Text: StatsViewBody.Words(h.Texts, "stats.only_host", "host", only), IconName: Ic.X));
        if (p.ShowOwn) chips.Add(new Chip(p.Href(showOwn: false), "stats.own_counted", true, IconName: Ic.X));
        if (p.HideBlocked) chips.Add(new Chip(p.Href(hideBlocked: false), "stats.blocked_hidden", true, IconName: Ic.X));
        if (chips.Count > 0)
        {
            h.Open(Tag.Div); h.Class("st-chosen"u8);
            new Chips("filterbar.title", [.. chips]) { Wrap = true }.Write(ref h);
            h.Close(Tag.Div);
        }
        new BottomSheet(Sheet, "filterbar.title", new Markup((ref Html w) => Choices(ref w, names, "st-host-m", "fb-stack", sheet: true))).Write(ref h);
    }

    private void Choices(ref Html h, List<Choice> names, string id, string layout, bool sheet)
    {
        new Form("/statistics", new Markup((ref Html w) =>
        {
            if (p.Period != StatsParams.DefaultPeriod) Hidden(ref w, BackSpans.Param, BackSpans.Name(StatsParams.SpanOf(p.Period)));
            if (p.ShowOwn) Hidden(ref w, "own", "1");
            if (p.HideBlocked) Hidden(ref w, "hideblocked", "1");
            if (p.List != StatsParams.Lists[0]) Hidden(ref w, "list", p.List);
            new FormSelect("host", "stats.host", FormState.Empty, [.. names], p.Host ?? "") { Dropdown = true, Search = true, Id = id, LabelInside = true }.Write(ref w);
            w.Open(Tag.Div); w.Class("fb-actions"u8); new Button("stats.show", ButtonKind.Tonal) { Size = ButtonSize.FieldHigh }.Write(ref w); w.Close(Tag.Div);
        })) { Get = true, Layout = layout }.Write(ref h);
        h.Open(Tag.Div); h.Class("st-switches"u8);          // the two stay together when the row wraps
        Switch(ref h, p.Href(showOwn: !p.ShowOwn), "stats.hide_own", !p.ShowOwn, sheet);
        Switch(ref h, p.Href(hideBlocked: !p.HideBlocked), "stats.hide_blocked", p.HideBlocked, sheet);
        h.Close(Tag.Div);
    }

    private static void Hidden(ref Html h, string name, string value) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); }

    /// <summary>The base's switch (its look) as a link that switches: applies at once, works without script. In the sheet it loads the page (<c>target="_self"</c>), so the sheet is left.</summary>
    private static void Switch(ref Html h, string href, string labelKey, bool on, bool load)
    {
        h.Open(Tag.A); h.Class("switch"u8); h.Class("reverse"u8); h.Class("st-sw"u8); h.Set(Attr.Role, "switch"); h.Set(Attr.AriaChecked, on ? "true" : "false"); h.Set(Attr.Href, href); if (load) h.Set(Attr.Target, "_self");
        h.Open(Tag.Span); h.Class("sw"u8); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("switch-text"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}

/// <summary>
/// What the statistics file says, as one component for the page and the part that carries it: the card with the chart (its numbers as small tags in the head), quiet lines that say how much to trust it, and the lists: the hosts beside one of
/// pages, slowest requests, visitors and refused (on a very wide window the visitors have a card of their own).
/// </summary>
internal sealed class StatsViewBody(StatsView v, ReaderLine? reader, StatsParams p, IReadOnlyList<RefusedCount>? refused = null) : IComponent
{
    /// <summary>How many rows the list of hosts shows: as many as the lists beside it (paths, slowest requests and clients are ten each by the query), the host filter has them all.</summary>
    public const int HostRows = 10;

    private const int RefusedRows = 20;

    private bool Nothing => v.Totals.Requests == 0 && v.Hosts.Count == 0;

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8);
        var turnedAway = refused is { Count: > 0 };
        if (Nothing && !turnedAway)
        {
            // nothing counted: one sentence in place of the chart and the lists
            if (p.Host is null && p.Period == StatsParams.DefaultPeriod) new EmptyState("activity", "stats.empty.title", p.HideBlocked ? "stats.empty.blocked" : p.ShowOwn ? "stats.empty.text" : "stats.empty.own").Write(ref h);
            else new EmptyState("activity", "stats.no_data").Write(ref h);
        }
        else
        {
            if (!Nothing) Chart(ref h);
            Notes(ref h);
            Lists(ref h);
        }
        if (reader is not null) Note(ref h, new Markup((ref Html w) => WriteReaderLine(ref w, reader)));
        h.Close(Tag.Div);
    }

    private static void Note(ref Html h, IComponent words)
    {
        h.Open(Tag.Div); h.Class("st-note"u8);
        new Muted(words).Write(ref h);
        h.Close(Tag.Div);
    }

    private void Notes(ref Html h)
    {
        if (reader is { Enabled: false }) Note(ref h, new T("stats.off"));
        if (v.CondensedEarly) Note(ref h, new T("stats.early"));
        if (v.GapAt is { } gap && DateTimeOffset.TryParse(gap, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)) Note(ref h, new Say("stats.gap", ("when", When(h.Texts, when))));
        if (!p.ShowOwn && v.OwnSince is { } since && DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from) && v.Series.Count > 0 && v.Series[0].At < from)
            Note(ref h, new Say("stats.own_since", ("when", When(h.Texts, from))));
        // before the proxy marked its refusals nothing could be told apart: those requests are still among the client errors (and cannot be hidden)
        if (v.BlockedSince is { } blockedSince && DateTimeOffset.TryParse(blockedSince, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var blockedFrom) && v.Series.Count > 0 && v.Series[0].At < blockedFrom)
            Note(ref h, new Say("stats.blocked_since", ("when", When(h.Texts, blockedFrom))));
        if (v.TopSource == "daily" && p.List == "paths") Note(ref h, new T("stats.top_daily"));
    }

    /// <summary>The four numbers against the period before and the time 95 % of the requests stay under, as small tags; only the errors carry a tone.</summary>
    private void Tags(ref Html h)
    {
        var t = v.Totals; var before = v.Previous;
        var x = h.Texts;
        var errors = t.ErrorRate < 0.02 ? BadgeKind.Ok : t.ErrorRate < 0.05 ? BadgeKind.Gone : BadgeKind.Danger;
        h.Open(Tag.Div); h.Class("st-tags"u8);
        Fact(ref h, Ic.Activity, BadgeKind.Neutral, Number(x, t.Requests), "stats.requests", Against(x, StatChange.Of(t.Requests, before?.Requests)));
        Fact(ref h, "file", BadgeKind.Neutral, Number(x, t.PageViews), "stats.page_views", Against(x, StatChange.Of(t.PageViews, before?.PageViews)));
        Fact(ref h, "download", BadgeKind.Neutral, Bytes(x, t.Bytes), "stats.traffic", Against(x, StatChange.Of(t.Bytes, before?.Bytes)));
        Fact(ref h, null, errors, Share(x, t.ErrorRate), "stats.errors_short", Against(x, StatChange.OfShare(t.ErrorRate, before?.ErrorRate, badWhenUp: true)));
        if (t.P95Ms is { } ms)
        {
            h.Open(Tag.Span); h.Class("st-p95"u8);
            Badge.OfText(Words(x, "stats.p95", "ms", Number(x, ms))).Write(ref h);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
    }

    private static void Fact(ref Html h, string? icon, BadgeKind kind, string number, string word, string? change) => Badge.Of(new Markup((ref Html w) =>
    {
        if (icon is not null) Icon.Write(ref w, icon);
        w.Open(Tag.Strong); w.Text(number); w.Close(Tag.Strong);
        w.Open(Tag.Span); w.T(word); w.Close(Tag.Span);
        if (change is not null) { w.Open(Tag.Span); w.Text(change); w.Close(Tag.Span); }
    }), kind).Write(ref h);

    /// <summary>The change against the period before, short ("+8 %", "−4.3 pts"); null when there is nothing to compare with.</summary>
    private static string? Against(TextSet texts, StatChange c)
    {
        if (c.Kind == StatChange.None) return null;
        if (c.Kind == StatChange.New) return Name(texts, "stats.new");
        if (c.Kind == StatChange.Flat) return "±0";
        Span<char> b = stackalloc char[Format.BufferSize];
        var digits = new string(b[..Format.Number(b, c.Amount, StatChange.Decimals(c.Amount), texts.Format)]);
        return (c.Up ? "+" : "−") + digits + (c.Kind == StatChange.Points ? " " + Name(texts, "stats.pts") : " %");
    }

    private void Chart(ref Html h)
    {
        var texts = h.Texts;
        // the layers say what they are by their tone (ok, warn, danger), not by a category colour: a server error is the app's raspberry, a client error amber
        ChartSeries[] series = [new(Name(texts, "stats.kind.ok"), Tone: "ok"), new(Name(texts, "stats.kind.redirect"), 0), new(Name(texts, "stats.kind.client"), Tone: "warn"), new(Name(texts, "stats.kind.server"), Tone: "danger"), new(Name(texts, "stats.kind.blocked"), Tone: "neutral")];
        // a year and more is too fine day by day: the days of one week (from Monday) are added up
        var weeks = v.Granularity == "day" && v.Series.Count > 120;
        var places = new List<(DateTimeOffset At, double[] Values)>(v.Series.Count);
        foreach (var s in v.Series)
        {
            var at = weeks ? s.At.AddDays(-(((int)s.At.UtcDateTime.DayOfWeek + 6) % 7)) : s.At;
            if (places.Count == 0 || places[^1].At != at) places.Add((at, new double[5]));
            var sum = places[^1].Values;
            sum[0] += Math.Max(0, s.Requests - s.S3 - s.S4 - s.S5 - s.Blocked); sum[1] += s.S3; sum[2] += s.S4; sum[3] += s.S5; sum[4] += s.Blocked;
        }
        var points = new ChartPoint[places.Count];
        for (var i = 0; i < points.Length; i++) points[i] = new ChartPoint(StatsSpan.Label(v.Period, places[i].At, texts), places[i].Values, StatsSpan.Title(v.Period, places[i].At, texts));
        new Chart("st-chart", series, points) { TitleKey = weeks ? "stats.per_week" : v.Granularity == "day" ? "stats.per_day" : "stats.per_hour", Height = 160, Actions = new Markup((ref Html w) => Tags(ref w)) }.Write(ref h);
    }

    /// <summary>One line of a list: its name (a host, a path with its host, an address, a block list or a country), the number that ranks it, its data and, for a host, its errors.</summary>
    private sealed record Line(string Name, string Host, long Count, long Bytes, long Errors = 0, string? Country = null);

    private void Lists(ref Html h)
    {
        var canRefused = refused is not null;
        var side = p.List == "refused" && !canRefused ? "paths" : p.List;
        var third = side != "clients" && !Nothing;          // the visitors beside the two, on a very wide window only (app.css)
        h.Open(Tag.Div); h.Set(Attr.Id, "lists"); h.Class("st-lists"u8); if (third) h.Class("st-three"u8);
        Column(ref h, [new NavLink(p.Href(), "stats.hosts", true)], "hosts");
        var tabs = StatsParams.Lists.Where(l => l != "refused" || canRefused).Select(l => new NavLink(p.Href(list: l) + "#lists", "stats.side." + l, l == side)).ToArray();     // a plain link that comes back to these lists
        Column(ref h, tabs, side);
        if (third)
        {
            h.Open(Tag.Div); h.Class("st-third"u8);
            Column(ref h, [new NavLink(p.Href(), "stats.side.clients", true)], "clients");
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }

    private void Column(ref Html h, NavLink[] tabs, string kind) =>
        new TabPanel(new Tabs("stats.lists", tabs), new Markup((ref Html w) => ListOf(ref w, kind))) { Tray = false }.Write(ref h);

    private void ListOf(ref Html h, string kind)
    {
        List<Line> rows = kind switch
        {
            "paths" => [.. v.Paths.Select(r => new Line(r.Key, r.Host, r.Requests, r.Bytes))],
            "slowest" => [.. v.Slowest.Select(r => new Line(r.Key, r.Host, r.Millis, r.Bytes))],
            "clients" => [.. v.Clients.Select(r => new Line(r.Key, "", r.Requests, r.Bytes, 0, r.Country))],
            "refused" => [.. (refused ?? []).OrderByDescending(static r => r.Requests).Take(RefusedRows).Select(r => new Line(r.Key, "", r.Requests, 0))],
            _ => [.. v.Hosts.Take(HostRows).Select(r => new Line(r.Host, r.Host, r.Requests, r.Bytes, r.Errors))],
        };
        if (rows.Count == 0) { new Card(null, new Muted(kind == "refused" ? "sh.refused.none" : "stats.no_data")).Write(ref h); return; }
        var top = Math.Max(1, rows.Max(static r => r.Count));
        new Card(null, new RowList([.. rows.Select(l => Row(kind, l, top))])) { Flush = true }.Write(ref h);
        if (kind == "hosts" && v.Hosts.Count > HostRows) Note(ref h, new Say("stats.more_hosts", ("n", Number(h.Texts, v.Hosts.Count - HostRows))));
        if (kind == "refused") Note(ref h, new T("stats.refused_note"));
    }

    /// <summary>One row: the name, its numbers under it and the share as a bar over the whole width of the row, so every bar has the same length (nothing stands at the row's end but the menu of an address).</summary>
    private ListRow Row(string kind, Line l, long top) => new(null,
        new Markup((ref Html w) => Title(ref w, kind, l)),
        new Markup((ref Html w) => Numbers(ref w, kind, l)),
        kind != "clients" ? [] : [new Menu("table.row_menu", MenuItem.Link("prot.block", "/statistics/block?address=" + Uri.EscapeDataString(l.Name), Ic.Shield))])
    {
        // a press on a host chooses it above; a press on the chosen one leaves it
        Href = kind == "hosts" ? p.Href(host: l.Host == p.Host ? null : l.Host) : null,
        Current = kind == "hosts" && l.Host == p.Host,
        Extra = [new Meter((int)(l.Count * 1000 / top), 1000) { Bare = true, LabelText = l.Name }],
    };

    private void Numbers(ref Html h, string kind, Line l)
    {
        var tx = h.Texts;
        if (kind == "slowest") h.Text(Number(tx, l.Count) + " ms");
        else h.Text(Words(tx, (kind == "refused" ? "stats.n_refused" : "stats.n_requests") + (l.Count == 1 ? ".one" : ".other"), "n", Number(tx, l.Count)));
        if (kind == "hosts") h.Text(" · " + Words(tx, "stats.error_share", "n", Share(tx, l.Count == 0 ? 0 : (double)l.Errors / l.Count)));
        if (kind != "refused") { h.Text(" · "); h.Bytes(l.Bytes); }
    }

    private static void Title(ref Html h, string kind, Line l)
    {
        if (kind == "clients") { ProtectionWords.Address(ref h, l.Name, l.Country); return; }
        h.Open(Tag.Span); h.Class("st-name"u8); h.Set(Attr.Title, l.Host.Length > 0 && kind != "hosts" ? l.Name + " " + l.Host : l.Name);
        if (kind == "refused")
        {
            var key = "country." + l.Name.ToLowerInvariant();
            if (h.Texts.Has("sh.list." + l.Name)) h.T("sh.list." + l.Name);
            else if (l.Name == Caddy.Shield.RefusalCounter.Unknown) h.T("sh.refused.unknown");
            else { ProtectionWords.Country(ref h, l.Name); h.Text(" "); if (h.Texts.Has(key)) h.T(key); }
        }
        else
        {
            // a host by its name; a path first and its host quiet behind it
            new AddressText(l.Name).Write(ref h);
            if (kind != "hosts" && l.Host.Length > 0) { h.Text(" "); new Muted(new AddressText(l.Host)) { Inline = true }.Write(ref h); }
        }
        h.Close(Tag.Span);
    }

    private static void WriteReaderLine(ref Html h, ReaderLine r) =>
        h.T("stats.reader_line", [("lines", Number(h.Texts, r.Meters.Lines)), ("size", Bytes(h.Texts, r.Sizes.Total)), ("ceiling", Bytes(h.Texts, r.CeilingMegabytes * 1048576)), ("days", r.Sizes.Level1Days.ToString(CultureInfo.InvariantCulture)), ("skipped", Number(h.Texts, r.Meters.Skipped + r.Meters.Unparsed))]);

    private static string Name(TextSet texts, string key) => System.Text.Encoding.UTF8.GetString(texts.Get(key));
    internal static string Words(TextSet texts, string key, string name, string value) => Name(texts, key).Replace("{" + name + "}", value, StringComparison.Ordinal);

    internal static string Number(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Number(b, value, 0, texts.Format)]); }
    internal static string Bytes(TextSet texts, long value) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Bytes(b, value, texts.Format)]); }
    internal static string Share(TextSet texts, double rate) { Span<char> b = stackalloc char[Format.BufferSize]; return new string(b[..Format.Percent(b, rate, rate > 0 && rate < 0.1 ? 1 : 0, texts.Format)]); }
    private static string When(TextSet texts, DateTimeOffset at) => StatsSpan.Title("30d", at, texts);
}
