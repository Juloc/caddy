using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Apps;

public sealed record HostState(string State, string? Reason);

/// <summary>States of a host as an app sees them (ARCHITECTURE.md, section 11): asked, cert_pending, active, refused, removing. Pure: the facts come in, the state comes out.</summary>
public static class AppStates
{
    public const string Asked = "asked", CertPending = "cert_pending", Active = "active", Refused = "refused", Removing = "removing";

    /// <summary>
    /// What <c>GET</c> answers for a host. Null = this host is not (or no longer) the app's: 404.
    /// </summary>
    /// <param name="grantEnabled">The grant's own switch.</param>
    /// <param name="route">The route row of the app for this host, if there is one.</param>
    /// <param name="live">The same route in the live revision's data, or null when it is not live (yet).</param>
    /// <param name="refused">A row of a host that was refused, failed or removed by the owner.</param>
    /// <param name="blocked">The apply of apps is blocked because the live proxy has drifted: an ask stays asked and says so.</param>
    /// <param name="certificateValid">The certificate for the name is there and not expired.</param>
    /// <summary>Does the live route have what the saved one says: the login rule, the reach and where it leads?</summary>
    public static bool SameAsLive(RouteData saved, RouteData live) =>
        live.Protected == saved.Protected && live.HomeOnly == saved.HomeOnly && live.UpstreamHost == saved.UpstreamHost && live.UpstreamPort == saved.UpstreamPort;

    public static HostState? Of(bool grantEnabled, AppRouteRow? route, RouteData? live, RefusedRow? refused, bool blocked, bool certificateValid)
    {
        if (route is null) return refused is null ? null : new(Refused, refused.Reason);
        if (route.RemovalAsked) return new(Removing, null);
        if (!grantEnabled) return new(Refused, AppReasons.GrantDisabled);
        if (!route.Route.Enabled) return new(Refused, AppReasons.RemovedByOwner);   // the owner switched this route off
        if (live is null || !live.Enabled || !SameAsLive(route.Route, live)) return new(Asked, blocked ? AppReasons.BlockedByDrift : null);
        return new(certificateValid ? Active : CertPending, null);
    }
}

/// <summary>One thing an apply of apps does, in words-data for the generated reason.</summary>
public sealed record PlanItem(string Kind, Guid GrantId, string Host, bool Protected);

/// <summary>What an apply of apps changes: the new data, what is in it, and which rows are to be deleted after it succeeded or dropped after it failed.</summary>
public sealed record AppPlan(Snapshot Data, IReadOnlyList<PlanItem> Items, IReadOnlyList<Guid> RemovedRouteIds, IReadOnlyList<(Guid Id, Guid GrantId, string Host)> Added, IReadOnlyList<(Guid Id, Guid GrantId, string Host)> Collided, IReadOnlyList<(Guid GrantId, string Host, RouteData Before)>? Adopted = null, IReadOnlyList<(string Host, bool On)>? Marks = null)
{
    public bool IsEmpty => Items.Count == 0 && RemovedRouteIds.Count == 0 && Collided.Count == 0 && (Marks?.Count ?? 0) == 0;
}

/// <summary>
/// The data of an apply caused by an app: <b>the live revision's own data plus the changes of apps only</b> (ARCHITECTURE.md, section 11, "The owner's draft is never applied along").
/// The tables are read for the app's rows only; the owner's unapplied edits (a switched-off route, an edited domain, a new provider) are not in it. Pure.
/// </summary>
public static class AppApplyPlan
{
    public const string WaitOn = "wait_on", WaitOff = "wait_off";
    public const string Added = "added", Changed = "changed", Removed = "removed", SwitchedOff = "switched_off", Adopted = "adopted";

    /// <param name="live">The data of the live revision.</param>
    /// <param name="rows">Every route of an app in the tables.</param>
    /// <param name="grants">Is the grant switched on, by id.</param>
    /// <param name="marks">The routes that carry the wait page mark now (any route, the owner's too), with the link address; a live route is made to say the same (section 15). Not an app's change: no grant, no cap.</param>
    public static AppPlan Build(Snapshot live, IReadOnlyList<AppRouteRow> rows, IReadOnlyDictionary<Guid, bool> grants, IReadOnlyDictionary<Guid, string?>? marks = null)
    {
        var routes = live.Routes.ToList();
        var domains = live.Domains.ToDictionary(d => d.Id);
        var items = new List<PlanItem>();
        var gone = new List<Guid>();
        var added = new List<(Guid, Guid, string)>();
        var collided = new List<(Guid, Guid, string)>();
        var adopted = new List<(Guid, string, RouteData)>();
        foreach (var row in rows)
        {
            var t = row.Route;
            if (t.MadeBy is not { } grant) continue;
            var at = routes.FindIndex(r => r.Id == t.Id);
            if (row.RemovalAsked)
            {
                gone.Add(t.Id);   // live or not, the row goes once the apply succeeded (one that never went live is deleted by the worker before)
                if (at >= 0) { routes.RemoveAt(at); items.Add(new(Removed, grant, row.Host, t.Protected)); }
                continue;
            }
            if (!grants.GetValueOrDefault(grant))
            {
                // the grant is off: the route stays in the data but is switched off (the same as in the tables)
                if (at >= 0 && routes[at].Enabled) { routes[at] = routes[at] with { Enabled = false }; items.Add(new(SwitchedOff, grant, row.Host, t.Protected)); }
                continue;
            }
            if (!t.Enabled) continue;   // switched off by the owner: that is the owner's change and goes with the owner's apply
            if (at >= 0 && routes[at].MadeBy != grant)
            {
                // the app took over a route of the owner (PUT with adopt, section 13): the live route becomes the saved one and carries the grant. It is a change of its own even when the configuration stays the same,
                // so that the history says who took what and the owner can go back to the revision before it.
                adopted.Add((grant, row.Host, routes[at]));
                routes[at] = t;
                items.Add(new(Adopted, grant, row.Host, t.Protected));
                continue;
            }
            if (at >= 0)
            {
                if (!AppStates.SameAsLive(t, routes[at]) || !routes[at].Enabled) { routes[at] = routes[at] with { Protected = t.Protected, Enabled = true, HomeOnly = t.HomeOnly, UpstreamHost = t.UpstreamHost, UpstreamPort = t.UpstreamPort }; items.Add(new(Changed, grant, row.Host, t.Protected)); }
                continue;
            }
            // a new route needs its domain in the live data (a domain the owner made but did not apply yet waits for the owner's apply)
            if (!domains.TryGetValue(t.DomainId, out var d) || !d.Enabled) continue;
            // ... and its name must still be free in what runs: a name that the owner took in the meantime (by hand, or by a wildcard) is not taken from him
            if (routes.Any(r => r.Id != t.Id && r.Enabled && domains.TryGetValue(r.DomainId, out var rd) && rd.Enabled && ProxyValidator.HostOf(rd, r) is var h && (h == row.Host || AppRules.WildcardCovers(h, row.Host))))
            { collided.Add((t.Id, grant, row.Host)); continue; }
            routes.Add(t);
            items.Add(new(Added, grant, row.Host, t.Protected));
            added.Add((t.Id, grant, row.Host));
        }
        var changedMarks = new List<(string, bool)>();
        for (var i = 0; i < routes.Count; i++)
        {
            var r = routes[i];
            if (!r.Enabled || !domains.TryGetValue(r.DomainId, out var md) || !md.Enabled) continue;
            var on = marks?.ContainsKey(r.Id) == true;
            var details = on ? marks![r.Id] : null;
            if (r.Maintenance == on && r.MaintenanceDetails == details) continue;
            routes[i] = r with { Maintenance = on, MaintenanceDetails = details };
            changedMarks.Add((ProxyValidator.HostOf(md, r), on));
        }
        return new AppPlan(new Snapshot(live.Providers, live.Domains, routes), items, gone, added, collided, adopted, changedMarks);
    }

    /// <summary>The reason of the revision an apply of apps makes: the things asked for as data (<see cref="RevisionReason"/>), said in the reader's language when a page shows it (I18N-01); at most five are named, the rest is a count.</summary>
    public static string Reason(IReadOnlyList<PlanItem> items, IReadOnlyDictionary<Guid, string> names, IReadOnlyList<(string Host, bool On)>? marks = null) =>
        RevisionReason.Apps([.. items.Select(i => new ReasonItem(i.Kind, names.GetValueOrDefault(i.GrantId, "app"), i.Host, i.Protected)), .. (marks ?? []).Select(m => new ReasonItem(m.On ? WaitOn : WaitOff, "", m.Host, false))]);
}
