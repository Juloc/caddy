using System.Globalization;
using Base.Ui;
using Caddy.Live;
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
                (2, new LiveRegion("requests", "/overview/chart", stream, new RequestsChart(m.Today))),
                (1, new LiveRegion("tiles", "/overview/recent", stream, new RecentChanges(m.Data.Recent)))),
            // the four cards: two by two on a wide screen (a region takes no box of its own, so the cards are the grid's cells), one under the other on a phone
            new El(Tag.Div,
                new LiveRegion("requests", "/overview/requests", stream, new RequestsCard(m.Today)),
                new LiveRegion("tiles", "/overview/tiles", stream, new DataCards(m.Data))).Class("page").Class("columns")).Class("stack").Class("l"));
}

/// <summary>
/// The state at the top: a round icon in the colour of the state, the words ("everything is running", "2 routes do not answer"), one line of facts, the tags and the step that belongs to it. Under it, only when something needs the person, the rows of what does.
/// </summary>
internal sealed class OverviewState(HeadAnswer head, OverviewData data, bool canApply) : IComponent
{
    public void Write(ref Html h)
    {
        if (head.View is not { } view) return;
        var s = view.Status;
        var down = head.Down.Count;
        var expiring = s.Certificates.Warning + s.Certificates.Critical;
        var fault = !s.Reachable || s.Banner is "failed" or "unknown" or "empty";
        string tone, icon;
        if (fault) { tone = "d"; icon = Ic.Alert; }
        else if (down > 0) { tone = "d"; icon = Ic.XCircle; }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind) { tone = "f"; icon = Ic.Refresh; }
        else if (expiring > 0) { tone = "f"; icon = Ic.Clock; }
        else if (s.LiveRevisionId is null && view.Routes == 0) { tone = ""; icon = Ic.Spark; }
        else { tone = "c"; icon = Ic.CheckCircle; }

        var title = new Piece((ref Html w) => Title(ref w, view, down, expiring));
        var sub = new El(Tag.Span, new Piece((ref Html w) => Sub(ref w, view, down))).Class("rm");
        var tags = new List<IComponent>();
        if (head.Probed > 0)
            tags.Add(Badge.Of(new Say("ov.tag.reach", ("ok", (head.Probed - down).ToString(CultureInfo.InvariantCulture)), ("all", head.Probed.ToString(CultureInfo.InvariantCulture))), down == 0 ? BadgeKind.Ok : BadgeKind.Danger));
        if (expiring > 0) tags.Add(Badge.Of(new Piece((ref Html w) => w.Plural("ov.expiring", expiring)), BadgeKind.Gone));
        else if (data.CertsDelivered > 0) tags.Add(Badge.Of(new Piece((ref Html w) => w.Plural("ov.tag.certs", data.CertsDelivered)), BadgeKind.Ok));
        if (data.Jobs.FirstOrDefault(j => j.LastValue is { Length: > 0 }) is { LastValue: { } ip } job)
            tags.Add(Badge.OfText(ip, OverviewData.InTrouble(job.State) ? BadgeKind.Gone : BadgeKind.Info));
        Actions(tags, s);

        var parts = new List<IComponent> { new BigHeader(icon, tone, title, sub) };
        if (tags.Count > 0) parts.Add(new El(Tag.Div, [.. tags]).Class("cluster"));
        if (AttentionTray.Of(head.Down, data) is { Count: > 0 } rows) parts.Add(new AttentionTray(rows));
        if (down > AttentionTray.MaxRoutes)
            parts.Add(new El(Tag.Div, new LinkButton("/routes?f=down", "ov.attn.all", ButtonKind.Tonal) { IconName = Ic.Right }).Class("cluster"));
        new El(Tag.Div, [.. parts]).Class("stack").Write(ref h);
    }

    private static void Title(ref Html h, ProxyLiveView view, int down, int expiring)
    {
        var s = view.Status;
        if (!s.Reachable) h.T("ov.fault");
        else if (s.Banner == "failed") h.T("ov.failed");
        else if (s.Banner == "unknown") h.T("ov.unknown");
        else if (s.Banner == "empty") h.T("ov.empty");
        else if (down > 0) h.Plural("ov.down", down);
        else if (s.PendingChanges > 0) h.Plural("ov.pending", s.PendingChanges);
        else if (s.Drift) h.T("ov.drift");
        else if (s.ConfigBehind) h.T("ov.config_behind");
        else if (expiring > 0) h.Plural("ov.expiring", expiring);
        else if (s.LiveRevisionId is null && view.Routes == 0) h.T("ov.ready");
        else h.T("ov.ok");
    }

    /// <summary>One line of facts (it ends in dots rather than break).</summary>
    private static void Sub(ref Html h, ProxyLiveView view, int down)
    {
        var s = view.Status;
        if (!s.Reachable || s.Banner is "failed" or "unknown") { if (s.AppliedAt is { } good) h.T("ov.last_good", "time", RevisionFeed.Time(h.Texts, good)); return; }
        if (s.Banner == "empty") { h.T("ov.empty.sub"); return; }
        if (s.ConfigBehind && s.PendingChanges == 0 && !s.Drift) { h.T("ov.config_behind.sub"); return; }
        if (s.LiveRevisionId is null && view.Routes == 0 && s.PendingChanges == 0) { h.T("ov.no_route"); return; }
        if (down > 0 && s.PendingChanges > 0) { h.Plural("ov.pending", s.PendingChanges); h.Text(" · "); }     // the title says the routes, the line says what waits
        h.Plural("ov.routes", view.Routes);
        h.Text(" · "); h.Plural("ov.domains", view.Domains);
        if (s.AppliedAt is { } at) { h.Text(" · "); h.Ago(at); }
    }

    /// <summary>The one step of the state that has no row of its own below (a fault, an empty proxy, changes that wait).</summary>
    private void Actions(List<IComponent> into, ProxyStatus s)
    {
        if (!s.Reachable || s.Banner is "failed" or "unknown")
        {
            into.Add(new PostButton("/overview/recheck", "ov.recheck") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Refresh });
            if (s.LiveRevisionId is { } live && canApply) into.Add(new LinkButton("/apply/back/" + live.ToString("D"), "ov.rollback", ButtonKind.Tonal));
        }
        else if (s.Banner == "empty") { if (canApply) into.Add(new LinkButton("/apply", "ov.restore", ButtonKind.Primary) { IconName = Ic.Check }); }
        else if (s.PendingChanges > 0 || s.Drift || s.ConfigBehind) { if (canApply) into.Add(new LinkButton("/apply", "ov.apply", ButtonKind.Primary) { IconName = Ic.Check }); }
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
        }) { Width = ColumnWidth.Narrow },
        new("ov.attn.state", static (ref Html h, Attention a) => State(ref h, a)) { Width = ColumnWidth.Medium },
        new("ov.attn.act", static (ref Html h, Attention a) => Buttons(ref h, a)) { OwnLine = true, End = true },
    ];

    public void Write(ref Html h) => new Table<Attention>(rows, Columns, "ov.attn.none")
    {
        Explorer = true,
        LabelKey = "ov.attn.what",
    }.Write(ref h);

    private static void Buttons(ref Html h, Attention a) =>
        new El(Tag.Div,
            a.Kind == AttentionKind.Route ? new PostButton("/overview/recheck", "ov.recheck") { Kind = ButtonKind.Tonal, IconName = Ic.Refresh } : new Piece(static (ref Html w) => { }),
            new LinkButton(a.Href, a.Kind == AttentionKind.Route ? "ov.attn.route" : "ov.attn.view", ButtonKind.Tonal) { IconName = Ic.Right }).Class("cluster").Write(ref h);

    private static void What(ref Html h, Attention a)
    {
        var (icon, tone) = a.Kind switch { AttentionKind.Route => (Ic.Globe, "d"), AttentionKind.Certificate => (Ic.Lock, "f"), _ => (Ic.Refresh, "d") };
        IComponent sub = a.Kind switch
        {
            AttentionKind.Route => new Say("ov.attn.target", ("target", a.Detail)),
            AttentionKind.Certificate => new T("ov.attn.cert"),
            _ => new Say("ov.attn.ddns", ("ip", a.Detail.Length > 0 ? a.Detail : "–")),
        };
        Named.Write(ref h, icon, tone, a.Title, sub);
    }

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
            default: StateTag.Write(ref h, "blocked", "ddns.state." + a.State, icon: Ic.Alert, even: false); break;
        }
    }
}

/// <summary>The title cell of a table row on the overview: the icon tile, the name in bold and a second line under it. Both lines end in dots rather than break; the whole name is the tooltip.</summary>
internal static class Named
{
    public static void Write(ref Html h, string icon, string tone, string name, IComponent sub) =>
        new El(Tag.Div,
            new Lead(icon, tone),
            new El(Tag.Div,
                new El(Tag.Span, new Text(name)).Class("rn"),
                new El(Tag.Span, sub).Class("rm")).Class("g").Set(Attr.Title, name)).Class("line").Write(ref h);
}
