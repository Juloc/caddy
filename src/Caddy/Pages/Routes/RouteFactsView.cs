using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The facts of a route (C1: one view): host, path, target, reachability (Erreichbarkeit), state, access, origin, certificate and the last requests. They stand on top of the route's own page; the cells are the list's own, so the page says what the row says.
/// </summary>
internal static class RouteFactsView
{
    public static IComponent Of(RouteNode n) => new Facts(n);

    public static RouteNode NodeOf(RouteFacts f) => new(f.Route.PathPrefix == "/" ? "host" : "path", f.Domain, f.Route.Label, f.Route, f.MadeByLabel, f.Pending, f.CertDays, f.Target, f.Recent);

    private sealed class Facts(RouteNode n) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("p/RoutesPage.css");
            h.Open(Tag.Dl); h.Class("rt-facts"u8);
            Row(ref h, "rt.col.host", static (ref Html h, RouteNode n) => h.Text(n.Host));
            Row(ref h, "rt.panel.path", static (ref Html h, RouteNode n) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(n.Route!.PathPrefix); h.Close(Tag.Span); });
            Row(ref h, "rt.col.target", RoutesPage.Target);
            Row(ref h, "rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now, true));
            Row(ref h, "rt.col.state", RoutesPage.State);
            Row(ref h, "rt.col.protect", RoutesPage.Protection);
            Row(ref h, "rt.col.origin", RoutesPage.Origin);
            Row(ref h, "rt.col.cert", RoutesPage.Cert);
            h.Close(Tag.Dl);
            Recent(ref h);
        }

        /// <summary>The last requests of this host (newest first) from the live ring of the access log: time, method, path, status.</summary>
        private void Recent(ref Html h)
        {
            h.Open(Tag.H3); h.Class("rt-recent-title"u8); h.T("rt.recent"); h.Close(Tag.H3);
            if (n.Recent.Count == 0) { h.Open(Tag.P); h.Class("rt-quiet"u8); h.T("rt.recent.none"); h.Close(Tag.P); return; }
            h.Open(Tag.Ul); h.Class("rt-recent"u8);
            foreach (var l in n.Recent)
            {
                h.Open(Tag.Li);
                h.Open(Tag.Span); h.Class("rt-recent-at"u8); h.Ago(l.At); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rt-recent-m"u8); h.Text(l.Method); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rt-recent-path"u8); h.Class("mono"u8); h.Text(l.Path); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rt-recent-s"u8); if (l.Status >= 500) h.Class("bad"u8); h.Text(l.Status.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }

        private void Row(ref Html h, string key, Cell<RouteNode> cell)
        {
            h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
            h.Open(Tag.Dd); cell(ref h, n); h.Close(Tag.Dd);
        }
    }
}
