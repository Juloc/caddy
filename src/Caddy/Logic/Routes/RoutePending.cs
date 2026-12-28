using System.Text.Json;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

/// <summary>
/// Which routes the proxy does not yet run as they are saved: the routes that are new, changed, switched on or switched off against what the live revision holds. It is the rule of <see cref="Changes.Compute"/> (the same words and
/// the same count as the apply's preview), applied to the routes of a page, so a page does not read every route of the installation to mark its own twenty.
/// </summary>
internal static class RoutePending
{
    /// <summary>The ids of the <paramref name="current"/> routes that differ from their twin among <paramref name="live"/> (or have none). Only routes that an apply would take count: the caller passes those.</summary>
    public static HashSet<Guid> Ids(IReadOnlyList<RouteData> current, IReadOnlyList<RouteData> live, IEnumerable<(Guid Id, string Name)> domains)
    {
        // the domains are the same on both sides: only what a route says counts here
        var stubs = domains.Select(d => new DomainData(d.Id, d.Name, "single", true, "http", null, true)).ToList();
        var changes = Changes.Compute(new Snapshot([], stubs, live), new Snapshot([], stubs, current));
        return [.. changes.Where(c => c.Id is not null && c.Code.StartsWith("route.", StringComparison.Ordinal)).Select(c => c.Id!.Value)];
    }

    /// <summary>
    /// Whether ONE route waits for an apply: the list's rule and the panel's, the same function. <paramref name="eligible"/> is whether an apply would take the route at all (not asked to be removed, not of an app that is off); <paramref name="liveJson"/> its twin in the live revision, if any.
    /// </summary>
    public static bool For(RouteData route, bool eligible, string? liveJson, Guid domainId, string domainName)
    {
        if (!eligible) return false;
        var twin = FromJson(liveJson);
        return Ids([route], twin is null ? [] : [twin], [(domainId, domainName)]).Contains(route.Id);
    }

    /// <summary>
    /// The addresses the proxy serves without a sign-in: the last applied revision's routes, switched on, in a switched-on domain, with neither sign-in nor access group. What runs counts here, not what the tables say.
    /// </summary>
    public const string OpenLiveSql = """
        select ld.d ->> 'name' as name, e.r ->> 'label' as label, e.r ->> 'pathPrefix' as path
        from proxy_state ps join revisions rv on rv.id = ps.live_revision_id and rv.kind <> 'adopt'
             cross join lateral jsonb_array_elements(rv.data -> 'routes') as e(r)
             join lateral jsonb_array_elements(rv.data -> 'domains') as ld(d) on ld.d ->> 'id' = e.r ->> 'domainId'
        where ps.id = 1 and (e.r ->> 'enabled')::boolean and (ld.d ->> 'enabled')::boolean and not (e.r ->> 'protected')::boolean and e.r ->> 'accessGroupId' is null
        """;

    /// <summary>The condition "route <c>r</c> of domain <c>d</c> asks for a sign-in while its address still runs open", against a relation <paramref name="open"/> of <see cref="OpenLiveSql"/>.</summary>
    public static string StillOpenSql(string open) =>
        $"coalesce((r.protected or r.access_group_id is not null) and exists (select 1 from {open} o where o.name = d.name and o.label = r.label and o.path = r.path_prefix), false)";

    /// <summary>The days of a certificate that are worth a mark: they are shown only when the certificate runs out within the days the settings say (the list's rule and the panel's).</summary>
    public static int? MarkedDays(int? days, int warnDays) => days is { } d && d <= warnDays ? d : null;

    /// <summary>A route as the live revision stores it (the JSON of its data), or null when the text is not one.</summary>
    public static RouteData? FromJson(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<RouteData>(json, Changes.Json); }
        catch (JsonException) { return null; }
    }
}
