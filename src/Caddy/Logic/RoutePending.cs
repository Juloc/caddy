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

    /// <summary>A route as the live revision stores it (the JSON of its data), or null when the text is not one.</summary>
    public static RouteData? FromJson(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<RouteData>(json, Changes.Json); }
        catch (JsonException) { return null; }
    }
}
