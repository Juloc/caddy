using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// What every page of one domain shares: the heading (the name, the way back, "Edit"), the facts under it (provider, proof and plan, the certificate that runs out first, the extra wildcards, the routes, the DDNS address) and the tabs
/// DNS | Certificates | DDNS | Routes, which are pages of their own (a tab is a link, so each costs its own read and works without script).
/// </summary>
internal static class DomainFrame
{
    public const string Dns = "dns", Certs = "certs", Ddns = "ddns", Routes = "routes";

    public static void Add(PageBody page, DomainHead head, string tab, bool canEdit)
    {
        var id = head.Domain.Id;
        page.TitleOf(head.Domain.Name).Back("/domains").Layout("stack cx-title");
        if (canEdit) page.Action(new LinkButton($"/domains/{id}/edit", "dp.edit", ButtonKind.Tonal) { IconName = Ic.Edit, IconOnly = true });
        page.Add(new DomainFacts(head));
        page.Add(new Tabs("dp.tabs",
            new NavLink($"/domains/{id}/dns", "dm.part.dns", tab == Dns),
            new NavLink($"/domains/{id}/certs", "dm.part.certs", tab == Certs),
            new NavLink($"/domains/{id}/ddns", "dm.part.ddns", tab == Ddns),
            new NavLink($"/domains/{id}/routes", "nav.routes", tab == Routes)));
    }
}

/// <summary>The certificate of a domain as a badge: how long it lasts, in the colour of its state (the same rules as the certificate list), or "pending" while none was served yet.</summary>
internal static class CertBadge
{
    public static void Write(ref Html h, CertificateRow? c, bool withDate)
    {
        if (c is null || c.State == CertificateRules.Missing) { Badge.Write(ref h, "cert.state.missing", ""); return; }
        var kind = c.State switch { CertificateRules.Ok => "ok", CertificateRules.Warning => "warn", _ => "danger" };
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(kind);
        if (c.State == CertificateRules.Expired || c.DaysLeft is < 0) h.T("cert.state.expired");
        else if (c.DaysLeft is < 1) h.T("cert.last_day");
        else h.Plural("cert.days_left", c.DaysLeft ?? 0);
        h.Close(Tag.Span);
        if (withDate && c.NotAfter is { } until) { h.Open(Tag.Span); h.Class("muted"u8); h.Class("dm-until"u8); h.On(until); h.Close(Tag.Span); }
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
        h.Use("p/DomainFacts.css");
        h.Open(Tag.Div); h.Class("dm-head"u8);
        h.Open(Tag.P); h.Class("muted"u8); h.Class("dm-line"u8);
        if (head.ProviderLabel is { } provider) { h.Text(provider); h.Text(" · "); }
        h.T(d.Challenge == "dns" ? "dp.proof.dns" : "dp.proof.http"); h.Text(" · "); h.T(d.CertPlan == "wildcard" ? "dp.plan.wildcard" : "dp.plan.single");
        h.Close(Tag.P);
        h.Open(Tag.Div); h.Class("dm-facts"u8);
        if (head.Soonest is { NotAfter: { } until } soon)
        {
            h.Open(Tag.Span); h.Class("badge"u8); h.Class(soon.State switch { CertificateRules.Ok => "ok", CertificateRules.Warning => "warn", _ => "danger" });
            h.T(soon.DaysLeft is < 0 ? "dp.cert.expired_on" : "dp.cert.until_on"); h.Text(" "); h.On(until);
            h.Close(Tag.Span);
        }
        else Badge.Write(ref h, "dp.cert.none", "");
        foreach (var label in d.Extra) { h.Open(Tag.Span); h.Class("badge"u8); h.Class("accent"u8); h.Text("*."); h.Text(label); h.Text("."); h.Text(d.Name); h.Close(Tag.Span); }
        h.Open(Tag.Span); h.Class("badge"u8); h.Plural("dm.routes", head.Routes); h.Close(Tag.Span);
        if (head.DdnsValue is { } ddns) { h.Open(Tag.Span); h.Class("badge"u8); h.Class("ok"u8); h.Text("DDNS "); h.Text(ddns); h.Close(Tag.Span); }
        else Badge.Write(ref h, "dp.ddns.none", "");
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", "");
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
