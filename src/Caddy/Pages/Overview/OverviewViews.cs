using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the overview shows, as the reads answer it.</summary>
internal sealed record OverviewModel(HeadAnswer Head, OverviewData Data, TodayNumbers Today, bool CanApply);

/// <summary>The page from top to bottom. <paramref name="stream"/> names the live channel the regions follow; null for a page that follows nothing.</summary>
internal static class OverviewLayout
{
    public static void Add(PageBody page, OverviewModel m, string? stream) =>
        page.Add(new El(Tag.Div,
            new LiveRegion("head", "/overview/head", stream, new OverviewState(m.Head, m.Data, m.CanApply)),
            new PanelRow(
                (3, new LiveRegion("requests", "/overview/chart", stream, new RequestsChart(m.Today))),
                (2, new LiveRegion("tiles", "/overview/recent", stream, new RecentChanges(m.Data.Recent)))),
            // the four cards: two by two on a laptop, four in a row on a big screen, one under the other on a phone (a region takes no box of its own, so the cards are the grid's cells)
            new PanelGrid(
                new LiveRegion("requests", "/overview/requests", stream, new RequestsCard(m.Today)),
                new LiveRegion("tiles", "/overview/tiles", stream, new DataCards(m.Data)))).Class("stack").Class("l"));
}

/// <summary>
/// The state under the heading as one line over the whole width (<see cref="OverviewStateLine"/>). Under it, only when something needs the person, the rows of what does.
/// </summary>
internal sealed class OverviewState(HeadAnswer head, OverviewData data, bool canApply) : IComponent
{
    public void Write(ref Html h)
    {
        if (OverviewStateLine.Of(head, data, canApply) is not { } line) return;
        var state = Notice.State(line.Kind, line.Title, line.Detail, line.Action);
        // the second step of a state stands under the line, never in it: the line has one button
        if (line.Second is { } second) new El(Tag.Div, state, new El(Tag.Div, second).Class("cluster")).Class("stack").Write(ref h);
        else state.Write(ref h);

        if (AttentionTray.Of(head.Down, data) is { Count: > 0 } rows) new AttentionTray(rows).Write(ref h);
        if (head.Down.Count > AttentionTray.MaxRoutes) new El(Tag.Div, new LinkButton("/routes?f=down", "ov.attn.all", ButtonKind.Tonal) { IconName = Ic.Right }).Class("cluster").Write(ref h);
    }
}

internal enum AttentionKind { Route, Certificate, Address }

/// <summary>One thing that needs the person: what it is about, the second fact (target, date, address), since or until when, and where it leads.</summary>
internal sealed record Attention(AttentionKind Kind, string Title, string Detail, DateTimeOffset? When, string Href, string State = "");

/// <summary>The rows of what needs the person: a route that does not answer, a certificate that runs out, a DDNS job that failed. Each with its tag and its buttons, the first on the page.</summary>
internal sealed class AttentionTray(IReadOnlyList<Attention> rows) : IComponent
{
    /// <summary>At most so many routes are rows of their own; the rest is behind the list of routes that do not answer (the page keeps its size).</summary>
    public const int MaxRoutes = 6, MaxOther = 4;

    public static IReadOnlyList<Attention> Of(IReadOnlyList<DownRoute> down, OverviewData data)
    {
        var rows = new List<Attention>();
        foreach (var d in down.Take(MaxRoutes)) rows.Add(new(AttentionKind.Route, d.Host, d.Target, d.Since, "/routes/" + d.Id.ToString("D")));
        foreach (var c in data.CertsSoon.Take(MaxOther)) rows.Add(new(AttentionKind.Certificate, c.Subject, "", c.NotAfter, "/certificates", c.State));
        foreach (var j in data.Jobs.Where(static j => OverviewData.InTrouble(j.State)).Take(MaxOther))
            rows.Add(new(AttentionKind.Address, j.FullName, j.LastValue ?? "", j.LastRunAt, "/domains/" + j.DomainId.ToString("D") + "/ddns", j.State));
        return rows;
    }

    private static readonly Column<Attention>[] Columns =
    [
        new("ov.attn.what", static (ref Html h, Attention a) => What(ref h, a)) { KeepWide = true },
        new("ov.attn.since", static (ref Html h, Attention a) =>
        {
            if (a.When is not { } at) return;
            if (a.Kind == AttentionKind.Certificate) h.On(at); else h.Ago(at);
        }) { Width = ColumnWidth.Medium },
        new("ov.attn.state", static (ref Html h, Attention a) => State(ref h, a)),
        new("ov.attn.act", static (ref Html h, Attention a) => Buttons(ref h, a)) { OwnLine = true, End = true },
    ];

    /// <summary>A table with a button per row on a wide screen; on a phone raised rows that are the link themselves, so the list stays short.</summary>
    public void Write(ref Html h)
    {
        new OnlyWide(new Table<Attention>(rows, Columns, "ov.attn.none") { Explorer = true, LabelKey = "ov.attn.what" }).Write(ref h);
        new OnlyPhone(new RowWell("ov.attn.what", [.. rows.Select(Phone)])).Write(ref h);
    }

    private static ListRow Phone(Attention a) => new(Tile(a), new El(Tag.Span, new Text(a.Title)).Set(Attr.Title, a.Title),
        new Piece((ref Html h) =>
        {
            if (a.Kind != AttentionKind.Certificate && a.When is { } at) h.Ago(at); else Fact(a).Write(ref h);      // the target is on the page of the route
        }),
        new Piece((ref Html h) => State(ref h, a))) { Href = a.Href };

    private static void Buttons(ref Html h, Attention a) =>
        new El(Tag.Div,
            new LinkButton(a.Href, a.Kind == AttentionKind.Route ? "ov.attn.route" : "ov.attn.view", ButtonKind.Tonal) { IconName = Ic.Right }).Class("cluster").Write(ref h);

    private static void What(ref Html h, Attention a) => Named.Write(ref h, Tile(a), a.Title, Fact(a));

    private static Lead Tile(Attention a) => a.Kind switch { AttentionKind.Route => new(Ic.Globe, "d"), AttentionKind.Certificate => new(Ic.Lock, "f"), _ => new(Ic.Refresh, "d") };

    private static IComponent Fact(Attention a) => a.Kind switch
    {
        AttentionKind.Route => new Say("ov.attn.target", ("target", a.Detail)),
        AttentionKind.Certificate => new T("ov.attn.cert"),
        _ => new Say("ov.attn.ddns", ("ip", a.Detail.Length > 0 ? a.Detail : "–")),
    };

    private static void State(ref Html h, Attention a)
    {
        switch (a.Kind)
        {
            case AttentionKind.Route: StateTag.Write(ref h, "blocked", "ov.attn.down", icon: Ic.XCircle, even: false); break;
            case AttentionKind.Certificate:
                if (a.State == CertificateRules.Expired || a.When is not { } until) { StateTag.Write(ref h, "blocked", "ov.cert.expired", icon: Ic.XCircle, even: false); break; }
                var days = (int)Math.Max(0, Math.Floor((until - h.Context.Now).TotalDays));
                if (days == 0) StateTag.Write(ref h, "warn", "ov.attn.today", even: false);
                else StateTag.Write(ref h, "warn", text: RevisionWords.Plural(h.Texts, "ov.days_left", days), even: false);
                break;
            default: StateTag.Write(ref h, "blocked", "ov.addr.bad", icon: Ic.XCircle, even: false); break;
        }
    }
}

/// <summary>The title cell of a table row on the overview: the icon tile, the name in bold and a second line under it. Both lines end in dots rather than break; the whole name is the tooltip.</summary>
internal static class Named
{
    public static void Write(ref Html h, Lead lead, string name, IComponent sub) =>
        new El(Tag.Div,
            lead,
            new El(Tag.Div,
                new El(Tag.Span, new Text(name)).Class("rn"),
                new El(Tag.Span, sub).Class("rm")).Class("g").Set(Attr.Title, name)).Class("line").Write(ref h);
}
