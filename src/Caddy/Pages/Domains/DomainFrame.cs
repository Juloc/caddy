using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>What the page of a domain shows at its top: the heading (the name, the way back, one "Edit" that never changes) and the facts under it (provider, proof and plan, the certificate that runs out first, the extra wildcards, the routes, the DDNS address). The rest of the page is sections (user test C11).</summary>
internal static class DomainFrame
{
    public static void Add(PageBody page, DomainHead head, bool canEdit, params IComponent[] more)
    {
        var id = head.Domain.Id;
        page.TitleOf(head.Domain.Name).Back("/domains").Layout("stack l");
        // all actions of the page in ONE bar: the one main step (Edit), then the others
        List<IComponent> actions = [];
        if (canEdit) actions.Add(new LinkButton($"/domains/{id}/edit", "dp.edit", ButtonKind.Primary) { IconName = Ic.Edit });
        actions.AddRange(more);
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]));
        page.Add(new DomainFacts(head));
    }
}

/// <summary>The certificate of a domain as a badge: how long it lasts, in the colour of its state (the same rules as the certificate list), or "pending" while none was served yet.</summary>
internal static class CertBadge
{
    public static void Write(ref Html h, CertificateRow? c)
    {
        if (c is null || c.State == CertificateRules.Missing) { Badge.Write(ref h, "cert.state.missing", ""); return; }
        var kind = c.State switch { CertificateRules.Ok => "ok", CertificateRules.Warning => "warn", _ => "danger" };
        BadgeText.Open(ref h, kind);
        if (c.State == CertificateRules.Expired || c.DaysLeft is < 0) h.T("cert.state.expired");
        else if (c.DaysLeft is < 1) h.T("cert.last_day");
        else h.Plural("cert.days_left", c.DaysLeft ?? 0);
        BadgeText.Close(ref h);
    }

    /// <summary>The ring of the list: the days until the certificate that runs out first, out of 90 (the span of a certificate), in the colour of its state; a dash while there is none.</summary>
    public static void Ring(ref Html h, CertificateRow? c)
    {
        if (c is null || c.DaysLeft is not { } days) { new Ring(0, 1) { Text = "–" }.Write(ref h); return; }
        var state = c.State switch { CertificateRules.Ok => "", CertificateRules.Warning => "warn", _ => "danger" };
        new Ring(Math.Max(0, days), 90) { State = state, Text = days < 0 ? "!" : days.ToString(System.Globalization.CultureInfo.InvariantCulture) }.Write(ref h);
    }
}

/// <summary>The line under the name of a domain and its facts as small badges.</summary>
internal sealed class DomainFacts(DomainHead head) : IComponent
{
    public void Write(ref Html h)
    {
        var d = head.Domain;
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
        new Muted(new Piece((ref Html w) =>
        {
            if (head.ProviderLabel is { } provider) { w.Text(provider); w.Text(" · "); }
            w.T(d.Challenge == "dns" ? "dp.proof.dns" : "dp.proof.http"); w.Text(" · "); w.T(d.CertPlan == "wildcard" ? "dp.plan.wildcard" : "dp.plan.single");
        })).Write(ref h);
        h.Open(Tag.Div); h.Class("cluster"u8);
        if (head.Soonest is { NotAfter: { } until } soon)
        {
            BadgeText.Open(ref h, soon.State switch { CertificateRules.Ok => "ok", CertificateRules.Warning => "warn", _ => "danger" });
            h.T(soon.DaysLeft is < 0 ? "dp.cert.expired_on" : "dp.cert.until_on"); h.Text(" "); h.On(until);
            BadgeText.Close(ref h);
        }
        else Badge.Write(ref h, "dp.cert.none", "");
        foreach (var label in d.Extra) { BadgeText.Open(ref h, "accent"); h.Text("*."); h.Text(label); h.Text("."); h.Text(d.Name); BadgeText.Close(ref h); }
        BadgeText.Open(ref h, ""); h.Plural("dm.routes", head.Routes); BadgeText.Close(ref h);
        if (head.DdnsValue is { } ddns) { BadgeText.Open(ref h, "ok"); h.Text("DDNS "); h.Text(ddns); BadgeText.Close(ref h); }
        else Badge.Write(ref h, "dp.ddns.none", "");
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", "");
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// A badge whose text is not one fixed key (a plural, a date, a name): the same markup as base's <see cref="Badge"/> (its class and icon of the kind), around text the caller writes.
/// </summary>
// stopgap: belongs in base (CODE-07): Badge takes only a text key; a badge with a count, a date or a name needs a text or content form of it.
internal static class BadgeText
{
    public static void Open(ref Html h, string kind)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(Badge.ClassOf(kind));
        if (Badge.IconOf(kind) is { Length: > 0 } icon) Icon.Write(ref h, icon);
    }

    public static void Close(ref Html h) => h.Close(Tag.Span);
}
