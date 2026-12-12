using Caddy.Statistics;

namespace Caddy.Proxy;

/// <summary>The state a route shows: answers (green), errors (yellow), does not answer (red), unknown (grey), and the kinds of route that have no target to ask.</summary>
public enum TargetState { Answers, Errors, Down, Unknown, Redirect, Fixed, Custom, Off }

public sealed record TargetStatus(TargetState State, int? Ms = null, DateTimeOffset? Since = null)
{
    public static TargetStatus Unknown => new(TargetState.Unknown);
}

/// <summary>The pure rule that makes the probe and the access log one state.</summary>
public static class TargetRules
{
    public const int ErrorLimit = 5;
    public static readonly TimeSpan GoodWindow = TimeSpan.FromMinutes(10);
    public const int FailsForDown = 2;

    /// <summary>
    /// The one state of a route. A route that redirects or answers by itself shows its kind. A proxy route: "answers" when the probe took the connection or the log shows an answer of the upstream itself (see HostActivity.IsUpstreamAnswer) in the last ten minutes (the app cannot reach every network the proxy
    /// reaches, so the log can say what the probe cannot); "errors" when it answers but five upstream errors (502, 503, 504) came in fifteen minutes; "does not answer" after two probes in a row failed and no good answer is in the log for ten minutes; else unknown
    /// (no probe yet, one failure, a name that does not resolve). A route that is switched off (or of a switched-off domain) is "off": it is not probed, so nothing is said of its target.
    /// </summary>
    public static TargetStatus Combine(string kind, ProbeState? probe, HostSignal signal, DateTimeOffset now, bool active = true)
    {
        if (!active) return new(TargetState.Off);
        if (kind == RouteKinds.Redirect) return new(TargetState.Redirect);
        if (kind == RouteKinds.Answer) return new(TargetState.Fixed);
        if (kind != RouteKinds.Proxy) return new(TargetState.Custom);
        var recentGood = signal.LastGood is { } good && now - good <= GoodWindow;
        var probeOk = probe is { Last: ProbeResult.Ok };
        if (probeOk || recentGood)
        {
            var ms = probeOk ? probe!.Ms : (int?)null;
            return signal.UpstreamErrors >= ErrorLimit ? new(TargetState.Errors, ms) : new(TargetState.Answers, ms);
        }
        if (probe is { Last: ProbeResult.Failed, Fails: >= FailsForDown }) return new(TargetState.Down, null, probe.FailingSince);
        return TargetStatus.Unknown;
    }
}
