using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The facts of a route (C1: one view): reachability (Erreichbarkeit), state and the last requests: what the form below does not say. Host, path, target and access are in the form and are not repeated. The cells are the list's own.
/// </summary>
internal static class RouteFactsView
{
    public static IComponent Of(RouteNode n) => new El(Tag.Div, Rows(n), Recent(n)).Class("stack");

    private static IComponent Rows(RouteNode n)
    {
        var rows = new List<(string, IComponent)>
        {
            ("rt.col.health", new Piece((ref Html h) => Health.Write(ref h, n.Target, h.Context.Now, true))),
            ("rt.col.state", new Piece((ref Html h) => RoutesPage.State(ref h, n))),
        };
        if (n.Route?.AbroadPath is { Length: > 0 } abroad)
            rows.Add(("rt.abroad.fact", new Piece((ref Html h) => { new MonoText(abroad).Write(ref h); h.Text(" "); Badge.Write(ref h, "rt.abroad.tag", "warn"); })));
        return new Base.Ui.Facts([.. rows]);
    }

    /// <summary>The last requests of this host (newest first) from the live ring of the access log: time, method, path, status.</summary>
    private static IComponent Recent(RouteNode n)
    {
        if (n.Recent.Count == 0) return new El(Tag.Div, new BlockTitle(new T("rt.recent")), new Muted("rt.recent.none"));
        var lines = new ValueLine[n.Recent.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var l = n.Recent[i];
            lines[i] = new ValueLine(
                new Piece((ref Html h) => h.Ago(l.At)),
                new Piece((ref Html h) =>
                {
                    h.Text(l.Method + " "); new MonoText(l.Path).Write(ref h); h.Text(" ");
                    var status = l.Status.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (l.Status >= 500) new LateText(null, status).Write(ref h); else h.Text(status);
                }));
        }
        return new ValuesBox(lines) { Title = new T("rt.recent") };
    }

    public static RouteNode NodeOf(RouteFacts f) => new(f.Route.PathPrefix == "/" ? "host" : "path", f.Domain, f.Route.Label, f.Route, f.MadeByLabel, f.Pending, f.CertDays, f.Target, f.Recent);
}
