using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains as strips (docs/REDESIGN.md, Domains): one strip per domain with its head on top (the ring, the name, "Edit") and below it one summary line: the plan and the proof, then the certificate days, the routes and the DDNS jobs, each a link to its place
/// (the certificates list filtered to the domain, the sections of the domain page); what is zero is left out. Everything comes from the one read of the list (no call per strip).
/// </summary>
// stopgap: belongs in base (CODE-07): a list of strips with a head and linked parts is a part other apps will want.
internal sealed class DomainStrips(IReadOnlyList<DomainRow> rows, bool canEdit) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/DomainsPage.css");
        h.Open(Tag.Ul); h.Class("dm-strips"u8); h.AttrT(Attr.AriaLabel, "nav.domains");
        foreach (var r in rows) Strip(ref h, r);
        h.Close(Tag.Ul);
    }

    private void Strip(ref Html h, DomainRow r)
    {
        var d = r.Domain;
        h.Open(Tag.Li); h.Class("dm-strip"u8); if (!d.Enabled) h.Class("off"u8);
        h.Open(Tag.Div); h.Class("dm-strip-head"u8);
        h.Open(Tag.A); h.Class("dm-strip-name"u8); h.SetUrl(Attr.Href, "/domains/", d.Id);
        CertBadge.Ring(ref h, r.Soonest);
        h.Open(Tag.Strong); h.Text(d.Name); h.Close(Tag.Strong);
        h.Close(Tag.A);
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", "");
        if (canEdit) RowAction.Link(ref h, "/domains/", d.Id, "/edit", "dm.edit", Ic.Edit);
        h.Close(Tag.Div);

        // one summary line: plan, proof, the days of the certificate, the routes and the DDNS jobs, each the link to its place
        h.Open(Tag.P); h.Class("muted"u8); h.Class("dm-sum"u8);
        h.T(d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short"); h.Text(" · ");
        if (d.Challenge == "dns") { h.Text("DNS"); if (r.ProviderLabel is { } p) { h.Text(" "); h.Text(p); } } else h.Text("HTTP");
        h.Text(" · ");
        h.Open(Tag.A); h.Set(Attr.Href, "/certificates?domain=" + Uri.EscapeDataString(d.Name));
        if (r.Soonest is { DaysLeft: { } days } soon) { if (soon.State == CertificateRules.Expired || days < 0) h.T("cert.state.expired"); else if (days < 1) h.T("cert.last_day"); else h.Plural("cert.days_left", days); }
        else h.T("dp.cert.none");
        h.Close(Tag.A);
        if (r.Routes > 0) { h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, $"/domains/{d.Id}#routes"); h.Plural("dm.routes", r.Routes); h.Close(Tag.A); }
        if (r.Jobs > 0) { h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, $"/domains/{d.Id}#ddns"); h.Plural("dp.jobs", r.Jobs); h.Close(Tag.A); }
        h.Close(Tag.P);
        h.Close(Tag.Li);
    }
}
