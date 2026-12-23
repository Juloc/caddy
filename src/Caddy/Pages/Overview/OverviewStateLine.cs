using System.Globalization;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// What the line under the heading says: its colour (red for a fault, amber for what waits or runs out, green else), one sentence, a quiet addition, and at most one button. <paramref name="Second"/> is the other step of a state that has two
/// (go back after a failed apply, apply what waits while a route is down): it stands under the line.
/// </summary>
internal sealed record OverviewStateLine(NoticeKind Kind, IComponent Title, IComponent? Detail, IComponent? Action, IComponent? Second = null)
{
    /// <summary>The worst thing first; null while nothing is known of the proxy.</summary>
    public static OverviewStateLine? Of(HeadAnswer head, OverviewData data, bool canApply)
    {
        if (head.View is not { } view) return null;
        var s = view.Status;
        var down = head.Down.Count;
        var certs = Certificates(data);         // the numbers of the card and of the rows below, so the page never says two things

        // the proxy itself: nothing is said about routes and certificates while it is not known what it does
        if (!s.Reachable || s.Banner is "failed" or "unknown")
            return new(NoticeKind.Danger, new T(!s.Reachable ? "ov.fault" : s.Banner == "failed" ? "ov.failed" : "ov.unknown"),
                s.AppliedAt is { } good ? new SayAt("ov.last_good", "time", good) : null, Recheck(),
                s.LiveRevisionId is { } live && canApply ? new LinkButton("/apply/back/" + live.ToString("D"), "ov.rollback", ButtonKind.Quiet) : null);
        if (s.Banner == "empty") return new(NoticeKind.Danger, new T("ov.empty"), new T("ov.empty.sub"), canApply ? Apply("ov.restore", ButtonKind.Primary) : null);

        if (down > 0)
            return new(NoticeKind.Danger, Count("ov.down", down), Join(Reach(head), certs, s.PendingChanges > 0 ? Count("ov.pending", s.PendingChanges) : null), Recheck(),
                canApply && (s.PendingChanges > 0 || s.Drift || s.ConfigBehind) ? Apply("ov.apply", ButtonKind.Quiet) : null);

        var apply = canApply ? Apply("ov.apply", ButtonKind.Primary) : null;
        var facts = Join(Reach(head), certs ?? Valid(data.CertsDelivered));
        if (s.PendingChanges > 0) return new(NoticeKind.Warn, Count("ov.pending", s.PendingChanges), facts, apply);
        if (s.Drift) return new(NoticeKind.Warn, new T("ov.drift"), facts, apply);
        if (s.ConfigBehind) return new(NoticeKind.Warn, new T("ov.config_behind"), new T("ov.config_behind.sub"), apply);
        if (data.CertsExpired > 0) return new(NoticeKind.Warn, Count("ov.expired", data.CertsExpired), Join(Reach(head), Soon(data.CertsExpiring - data.CertsExpired)), null);
        if (data.CertsExpiring > 0) return new(NoticeKind.Warn, Count("ov.expiring", data.CertsExpiring), Reach(head), null);
        if (data.JobsTrouble > 0) return new(NoticeKind.Warn, new T("ov.ddns_trouble"), facts, null);
        if (s.LiveRevisionId is null && view.Routes == 0) return new(NoticeKind.Ok, new T("ov.ready"), new T("ov.no_route"), null);
        return new(NoticeKind.Ok, new T("ov.ok"), facts, null);
    }

    private static PostButton Recheck() => new("/overview/recheck", "ov.recheck") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Refresh };

    private static LinkButton Apply(string textKey, ButtonKind kind) => new("/apply", textKey, kind) { IconName = Ic.Check };

    // the parts of the addition: one that is zero or not known yet is left out
    private static IComponent? Reach(HeadAnswer head)
    {
        var ok = head.Probed - head.Down.Count;
        return ok <= 0 ? null : head.Down.Count == 0 ? Count("ov.state.reach", ok)
            : new Say("ov.state.reach_some", ("ok", ok.ToString(CultureInfo.InvariantCulture)), ("all", head.Probed.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>What is to be said of certificates that have run out or will soon; null when there is none.</summary>
    private static IComponent? Certificates(OverviewData data) =>
        Join(data.CertsExpired > 0 ? Count("ov.expired", data.CertsExpired) : null, Soon(data.CertsExpiring - data.CertsExpired));

    private static IComponent? Soon(int n) => n > 0 ? Count("ov.state.expiring", n) : null;

    private static IComponent? Valid(int n) => n > 0 ? Count("ov.state.certs", n) : null;

    private static Piece Count(string key, int n) => new((ref Html h) => h.Plural(key, n));

    private static IComponent? Join(params IComponent?[] parts)
    {
        var said = parts.OfType<IComponent>().ToArray();
        return said.Length == 0 ? null : new Piece((ref Html h) => { for (var i = 0; i < said.Length; i++) { if (i > 0) h.Text(", "); said[i].Write(ref h); } });
    }
}
