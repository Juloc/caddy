using System.Text.Json;

namespace Caddy.Proxy;

/// <summary>Which gated host a staged change touches, and why (the plain words the preview of the approved apply shows).</summary>
public sealed record GateHit(string Host, string Why);

/// <summary>
/// A gated host is one with a route that is protected (sign-in) or has an access group. A staged change is near a gate when, for the host of any changed route (added, changed, switched on or off, removed), the live data or the saved
/// data has a gated route on the same host at any path, on a wildcard that covers it or on a host a wildcard route of the change covers; so are a change that switches the sign-in off or takes the access group away, a deletion of a gated
/// route and a change of a domain that holds one. A route without its own sign-in or group that is added or changed so that it may reach what a gated route reaches (<see cref="TargetReach.MayBeSame(string, int, string, int)"/>) is near that gate as well:
/// it would open the protected app through another name. Such a change is applied only with the owner's approval (docs/ROUTE-TOOLS.md). Pure logic, no I/O.
/// </summary>
public static class GatedHosts
{
    public static bool IsGated(RouteData r) => r.Protected || r.AccessGroupId is not null;

    /// <summary>The gated hosts the change from <paramref name="live"/> (null: nothing live) to <paramref name="next"/> touches, each with its reason; empty when the change is not near a gate.</summary>
    public static IReadOnlyList<GateHit> Touched(Snapshot? live, Snapshot next, TargetReach reach)
    {
        live ??= new Snapshot([], [], []);
        var liveDomains = live.Domains.ToDictionary(d => d.Id);
        var nextDomains = next.Domains.ToDictionary(d => d.Id);

        // the hosts that have a gated route in either state (a disabled route counts: switching it on is a change at the gate)
        var gated = new List<string>();
        foreach (var (routes, domains) in new[] { (live.Routes, liveDomains), (next.Routes, nextDomains) })
            foreach (var r in routes.Where(IsGated))
                if (HostOf(domains, r) is { } h && !gated.Contains(h)) gated.Add(h);
        if (gated.Count == 0) return [];

        var hits = new HashSet<GateHit>();
        void Touch(string? host, string why)
        {
            if (host is null) { hits.Add(new GateHit("(unknown host)", why)); return; }
            foreach (var g in gated)
            {
                if (LockedRoutes.Covers(host, g)) hits.Add(new GateHit(g, LockedRoutes.Normal(host) == LockedRoutes.Normal(g) ? why : "a wildcard route covers this host"));
                else if (LockedRoutes.Covers(g, host)) hits.Add(new GateHit(g, why));
            }
        }

        // where the gated routes lead (live or saved): another route to the same target is a second door to the protected app (the route itself, losing its own sign-in, is told by the rules below)
        var gatedTargets = new List<((string Host, int Port) Target, string? Host, Guid Id)>();
        foreach (var (routes, domains) in new[] { (live.Routes, liveDomains), (next.Routes, nextDomains) })
            foreach (var r in routes.Where(IsGated))
                foreach (var t in ConfigBuilder.Targets(r)) gatedTargets.Add((t, HostOf(domains, r), r.Id));
        void SameTarget(RouteData r)
        {
            if (IsGated(r) || !r.Enabled) return;
            foreach (var t in ConfigBuilder.Targets(r))
                foreach (var (target, host, id) in gatedTargets)
                    if (id != r.Id && reach.MayBeSame(t.Host, t.Port, target.Host, target.Port)) hits.Add(new GateHit(host ?? "(unknown host)", "a route leads to the same target as a protected route"));
        }

        var before = live.Routes.ToDictionary(r => r.Id);
        var after = next.Routes.ToDictionary(r => r.Id);
        foreach (var id in before.Keys.Union(after.Keys))
        {
            before.TryGetValue(id, out var a);
            after.TryGetValue(id, out var b);
            if (b is not null && (a is null || Differs(a, b))) SameTarget(b);
            if (a is null) Touch(HostOf(nextDomains, b!), "a route is added beside a protected route");
            else if (b is null) Touch(HostOf(liveDomains, a), IsGated(a) ? "a protected route is deleted" : "a route is deleted beside a protected route");
            else if (Differs(a, b))
            {
                var why = a.Protected && !b.Protected ? "the sign-in is switched off"
                    : a.AccessGroupId is not null && b.AccessGroupId is null ? "the access group is taken away"
                    : "a route is changed beside a protected route";
                Touch(HostOf(liveDomains, a), why);
                Touch(HostOf(nextDomains, b), why);
            }
        }

        // a domain that changes (switched off, moved) changes every route under it
        foreach (var id in liveDomains.Keys.Union(nextDomains.Keys))
        {
            liveDomains.TryGetValue(id, out var d1);
            nextDomains.TryGetValue(id, out var d2);
            if (d1 is not null && d2 is not null && JsonSerializer.Serialize(d1) == JsonSerializer.Serialize(d2)) continue;
            foreach (var r in live.Routes.Where(r => r.DomainId == id)) Touch(HostOf(liveDomains, r), "the domain of a protected route changes");
            foreach (var r in next.Routes.Where(r => r.DomainId == id)) Touch(HostOf(nextDomains, r), "the domain of a protected route changes");
        }

        return [.. hits.OrderBy(h => h.Host, StringComparer.Ordinal).ThenBy(h => h.Why, StringComparer.Ordinal)];
    }

    /// <summary>The target names <see cref="Touched"/> compares: resolve these for it.</summary>
    public static IEnumerable<string> TargetHosts(Snapshot? live, Snapshot next) => (live?.Routes ?? []).Concat(next.Routes).SelectMany(ConfigBuilder.Targets).Select(t => t.Host);

    private static string? HostOf(Dictionary<Guid, DomainData> domains, RouteData r) => domains.TryGetValue(r.DomainId, out var d) ? ProxyValidator.HostOf(d, r) : null;

    /// <summary>What the proxy sees of a route: everything but its note and the app that made it.</summary>
    private static bool Differs(RouteData a, RouteData b) =>
        JsonSerializer.Serialize(a with { Note = "", MadeBy = null }) != JsonSerializer.Serialize(b with { Note = "", MadeBy = null });
}
