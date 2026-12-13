using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The state of a route's target as the list and the side panel show it: a dot and a short text ("antwortet · 12 ms", "antwortet nicht · seit 14 Min."), or a pill in the panel. A redirect, a fixed answer and a custom text show their kind instead. The words are always there, so the
/// colour is never the only sign (KIT-05).
/// </summary>
internal static class Health
{
    public static string Dot(TargetState s) => s switch { TargetState.Answers => "ok", TargetState.Errors => "warn", TargetState.Down => "down", _ => "none" };

    public static void Write(ref Html h, TargetStatus? t, DateTimeOffset now, bool pill)
    {
        if (t is null) return;
        if (t.State is TargetState.Redirect or TargetState.Fixed or TargetState.Custom)
        {
            h.Open(Tag.Span); h.Class("rt-quiet"u8); h.T(t.State == TargetState.Redirect ? "rt.type.redirect" : t.State == TargetState.Fixed ? "rt.type.answer" : "rt.type.custom"); h.Close(Tag.Span);
            return;
        }
        if (!pill && t.State is TargetState.Unknown) return;          // "unknown" says nothing: the list leaves the cell empty (a phone row shows only what is known)
        if (pill)
        {
            var (state, icon) = t.State switch { TargetState.Off => ("hidden", Ic.Info), TargetState.Answers => ("ok", Ic.CheckCircle), TargetState.Errors => ("warn", Ic.Alert), TargetState.Down => ("blocked", Ic.XCircle), _ => ("hidden", Ic.Info) };
            StateTag.Write(ref h, state, "rt.health." + Key(t.State), icon: icon, even: false);
            h.Open(Tag.Span); h.Class("rt-health-more"u8); h.Class("rt-quiet"u8); Detail(ref h, t, now, false); h.Close(Tag.Span);
            return;
        }
        h.Open(Tag.Span); h.Class("rt-health"u8);
        h.Open(Tag.Span); h.Class("rt-dot"u8); h.Class(Dot(t.State)); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rt-health-text"u8); h.T("rt.health." + Key(t.State)); Detail(ref h, t, now, true); h.Close(Tag.Span);
        h.Close(Tag.Span);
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
