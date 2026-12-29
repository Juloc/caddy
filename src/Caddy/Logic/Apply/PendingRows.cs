using Base.Data;
using Base.Service;
using Caddy.Proxy;

namespace Caddy;

/// <summary>Who made a waiting change: a person's name, or the name of a tool's key.</summary>
public sealed record Author(string Name, bool Tool);

/// <summary>One change of the apply window: what happens in the kind of a route, where it points before and after, who reaches it before and after, who made it, and whether it can be dropped alone.</summary>
public sealed record PendingRow(Change Change, string Kind, string? TargetBefore, string? TargetAfter, Reach Before, Reach After, IReadOnlyList<Author> By, string? App, bool CanDrop)
{
    /// <summary>The route's address as the change leaves it (the old one for a removed route).</summary>
    public string? Address { get; init; }

    /// <summary>An address the apply opens to everybody that belongs to this change (its old or new address, or its domain); null when there is none.</summary>
    public string? Opened { get; init; }

    public bool Opens => Opened is not null;
}

/// <summary>The rows of the apply window from the two states (the live revision and the saved one). Pure logic, no I/O.</summary>
public static class PendingRows
{
    public static IReadOnlyList<PendingRow> Of(Snapshot? before, Snapshot after, IReadOnlyList<Change> changes, ILookup<Guid, Author> by, IReadOnlyDictionary<Guid, string> apps, IReadOnlyList<Opening>? openings = null)
    {
        openings ??= Reachability.Openings(before, after);
        var states = (Was: Reachability.Of(before), Will: Reachability.Of(after));
        var old = (before?.Routes ?? []).ToDictionary(r => r.Id);
        var now = after.Routes.ToDictionary(r => r.Id);
        var oldDomains = (before?.Domains ?? []).ToDictionary(d => d.Id);
        var newDomains = after.Domains.ToDictionary(d => d.Id);
        var exact = openings.ToDictionary(o => (o.Host, o.Path.ToLowerInvariant()));
        var byHost = openings.ToLookup(o => o.Host, StringComparer.Ordinal);
        // the hosts of each domain in either state, for the line of a domain
        var hostsOf = (before?.Routes ?? []).Where(r => oldDomains.ContainsKey(r.DomainId)).Select(r => (r.DomainId, Host: ProxyValidator.HostOf(oldDomains[r.DomainId], r)))
            .Concat(after.Routes.Where(r => newDomains.ContainsKey(r.DomainId)).Select(r => (r.DomainId, Host: ProxyValidator.HostOf(newDomains[r.DomainId], r))))
            .ToLookup(x => x.DomainId, x => x.Host);

        var rows = new List<PendingRow>(changes.Count);
        var places = new List<(int Row, string Host, string Path)>();
        var claimed = new HashSet<Opening>();
        foreach (var c in changes)
        {
            var route = c.Code.StartsWith("route.", StringComparison.Ordinal);
            var kind = c.Code[(c.Code.IndexOf('.') + 1)..] switch { "added" => "new", "removed" => "removed", "disabled" => "off", "enabled" => "on", _ => "changed" };
            if (!route || c.Id is not { } id)
            {
                var of = c.Code.StartsWith("domain.", StringComparison.Ordinal) && c.Id is { } domain ? hostsOf[domain].Distinct(StringComparer.Ordinal).SelectMany(h => byHost[h]).ToList() : [];
                claimed.UnionWith(of);
                rows.Add(new PendingRow(c, kind, null, null, Reach.None, Reach.None, [], null, false) { Opened = of.Count > 0 ? of[0].Address : null });
                continue;
            }
            var was = old.GetValueOrDefault(id);
            var will = now.GetValueOrDefault(id);
            var at = will ?? was!;
            var made = at.MadeBy is { } grant ? apps.GetValueOrDefault(grant) : null;
            var newHost = will is not null && newDomains.TryGetValue(will.DomainId, out var nd) ? ProxyValidator.HostOf(nd, will) : null;
            var oldHost = was is not null && oldDomains.TryGetValue(was.DomainId, out var od) ? ProxyValidator.HostOf(od, was) : null;
            var host = newHost ?? oldHost ?? "";
            Opening? opened = null;
            foreach (var (h, path) in new[] { (newHost, will?.PathPrefix), (oldHost, was?.PathPrefix) })
            {
                if (h is null) continue;
                places.Add((rows.Count, h, path!));
                if (!exact.TryGetValue((h, path!.ToLowerInvariant()), out var o)) continue;
                claimed.Add(o);
                opened ??= o;
            }
            rows.Add(new PendingRow(c, kind, was is null ? null : Changes.Target(was), will is null ? null : Changes.Target(will),
                states.Was.At(host, at.PathPrefix), states.Will.At(host, at.PathPrefix), [.. by[id]], made, at.MadeBy is null) { Address = new Opening(host, at.PathPrefix).Address, Opened = opened?.Address });
        }

        // an address that is no route's own (under a new path, a wildcard that now covers it): the lines whose route lies over it say it
        var rest = openings.Where(o => !claimed.Contains(o)).ToList();
        if (rest.Count > 0)
        {
            var under = rest.ToLookup(o => o.Host, StringComparer.Ordinal);
            var covered = rest.ToLookup(o => Reachability.Wildcard(o.Host), StringComparer.Ordinal);
            foreach (var (row, host, path) in places)
                if (rows[row].Opened is null && under[host].Concat(covered[host]).FirstOrDefault(o => Covers(path, o.Path)) is { } found) rows[row] = rows[row] with { Opened = found.Address };
        }
        return rows;

        static bool Covers(string prefix, string path) => prefix == "/" || path.Equals(prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Notes who made a change that waits (the table <c>pending_by</c>), inside the transaction of the change.</summary>
internal static class PendingBy
{
    public static async ValueTask Note(SqlTx tx, Caller caller, CancellationToken ct, params Guid[] routes)
    {
        if (routes.Length == 0) return;
        var tool = caller.Via != Via.Browser;
        var name = tool && caller.Client is { Length: > 0 } client ? client : caller.Name;
        await tx.ExecAsync("insert into pending_by (route_id, actor, tool) select unnest($1::uuid[]), $2, $3 on conflict (route_id, actor, tool) do update set at = now()", ct, routes, name, tool);
    }
}
