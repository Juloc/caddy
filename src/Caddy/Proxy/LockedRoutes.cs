using System.Text.Json;

namespace Caddy.Proxy;

/// <summary>
/// The hosts the owner reaches the server through (setting <c>proxy.lockedHosts</c>: JulOS, Caddy's own page, the Docker app). No tool changes, switches off, deletes or adds a route of such a host, and an apply
/// started by a tool is refused when any of them would differ from the live revision (ROUTE-TOOLS.md). The owner changes them in the page, where the apply still has its rollback. Pure logic, no I/O.
/// </summary>
public static class LockedRoutes
{
    public static IReadOnlySet<string> Hosts(ProxySettings s) =>
        (s.LockedHosts ?? []).Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).ToHashSet();

    public static bool IsLocked(ProxySettings s, string host) => Hosts(s).Contains(host.Trim().ToLowerInvariant());

    /// <summary>The locked hosts whose effective routes (switched on, domain switched on) or whose domain differ between the two states. Position and note do not count: the proxy does not see them.</summary>
    public static IReadOnlyList<string> Differences(Snapshot live, Snapshot next, ProxySettings s)
    {
        var locked = Hosts(s);
        var changed = new List<string>();
        foreach (var host in locked.Order(StringComparer.Ordinal))
            if (View(live, host) != View(next, host)) changed.Add(host);
        return changed;
    }

    private static string View(Snapshot data, string host)
    {
        var domains = data.Domains.ToDictionary(d => d.Id);
        var rows = new List<string>();
        foreach (var r in data.Routes)
        {
            if (!domains.TryGetValue(r.DomainId, out var d) || ProxyValidator.HostOf(d, r) != host) continue;
            // a switched-off route or domain is not in the proxy's document: it looks the same as no route
            if (!r.Enabled || !d.Enabled) continue;
            rows.Add(JsonSerializer.Serialize(r with { Id = Guid.Empty, Position = 0, Note = "", MadeBy = null }) + "|" + JsonSerializer.Serialize(d));
        }
        rows.Sort(StringComparer.Ordinal);
        return string.Join("\n", rows);
    }
}
