using Base.Data;
using Base.Service;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

/// <summary>Who reaches an address: nobody (no route answers it), behind the sign-in, only the home network, or everybody.</summary>
public enum Reach { None, SignIn, Home, Open }

/// <summary>Who made a waiting change: a person's name, or the name of a tool's key.</summary>
public sealed record Author(string Name, bool Tool);

/// <summary>One change of the apply window: what happens in the kind of a route, where it points before and after, who reaches it before and after, who made it, and whether it can be dropped alone.</summary>
public sealed record PendingRow(Change Change, string Kind, string? TargetBefore, string? TargetAfter, Reach Before, Reach After, IReadOnlyList<Author> By, string? App, bool CanDrop)
{
    /// <summary>The apply would let everybody reach an address that not everybody reached before.</summary>
    public bool Opens => After == Reach.Open && Before != Reach.Open;
}

/// <summary>The rows of the apply window from the two states (the live revision and the saved one). Pure logic, no I/O.</summary>
public static class PendingRows
{
    public static Reach ReachOf(RouteData r) => r.Protected || r.AccessGroupId is not null ? Reach.SignIn : r.HomeOnly ? Reach.Home : Reach.Open;

    /// <summary>Who reaches the address of a path under a host in a state: the switched-on route of that host with the longest path the address starts with (a sign-in of a path goes away with its route, and the host's own route answers it then).</summary>
    public static Reach At(Snapshot? data, Guid domain, string label, string path)
    {
        if (data is null || data.Domains.FirstOrDefault(d => d.Id == domain) is not { Enabled: true }) return Reach.None;
        var best = data.Routes.Where(r => r.Enabled && r.DomainId == domain && r.Label == label && Covers(r.PathPrefix, path)).OrderByDescending(r => r.PathPrefix.Length).FirstOrDefault();
        return best is null ? Reach.None : ReachOf(best);

        static bool Covers(string prefix, string path) => prefix == "/" || path == prefix || path.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.Ordinal);
    }

    public static IReadOnlyList<PendingRow> Of(Snapshot? before, Snapshot after, IReadOnlyList<Change> changes, ILookup<Guid, Author> by, IReadOnlyDictionary<Guid, string> apps)
    {
        var old = (before?.Routes ?? []).ToDictionary(r => r.Id);
        var now = after.Routes.ToDictionary(r => r.Id);
        var rows = new List<PendingRow>(changes.Count);
        foreach (var c in changes)
        {
            var route = c.Code.StartsWith("route.", StringComparison.Ordinal);
            var kind = c.Code[(c.Code.IndexOf('.') + 1)..] switch { "added" => "new", "removed" => "removed", "disabled" => "off", "enabled" => "on", _ => "changed" };
            if (!route || c.Id is not { } id) { rows.Add(new PendingRow(c, kind, null, null, Reach.None, Reach.None, [], null, false)); continue; }
            var was = old.GetValueOrDefault(id);
            var will = now.GetValueOrDefault(id);
            var at = will ?? was!;
            var made = at.MadeBy is { } grant ? apps.GetValueOrDefault(grant) : null;
            rows.Add(new PendingRow(c, kind, was is null ? null : Changes.Target(was), will is null ? null : Changes.Target(will),
                At(before, at.DomainId, at.Label, at.PathPrefix), At(after, at.DomainId, at.Label, at.PathPrefix), [.. by[id]], made, at.MadeBy is null));
        }
        return rows;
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
