namespace Caddy.Proxy;

/// <summary>What one probe of a target found: it took the connection, it did not, or its name does not resolve (that says nothing about the target: unknown, never down).</summary>
public enum ProbeResult { Ok, Failed, Unresolved }

/// <summary>What the probes know of one target (host:port): the last result, how many failed in a row and since when.</summary>
public sealed record ProbeState(ProbeResult Last, int Ms, int Fails, DateTimeOffset? FailingSince, DateTimeOffset At);

/// <summary>A proxy route that is probed: its id, its host (what the access log says) and its target as <c>host:port</c>.</summary>
public sealed record ProbedRoute(Guid Id, string Host, string Target);

/// <summary>The pure rules of the probe: which targets are asked (only what is stored as a route).</summary>
public static class TargetProbeRules
{
    public const int ErrorLimit = 5;
    public static readonly TimeSpan GoodWindow = TimeSpan.FromMinutes(10);
    public const int FailsForDown = 2;

    public static string Key(string host, int port) => host.Trim().ToLowerInvariant() + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The routes that are probed: the proxy routes that are switched on, of domains that are switched on, and nothing else. A target is never made up, only read from the stored routes.</summary>
    public static List<ProbedRoute> Routes(Snapshot snapshot)
    {
        var domains = snapshot.Domains.Where(d => d.Enabled).ToDictionary(d => d.Id, d => d.Name);
        var list = new List<ProbedRoute>();
        foreach (var r in snapshot.Routes)
        {
            if (!r.Enabled || r.Kind != RouteKinds.Proxy || string.IsNullOrWhiteSpace(r.UpstreamHost) || r.UpstreamPort is not > 0) continue;
            if (!domains.TryGetValue(r.DomainId, out var domain)) continue;
            list.Add(new ProbedRoute(r.Id, r.Label.Length == 0 ? domain : r.Label + "." + domain, Key(r.UpstreamHost!, r.UpstreamPort.Value)));
        }
        return list;
    }

    /// <summary>The distinct targets of the routes (one probe each, however many routes share it).</summary>
    public static List<string> Targets(IEnumerable<ProbedRoute> routes) => [.. routes.Select(r => r.Target).Distinct(StringComparer.Ordinal)];

    public static (string Host, int Port) Split(string target)
    {
        var i = target.LastIndexOf(':');
        return (target[..i], int.Parse(target[(i + 1)..], System.Globalization.CultureInfo.InvariantCulture));
    }
}
