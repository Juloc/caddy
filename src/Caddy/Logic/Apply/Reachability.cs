using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

/// <summary>Who reaches an address: nobody (no route answers it), behind the sign-in, the sign-in and only the home network, only the home network, or everybody.</summary>
public enum Reach { None, SignIn, SignInHome, Home, Open }

/// <summary>One address: a host name (a wildcard route's own is "*.example.com") and a path.</summary>
public sealed record Opening(string Host, string Path)
{
    public string Address => Path == "/" ? Host : Host + Path;
}

/// <summary>
/// One state (the live revision or the saved one) as the proxy answers it (<see cref="ConfigBuilder"/>): by the host NAME, the routes of exactly that name before those of the wildcard that covers it; among the routes of a name the longest
/// path first (then position, then id). A wildcard covers exactly one label (Caddy's host matcher): "*.example.com" answers "a.example.com", not "example.com" and not "a.b.example.com". A path covers itself and what lies under it, without
/// case (Caddy's path matcher). A path that no route of the exact name covers falls to the wildcard. Pure logic, no I/O.
/// </summary>
public sealed class Reachability
{
    private readonly Dictionary<string, Dictionary<string, RouteData>> _hosts = new(StringComparer.Ordinal);

    public static Reachability Of(Snapshot? data)
    {
        var state = new Reachability();
        if (data is null) return state;
        var domains = data.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id);
        foreach (var r in data.Routes)
        {
            if (!r.Enabled || !domains.TryGetValue(r.DomainId, out var d)) continue;   // the proxy does not get it
            var host = ProxyValidator.HostOf(d, r);
            if (!state._hosts.TryGetValue(host, out var paths)) state._hosts[host] = paths = new(StringComparer.OrdinalIgnoreCase);
            if (!paths.TryGetValue(r.PathPrefix, out var held) || r.Position < held.Position || r.Position == held.Position && r.Id.CompareTo(held.Id) < 0) paths[r.PathPrefix] = r;
        }
        return state;
    }

    /// <summary>A group of the proxy asks for the sign-in only on a route that is protected.</summary>
    public static Reach ReachOf(RouteData r) => r.Protected ? r.HomeOnly ? Reach.SignInHome : Reach.SignIn : r.HomeOnly ? Reach.Home : Reach.Open;

    public Reach At(string host, string path) => (Find(host, path) ?? Find(Wildcard(host), path)) is { } r ? ReachOf(r) : Reach.None;

    /// <summary>The wildcard pattern that covers a name: "*." and everything after its first label.</summary>
    public static string Wildcard(string host) => "*" + host[Math.Max(0, host.IndexOf('.'))..];

    private RouteData? Find(string host, string path)
    {
        if (!_hosts.TryGetValue(host, out var paths)) return null;
        while (true)
        {
            if (paths.TryGetValue(path, out var r)) return r;
            if (path == "/") return null;
            var cut = path.LastIndexOf('/');
            path = cut <= 0 ? "/" : path[..cut];
        }
    }

    /// <summary>
    /// The addresses everybody reaches after the change and did not before, in the order of host and path. Asked for every host that has a route before or after, at every path of its own routes and of the wildcard that covers it: whatever the
    /// change was (a route moved, deleted or switched off with something open under it, a domain switched on or renamed). A renamed domain is matched by its name, the address is what people open.
    /// </summary>
    public static IReadOnlyList<Opening> Openings(Snapshot? before, Snapshot after)
    {
        var was = Of(before);
        var will = Of(after);
        var opened = new List<Opening>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in will._hosts.Keys.Union(was._hosts.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            paths.Clear();
            var wildcard = Wildcard(host);
            foreach (var state in (ReadOnlySpan<Reachability>)[will, was])
            {
                if (state._hosts.TryGetValue(host, out var own)) paths.UnionWith(own.Keys);
                if (wildcard != host && state._hosts.TryGetValue(wildcard, out var under)) paths.UnionWith(under.Keys);
            }
            foreach (var path in paths.Order(StringComparer.Ordinal))
                if (will.At(host, path) == Reach.Open && was.At(host, path) != Reach.Open) opened.Add(new Opening(host, path));
        }
        return opened;
    }
}
