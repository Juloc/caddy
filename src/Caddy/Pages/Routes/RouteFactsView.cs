using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The facts of a route (C1: one view): reachability (Erreichbarkeit), state and the last requests: what the form below does not say. Host, path, target and access are in the form and are not repeated. The cells are the list's own.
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
            Row(ref h, "rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now, true));
            Row(ref h, "rt.col.state", RoutesPage.State);
            if (n.Route?.AbroadPath is { Length: > 0 } abroad) Row(ref h, "rt.abroad.fact", (ref Html h, RouteNode _) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(abroad); h.Close(Tag.Span); h.Text(" "); Badge.Write(ref h, "rt.abroad.tag", "warn"); });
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
