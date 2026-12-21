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
        var list = new IComponent[rows.Count];
        for (var i = 0; i < list.Length; i++) list[i] = Strip(rows[i]);
        new Card(null, new RowList(list)) { Flush = true }.Write(ref h);
    }

    private Base.Ui.ListRow Strip(DomainRow r)
    {
        var d = r.Domain;
        var lead = new Piece((ref Html h) => CertBadge.Ring(ref h, r.Soonest));
        var name = new Piece((ref Html h) => { h.Open(Tag.A); h.SetUrl(Attr.Href, "/domains/", d.Id); h.Open(Tag.Strong); h.Text(d.Name); h.Close(Tag.Strong); h.Close(Tag.A); });
        // one summary line: plan, proof, the days of the certificate, the routes and the DDNS jobs, each the link to its place
        var sub = new Piece((ref Html h) =>
        {
            h.T(d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short"); h.Text(" · ");
            if (d.Challenge == "dns") { h.Text("DNS"); if (r.ProviderLabel is { } p) { h.Text(" "); h.Text(p); } } else h.Text("HTTP");
            h.Text(" · ");
            h.Open(Tag.A); h.Set(Attr.Href, "/certificates?domain=" + Uri.EscapeDataString(d.Name));
            if (r.Soonest is { DaysLeft: { } days } soon) { if (soon.State == CertificateRules.Expired || days < 0) h.T("cert.state.expired"); else if (days < 1) h.T("cert.last_day"); else h.Plural("cert.days_left", days); }
            else h.T("dp.cert.none");
            h.Close(Tag.A);
            if (r.Routes > 0) { h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, $"/domains/{d.Id}#routes"); h.Plural("dm.routes", r.Routes); h.Close(Tag.A); }
            if (r.Jobs > 0) { h.Text(" · "); h.Open(Tag.A); h.Set(Attr.Href, $"/domains/{d.Id}#ddns"); h.Plural("dp.jobs", r.Jobs); h.Close(Tag.A); }
        });
        var end = new Piece((ref Html h) =>
        {
            if (!d.Enabled) Badge.Write(ref h, "route.filter.off", "");
            if (canEdit) RowAction.Link(ref h, "/domains/", d.Id, "/edit", "dm.edit", Ic.Edit);
        });
        return new Base.Ui.ListRow(lead, name, sub, end);
    }
}
