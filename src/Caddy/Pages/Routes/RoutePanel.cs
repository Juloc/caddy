using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The side panel of a route (UI-22, decision 421): the details of the row (host, path, target, state, access, origin, certificate) and its actions (edit, delete, open). ONE builder for both ways: the part answers it to the script, the page writes it itself when its address says
/// <c>?panel=&lt;id&gt;</c> (PAGE-01). The cells are the table's own, so the panel says what the row says.
/// </summary>
internal static class RoutePanel
{
    public static SidePanel Build(RouteNode n, bool canWrite, string closeHref)
    {
        var r = n.Route!;
        var actions = new List<IComponent>(3);
        if (canWrite)
        {
            actions.Add(new LinkButton("/routes/" + r.Id, "rt.edit", ButtonKind.Primary) { IconName = Ic.Edit });
            actions.Add(new LinkButton("/routes/" + r.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        }
        actions.Add(new LinkButton("https://" + n.Host + r.PathPrefix, "rt.open", ButtonKind.Quiet) { IconName = Ic.Right });
        return new SidePanel(closeHref, new Facts(n)) { Title = n.Host + (r.PathPrefix == "/" ? "" : r.PathPrefix), Foot = new El(Tag.Div, [.. actions]).Class("form-actions") };
    }

    private sealed class Facts(RouteNode n) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("rt-facts"u8);
            Row(ref h, "rt.col.host", static (ref Html h, RouteNode n) => h.Text(n.Host));
            Row(ref h, "rt.panel.path", static (ref Html h, RouteNode n) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(n.Route!.PathPrefix); h.Close(Tag.Span); });
            Row(ref h, "rt.col.target", RoutesPage.Target);
            Row(ref h, "rt.col.state", RoutesPage.State);
            Row(ref h, "rt.col.protect", RoutesPage.Protection);
            Row(ref h, "rt.col.origin", RoutesPage.Origin);
            Row(ref h, "rt.col.cert", RoutesPage.Cert);
            h.Close(Tag.Dl);
        }

        private void Row(ref Html h, string key, Cell<RouteNode> cell)
        {
            h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
            h.Open(Tag.Dd); cell(ref h, n); h.Close(Tag.Dd);
        }
    }
}

/// <summary>
/// The panel of one route for the script (it fetches this part when a row is clicked). The route and its domain come from their own services (one trip each); whether a change of the route waits for an apply and the days of its certificate are the list's to say, so the panel written by this part
/// leaves them out (the page's own panel, <c>?panel=</c>, has them from its rows).
/// </summary>
[Part("/routes/{id:guid}/panel", "proxy.read")]
public sealed class RoutePanelPart(ReadRoute readRoute, ReadDomain readDomain) : Part
{
    private RouteNode _node = null!;
    private bool _canWrite;

    public override string TitleKey => "nav.routes";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        var route = await c.Run(readRoute, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!route.Ok) { c.Fail(route.Error!); return; }
        var r = route.Value.Route;
        var domain = await c.Run(readDomain, new ById(r.DomainId));
        if (!domain.Ok) { c.Fail(domain.Error!); return; }
        var d = domain.Value.Domain;
        _node = new RouteNode(r.PathPrefix == "/" ? "host" : "path", new RouteDomain(d.Id, d.Name, d.Enabled, domain.Value.Routes), r.Label, r, route.Value.MadeByLabel, false, null);
    }

    public override IComponent Define() => RoutePanel.Build(_node, _canWrite, "/routes");
}
