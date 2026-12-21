using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The state of a route's target as the list and the facts show it: a state tag and a short text ("12 ms", "seit 14 Min."). A redirect, a fixed answer and a custom text show their kind in the tag. The words are always there, so the
/// colour is never the only sign (KIT-05).
/// </summary>
internal static class Health
{
    /// <summary>Every row has the same kind of tag, whatever its state is: an icon and a word of one width; what is not known yet and what has no target to ask say so in it, so no row is without one.</summary>
    public static void Write(ref Html h, TargetStatus? t, DateTimeOffset now)
    {
        if (t is null) return;
        Tag(ref h, t);
        h.Text(" "); Detail(ref h, t, now, false);
    }

    /// <summary>The tag alone, for a short row (the hosts of a domain in the list of domains).</summary>
    public static void Tag(ref Html h, TargetStatus t)
    {
        var (state, icon, key) = t.State switch
        {
            TargetState.Answers => ("ok", Ic.CheckCircle, "rt.health.answers"),
            TargetState.Errors => ("warn", Ic.Alert, "rt.health.errors"),
            TargetState.Down => ("blocked", Ic.XCircle, "rt.health.down"),
            TargetState.Redirect => ("hidden", Ic.External, "rt.type.redirect"),
            TargetState.Fixed => ("hidden", "file", "rt.type.answer"),
            TargetState.Custom => ("hidden", "sliders", "rt.type.custom"),
            TargetState.Off => ("hidden", "power", "rt.health.off"),
            _ => ("hidden", Ic.Clock, "rt.health.unknown"),
        };
        StateTag.Write(ref h, state, key, icon: icon);
    }

    /// <summary>The time of the answer, or how long it has not answered: after the words, with a dot between when <paramref name="lead"/>.</summary>
    private static void Detail(ref Html h, TargetStatus t, DateTimeOffset now, bool lead)
    {
        if (t.State is TargetState.Answers or TargetState.Errors && t.Ms is { } ms) { if (lead) h.Text(" · "); h.Text(ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u00a0ms"); }
        else if (t.State == TargetState.Down && t.Since is { } since)
        {
            if (lead) h.Text(" · ");
            var span = now - since;
            if (span.TotalMinutes < 60) h.Plural("rt.down.min", Math.Max(1, (int)span.TotalMinutes));
            else if (span.TotalHours < 48) h.Plural("rt.down.hour", (int)span.TotalHours);
            else h.Plural("rt.down.day", (int)span.TotalDays);
        }
    }
}
