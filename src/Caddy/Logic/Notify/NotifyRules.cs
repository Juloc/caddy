using Caddy.Proxy;

namespace Caddy.Notify;

/// <summary>What a target needs: nothing, a warning that it does not answer, or the word that it answers again.</summary>
public enum TargetCall { Nothing, Down, Back }

/// <summary>What a certificate needs: nothing, a warning that it ran out, or a warning that it runs out soon.</summary>
public enum CertCall { Nothing, Expired, RunsOut }

/// <summary>
/// The pure rules of the notices (docs/DECISIONS.md, "Notices"): when a target or a certificate is worth telling an administrator about, and when it was told already. No clock, no database: the round that sends reads what the rules need and
/// keeps the "told" state in the table <c>notify_told</c>.
/// </summary>
public static class NotifyRules
{
    /// <summary>A target is "down" for a warning only after it has not answered for this long (a short blip says nothing). The pages show it red earlier (two failed probes); a person is not woken for that.</summary>
    public static readonly TimeSpan DownAfter = TimeSpan.FromMinutes(5);

    /// <summary>A certificate is warned about below this many days left. Caddy renews at 30 days left, so with fewer than 14 the renewal has been failing for two weeks.</summary>
    public const int CertDays = 14;

    /// <summary>
    /// One warning per outage and one "answers again" after a warning. <paramref name="state"/> is the page's own state of the route (<see cref="TargetRules.Combine"/>), <paramref name="since"/> the first failed probe of this outage,
    /// <paramref name="told"/> whether the warning of this outage went out. A state that says nothing (unknown, off) changes nothing: no warning, and no "answers again" for a target that is only not asked at the moment.
    /// </summary>
    public static TargetCall Target(TargetState state, DateTimeOffset? since, DateTimeOffset now, bool told) => state switch
    {
        TargetState.Down => !told && since is { } s && now - s >= DownAfter ? TargetCall.Down : TargetCall.Nothing,
        TargetState.Answers or TargetState.Errors => told ? TargetCall.Back : TargetCall.Nothing,
        _ => TargetCall.Nothing,
    };

    /// <summary>
    /// A certificate that is expired, or has fewer than <see cref="CertDays"/> days left, is told once per day (<paramref name="toldOn"/> is the day of the last notice, null when none): the notice of the next day has the same key and replaces the earlier.
    /// A certificate without a date (not fetched yet) says nothing here.
    /// </summary>
    public static CertCall Certificate(DateTimeOffset? notAfter, DateTimeOffset now, DateOnly? toldOn)
    {
        if (notAfter is not { } end) return CertCall.Nothing;
        if (toldOn is { } day && day == Day(now)) return CertCall.Nothing;
        if (end <= now) return CertCall.Expired;
        return (end - now).TotalDays < CertDays ? CertCall.RunsOut : CertCall.Nothing;
    }

    /// <summary>When a round has this many things to tell of one sort (a server or a network that is down takes many targets at once), they are ONE notice, not one each.</summary>
    public const int GroupFrom = 3;

    /// <summary>How many names the notice of a group lists before "and n more".</summary>
    public const int NamedInGroup = 3;

    public static bool Grouped(int count) => count >= GroupFrom;

    /// <summary>The day of a moment, in UTC (the "once a day" counts in the same day everywhere).</summary>
    public static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);
}
