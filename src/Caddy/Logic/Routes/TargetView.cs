using Caddy.Statistics;

namespace Caddy.Proxy;

/// <summary>
/// What the pages ask about the state of a route's target: the probe (<see cref="TargetProbes"/>) and the access log's per-host signal (<see cref="HostActivity"/>) put together by <see cref="TargetRules.Combine"/>, plus the routes that do not answer (the filter and the overview).
/// Memory only; it costs the database nothing.
/// </summary>
public sealed class TargetView(TargetProbes probes, HostActivity activity, TimeProvider clock)
{
    public TargetStatus Of(RouteData route, string host, bool domainEnabled = true)
    {
        var probe = route.Kind == RouteKinds.Proxy && route.UpstreamHost is { } up && route.UpstreamPort is { } port ? probes.Get(TargetProbeRules.Key(up, port)) : null;
        return TargetRules.Combine(route.Kind, probe, route.Kind == RouteKinds.Proxy ? activity.Get(host) : HostSignal.None, clock.GetUtcNow(), route.Enabled && domainEnabled);
    }

    /// <summary>The ids of the routes that do not answer, among the routes the last probe round read.</summary>
    public HashSet<Guid> DownIds()
    {
        var now = clock.GetUtcNow();
        var ids = new HashSet<Guid>();
        foreach (var r in probes.Routes)
            if (TargetRules.Combine(RouteKinds.Proxy, probes.Get(r.Target), activity.Get(r.Host), now).State == TargetState.Down) ids.Add(r.Id);
        return ids;
    }

    /// <summary>What the notices need per probed route: its state and, when it does not answer, since when (the probe's first failure of this outage).</summary>
    public IReadOnlyList<(ProbedRoute Route, TargetStatus Status)> States()
    {
        var now = clock.GetUtcNow();
        return [.. probes.Routes.Select(r => (r, TargetRules.Combine(RouteKinds.Proxy, probes.Get(r.Target), activity.Get(r.Host), now)))];
    }
}
