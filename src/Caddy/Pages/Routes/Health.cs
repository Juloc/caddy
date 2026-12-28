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

    /// <summary>Whether the target answers, as ONE tag: the time when it does, else the words (the list of routes and the cards of the domains and apps).</summary>
    public static void Pill(ref Html h, TargetStatus t)
    {
        // a redirect, a fixed answer and a custom text have no target to ask; what they are is said elsewhere
        if (t.State is TargetState.Redirect or TargetState.Fixed or TargetState.Custom) { new Muted(new T("rt.short.noneed")) { Inline = true }.Write(ref h); return; }
        if (t.State is not (TargetState.Answers or TargetState.Down or TargetState.Errors)) { Tag(ref h, t); return; }
        var ms = t.Ms is { } time ? time.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u00a0ms" : null;
        var (state, icon, word) = t.State switch
        {
            TargetState.Answers => ("ok", Ic.CheckCircle, h.Plain("rt.health.answers")),
            TargetState.Errors => ("warn", Ic.Alert, h.Plain("rt.health.errors")),
            _ => ("blocked", Ic.XCircle, h.Plain("rt.short.down")),
        };
        var title = word;
        if (t.State != TargetState.Down && ms is not null) title = word + " · " + ms;
        else if (t.State == TargetState.Down && t.Since is { } since) title = word + " · " + Lasting(h, h.Context.Now - since);
        h.Open(Base.Ui.Tag.Span); h.Set(Attr.Title, title);
        StateTag.Write(ref h, state, text: t.State == TargetState.Answers ? ms ?? word : word, icon: icon, even: false);
        h.Close(Base.Ui.Tag.Span);

        static string Lasting(in Html h, TimeSpan span)
        {
            var (key, n) = span.TotalMinutes < 60 ? ("rt.down.min", Math.Max(1, (int)span.TotalMinutes)) : span.TotalHours < 48 ? ("rt.down.hour", (int)span.TotalHours) : ("rt.down.day", (int)span.TotalDays);
            return h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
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
