using System.Text.Json;

namespace Caddy.Proxy;

/// <summary>
/// The hosts the owner reaches the server through (setting <c>proxy.lockedHosts</c>: JulOS, Caddy's own page, the Docker app). No tool changes, switches off, deletes or adds a route of such a host, and an apply
/// started by a tool is refused when any of them would differ from the live revision (ROUTE-TOOLS.md). The owner changes them in the page, where the apply still has its rollback. Pure logic, no I/O.
/// </summary>
public static class LockedRoutes
{
    // Names are compared as lower-case ASCII without a trailing dot. Labels and domain names can only be written that way (ProxyValidator allows [a-z0-9-] and nothing else), so a Unicode or
    // upper-case name cannot reach a route; the same normal form is applied to the setting and to the host asked, so a trailing dot or a capital cannot slip past either side.
    public static string Normal(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    public static IReadOnlySet<string> Hosts(ProxySettings s) =>
        (s.LockedHosts ?? []).Select(Normal).Where(h => h.Length > 0).ToHashSet();

    /// <summary>A route host pattern (<c>app.example.com</c>, <c>*.example.com</c>, <c>*.os.example.com</c>) covers a host when it is that host, or a wildcard whose tail it ends with (any depth: more careful than Caddy's one label).</summary>
    public static bool Covers(string pattern, string host)
    {
        pattern = Normal(pattern); host = Normal(host);
        return pattern == host || pattern.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(pattern[1..], StringComparison.Ordinal);
    }

    /// <summary>The route host pattern is a locked host, or covers one.</summary>
    public static bool IsLocked(ProxySettings s, string hostPattern) => Hosts(s).Any(h => Covers(hostPattern, h));

    /// <summary>The locked hosts whose effective routes (exact, wildcard or custom routes covering them) (switched on, domain switched on) or whose domain differ between the two states. Position and note do not count: the proxy does not see them.</summary>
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
            if (!domains.TryGetValue(r.DomainId, out var d) || !Covers(ProxyValidator.HostOf(d, r), host)) continue;   // a wildcard route or a custom route of the host counts too
            // a switched-off route or domain is not in the proxy's document: it looks the same as no route
            if (!r.Enabled || !d.Enabled) continue;
            rows.Add(JsonSerializer.Serialize(r with { Id = Guid.Empty, Position = 0, Note = "", MadeBy = null }) + "|" + JsonSerializer.Serialize(d));
        }
        rows.Sort(StringComparer.Ordinal);
        return string.Join("\n", rows);
    }
}

/// <summary>
/// Which revision "back to the last good state" leads to, from the newest applied revisions (pure). The live revision is built on its own data, or, when it is itself a "back to", on the revision it restored: the target is the plain
/// applied revision before THAT. A second rollback never re-applies the state the first one left (A good, B, rollback C = A, second rollback: the revision before A, not B). Adopted and "back to" revisions are never a target.
/// </summary>
public static class RollbackTarget
{
    public static Guid? Pick(Revision live, IReadOnlyList<Revision> applied)
    {
        var baseId = live.Kind == "back_to" && live.RestoredFrom is { } from ? from : live.Id;
        return applied.Where(r => r.State == "applied" && r.Kind == "apply" && r.Id.CompareTo(baseId) < 0).OrderByDescending(r => r.Id).Select(r => (Guid?)r.Id).FirstOrDefault();
    }
}

/// <summary>What a tool may drop (pure): a change in the draft counts as the tools' own only when it names a route that a tool staged. Anything else (a domain, a provider, a route edited in the page) is the owner's.</summary>
public static class DraftAttribution
{
    public static IReadOnlyList<string> Foreign(IReadOnlyList<Change> changes, IReadOnlySet<string> stagedByTools) =>
        [.. changes.Where(c => !c.Code.StartsWith("route.", StringComparison.Ordinal) || c.Id is not { } id || !stagedByTools.Contains(id.ToString())).Select(c => c.Subject)];
}
