using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The state of a route's target as the list and the facts show it: a state tag and a short text ("12 ms", "seit 14 Min."). A redirect, a fixed answer and a custom text show their kind instead. The words are always there, so the
/// colour is never the only sign (KIT-05).
/// </summary>
internal static class Health
{
    public static void Write(ref Html h, TargetStatus? t, DateTimeOffset now, bool pill)
    {
        if (t is null) return;
        if (t.State is TargetState.Redirect or TargetState.Fixed or TargetState.Custom)
        {
            h.T(t.State == TargetState.Redirect ? "rt.type.redirect" : t.State == TargetState.Fixed ? "rt.type.answer" : "rt.type.custom");
            return;
        }
        if (!pill && t.State is TargetState.Unknown) return;          // "unknown" says nothing: the list leaves the cell empty (a phone row shows only what is known)
        var (state, icon) = t.State switch { TargetState.Off => ("hidden", Ic.Info), TargetState.Answers => ("ok", Ic.CheckCircle), TargetState.Errors => ("warn", Ic.Alert), TargetState.Down => ("blocked", Ic.XCircle), _ => ("hidden", Ic.Info) };
        StateTag.Write(ref h, state, "rt.health." + Key(t.State), icon: icon, even: false);
        h.Text(" "); Detail(ref h, t, now, false);
    }

    private static string Key(TargetState s) => s switch { TargetState.Off => "off", TargetState.Answers => "answers", TargetState.Errors => "errors", TargetState.Down => "down", _ => "unknown" };

    /// <summary>The time of the answer, or how long it has not answered: after the words, with a dot between when <paramref name="lead"/>.</summary>
    private static void Detail(ref Html h, TargetStatus t, DateTimeOffset now, bool lead)
    {
        if (t.State is TargetState.Answers or TargetState.Errors && t.Ms is { } ms) { if (lead) h.Text(" · "); h.Text(ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms"); }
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
