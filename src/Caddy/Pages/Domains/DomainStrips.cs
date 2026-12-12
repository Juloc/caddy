using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains as strips (docs/REDESIGN.md, Domains): one strip per domain with its head on top (the ring, the name, quiet chips for the plan, the proof and the routes, then "Edit") and below it three parts side by side, each a link to its place (the certificates list filtered to the domain, the sections of the domain page):
/// the certificate that runs out first, the routes and the DDNS jobs. On a phone a strip is one compact card and the parts are three chips to tap. Everything comes from the one read of the list (no call per strip).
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
        h.Open(Tag.Span); h.Class("dm-chips"u8);
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", "");
        Badge.Write(ref h, d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short", "");
        h.Open(Tag.Span); h.Class("muted"u8);
        if (d.Challenge == "dns") { h.Text("DNS"); if (r.ProviderLabel is { } p) { h.Text(" · "); h.Text(p); } } else h.Text("HTTP");
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        if (canEdit) RowAction.Link(ref h, "/domains/", d.Id, "/edit", "dm.edit", Ic.Edit);
        h.Close(Tag.Div);

        h.Open(Tag.Div); h.Class("dm-strip-parts"u8);
        Part(ref h, "/certificates?domain=" + Uri.EscapeDataString(d.Name), "dm.part.certs", (ref Html x) =>
        {
            CertBadge.Write(ref x, r.Soonest, false);
            if (r.Soonest is { NotAfter: { } until }) { x.Open(Tag.Span); x.Class("muted"u8); x.Class("dm-until"u8); x.On(until); x.Close(Tag.Span); }
        });
        Part(ref h, $"/domains/{d.Id}#routes", "nav.routes", (ref Html x) => { x.Open(Tag.Span); if (r.Routes == 0) x.Class("muted"u8); x.Plural("dm.routes", r.Routes); x.Close(Tag.Span); });
        Part(ref h, $"/domains/{d.Id}#ddns", "dm.part.ddns", (ref Html x) =>
        {
            x.Open(Tag.Span); if (r.Jobs == 0) x.Class("muted"u8);
            if (r.Jobs > 0) x.Plural("dp.jobs", r.Jobs); else x.T("dp.ddns.none_short");
            x.Close(Tag.Span);
        });
        h.Close(Tag.Div);
        h.Close(Tag.Li);
    }

    private delegate void Fill(ref Html h);

    private static void Part(ref Html h, string href, string labelKey, Fill fill)
    {
        h.Open(Tag.A); h.Class("dm-part"u8); h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("dm-part-k"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("dm-part-v"u8); fill(ref h); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}
