using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>
/// The routes of a domain, as a short list: the host (with its path), what the route does and whether it is active, fifty to a page. The routes themselves are made and changed on the pages of Routes; this tab only shows them next to the DNS and the certificates of the
/// same domain and leads there.
/// </summary>
[Page("/domains/{id:guid}/routes", "proxy.read")]
public sealed class DomainRoutesPage(ReadDomainRoutes read) : Page
{
    private DomainRoutes _data = null!;
    private bool _canEdit, _canRoute;

    private static readonly Column<RouteData>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteData r) => Host(ref h, r)) { Link = static (ref Html h, RouteData r) => h.SetUrl(Attr.Href, "/routes/", r.Id) },
        new("rt.col.target", static (ref Html h, RouteData r) => Target(ref h, r)),
        new("dp.col.state", static (ref Html h, RouteData r) => State(ref h, r)),
    ];

    private DomainData _domain = null!;

    private static void Host(ref Html h, RouteData r) { h.Open(Tag.Strong); h.Text(r.Label.Length == 0 ? "@" : r.Label); h.Close(Tag.Strong); if (r.PathPrefix != "/") { h.Text(" "); h.Open(Tag.Span); h.Class("mono"u8); h.Class("muted"u8); h.Text(r.PathPrefix); h.Close(Tag.Span); } }

    /// <summary>What a route does in one line: where it passes on to, where it redirects, or that it answers itself.</summary>
    private static void Target(ref Html h, RouteData r)
    {
        h.Open(Tag.Span); h.Class("rt-target"u8);
        switch (r.Kind)
        {
            case RouteKinds.Proxy: h.Text(r.UpstreamHost ?? ""); h.Text(":"); h.Text((r.UpstreamPort ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            case RouteKinds.Redirect: h.Text(r.RedirectPermanent ? "301 → " : "302 → "); h.Text(r.RedirectTarget ?? ""); break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
        h.Close(Tag.Span);
    }

    private static void State(ref Html h, RouteData r)
    {
        h.Open(Tag.Span); h.Class("dm-state"u8);     // the badge and the lock stay on one line
        Badge.Write(ref h, r.Enabled ? "rt.active" : "route.filter.off", r.Enabled ? "ok" : "");
        if (r.Protected) { h.Open(Tag.Span); h.Class("dm-lock"u8); h.AttrT(Attr.Title, "rt.mark.login"); h.AttrT(Attr.AriaLabel, "rt.mark.login"); h.Set(Attr.Role, "img"); Icon.Write(ref h, Ic.Lock); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    public override async ValueTask Load(PageContext c)
    {
        _canEdit = c.Allows("proxy.write");
        _canRoute = c.Allows("proxy.write");
        var result = await c.Run(read, new DomainPageIn(c.RouteGuid("id") ?? Guid.Empty, 50, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _domain = _data.Head.Domain;
    }

    public override void Define(PageBody page)
    {
        DomainFrame.Add(page, _data.Head, DomainFrame.Routes, _canEdit);
        if (_canRoute && _data.Routes.Items.Count > 0) page.Action(new LinkButton("/routes/new?domain=" + _domain.Id, "bar.route", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(RoutesPendingPart.Bar());
        page.Add(new Table<RouteData>(_data.Routes.Items, Columns, "dp.routes.empty")
        {
            LabelKey = "nav.routes",
            Off = static r => !r.Enabled,
            Empty = new EmptyState(Ic.List, "dp.routes.empty", null, _canRoute ? "/routes/new?domain=" + _domain.Id : null, "bar.route"),
        });
        page.Add(new Pager(_data.Routes.Next is { } next ? $"/domains/{_domain.Id}/routes?after={next}" : null));
        page.Add(new El(Tag.Div, new LinkButton("/routes", "dp.routes.open", ButtonKind.Quiet) { IconName = Ic.Right }).Class("cluster"));
    }
}
