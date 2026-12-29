using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// What the window of a route says besides its form: the path from abroad and the last requests.
/// </summary>
internal static class RouteFactsView
{
    /// <summary>What the window says under "More": the path that is reachable from abroad, and the last requests. How the route stands is the one line on top (<see cref="RouteStatusLine"/>).</summary>
    public static IComponent Of(RouteNode n) => n.Route?.AbroadPath is { Length: > 0 } abroad
        ? new El(Tag.Div, new Base.Ui.Facts(("rt.abroad.fact", new Piece((ref Html h) => { new MonoText(abroad).Write(ref h); h.Text(" "); Badge.Write(ref h, "rt.abroad.tag", "warn"); }))), Recent(n)).Class("stack")
        : Recent(n);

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
