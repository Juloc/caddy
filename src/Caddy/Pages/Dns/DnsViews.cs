using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Dns;

namespace Caddy.Pages;

/// <summary>Small writers the pages of the DNS tab share: a change in plain words, an error with its fields, and the way back to the tab.</summary>
internal static class DnsText
{
    public static string Tab(Guid domain) => $"/domains/{domain}/dns";

    /// <summary>A change in plain words (<c>dns.created</c>, <c>dns.changed</c>, <c>dns.deleted</c> with the values of the change); the record is named by its whole name (app.example.com), not by the part before the domain.</summary>
    public static void Change(ref Html h, DnsChange c, string domainName) =>
        h.T(c.Code, ("name", DnsRules.FullName(domainName, c.Name)), ("type", c.Type), ("before", c.Before ?? ""), ("after", c.After ?? ""));

    public static void Warning(ref Html h, DnsWarning w) => h.T("warning." + w.Code, "subject", w.Subject);

    /// <summary>What a refusal says: the text of its code, and the texts of the codes of its fields (the zone would not be valid).</summary>
    public static void Refused(ref Html h, Error e)
    {
        if (!h.TryT("err." + e.Code) && !h.TryT("form.error." + e.Code)) h.T("form.error.invalid");
        if (e.Fields is not { Count: > 0 } fields) return;
        foreach (var code in fields.Values.Distinct())
        {
            h.Text(" ");
            if (!h.TryT("form.error." + code)) h.T("form.error.invalid");
        }
    }

    public static string Minutes(int ttlSeconds) => Math.Max(1, (int)Math.Ceiling(ttlSeconds / 60.0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>An error as a danger notice.</summary>
internal sealed class RefusedNotice(Error error) : IComponent
{
    private sealed class Words(Error e) : IComponent { public void Write(ref Html h) => DnsText.Refused(ref h, e); }

    public void Write(ref Html h) => new Notice("danger", new Words(error)).Write(ref h);
}

/// <summary>A list of changes in plain words, one line each.</summary>
internal sealed class ChangeList(IReadOnlyList<DnsChange> changes, string domainName) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/ApplyPage.css");
        h.Open(Tag.Ul); h.Class("changes"u8);
        foreach (var c in changes) { h.Open(Tag.Li); h.Open(Tag.Span); DnsText.Change(ref h, c, domainName); h.Close(Tag.Span); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// What a preview says: the changes in plain words, the warnings (a route answers on the name, the record would no longer point at this proxy), the sentence that the provider is read back afterwards and the undo, and, when a name must be confirmed, the box to tick.
/// The names to confirm travel as hidden fields; the server compares them with its own plan again before anything is sent.
/// </summary>
internal sealed class PreviewBody(DnsPreview preview, string domainName) : IComponent
{
    public void Write(ref Html h)
    {
        new ChangeList(preview.Changes, domainName).Write(ref h);
        if (preview.Warnings.Count > 0)
        {
            h.Open(Tag.Div); h.Class("notice"u8); h.Class("danger"u8); h.Set(Attr.Role, "alert");
            Icon.Write(ref h, Ic.Alert);
            h.Open(Tag.Div); h.Class("notice-text"u8);
            for (var i = 0; i < preview.Warnings.Count; i++) { if (i > 0) h.Text(" "); DnsText.Warning(ref h, preview.Warnings[i]); }
            h.Close(Tag.Div); h.Close(Tag.Div);
        }
        h.Open(Tag.P); h.Class("muted"u8); h.T("dn.what.readback"); h.Close(Tag.P);
        h.Open(Tag.P); h.Class("muted"u8); h.T("dn.what.undo"); h.Close(Tag.P);
        foreach (var name in preview.ConfirmNames) new HiddenField("confirm", name).Write(ref h);
        if (preview.ConfirmNames.Count > 0)
        {
            h.Open(Tag.Label); h.Class("check"u8);
            h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "ack"); h.Set(Attr.Value, "1");
            h.Open(Tag.Span); h.T("dn.ack.names", "names", string.Join(", ", preview.ConfirmNames)); h.Close(Tag.Span);
            h.Close(Tag.Label);
        }
    }
}

/// <summary>What an apply or an undo came to: done and read back, or what differs; and where to look next.</summary>
internal sealed class ResultBody(DnsApplied applied) : IComponent
{
    public void Write(ref Html h)
    {
        new Notice(applied.Result == "applied" ? "ok" : "danger", new T("records.result." + applied.Result)).Write(ref h);
        if (applied.Differing.Count == 0) return;
        h.Use("p/ApplyPage.css");
        h.Open(Tag.Ul); h.Class("changes"u8);
        foreach (var d in applied.Differing) { h.Open(Tag.Li); h.Text(d); h.Close(Tag.Li); }
        h.Close(Tag.Ul);
    }
}
