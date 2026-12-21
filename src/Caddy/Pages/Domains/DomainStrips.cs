using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains as flat cards, one under the other over the whole width: the name with its plan and the state of its certificate at the left, three numbers that lead on at the right (routes, targets that do not answer, DDNS jobs), so the numbers of all
/// domains stand under each other. The hosts are the routes page's. Everything comes from the one read of the list (no call per card).
/// </summary>
internal sealed class DomainStrips(IReadOnlyList<DomainRow> rows, bool canEdit) : IComponent
{
    public void Write(ref Html h)
    {
        var cards = new IComponent[rows.Count];
        for (var i = 0; i < cards.Length; i++) cards[i] = Of(rows[i]);
        new El(Tag.Div, cards).Class("stack").Write(ref h);
    }

    private Card Of(DomainRow r)
    {
        var d = r.Domain;
        var numbers = new NumberTrio(
            new(new Text(Number(r.Routes)), new T("dm.n.routes"), "/routes?q=" + Uri.EscapeDataString(d.Name)),
            new(new Text(Number(r.Down)), new T("dm.n.down"), r.Down > 0 ? "/routes?f=down&q=" + Uri.EscapeDataString(d.Name) : null),
            new(new Text(Number(r.Jobs)), new T("dm.n.jobs"), $"/domains/{d.Id}#ddns"));
        return new Card(null, new El(Tag.Div,
            new El(Tag.Div, new PanelRow((1, new Piece((ref Html h) => Head(ref h, r))), (1, numbers))).Class("grow"),
            canEdit ? new Piece((ref Html h) => RowAction.Link(ref h, "/domains/", d.Id, "/edit", "dm.edit", Ic.Edit)) : new Text("")).Class("line"));
    }

    /// <summary>The name with the state of its certificate beside it (and "Off"), the plan and the proof under it.</summary>
    private static void Head(ref Html h, DomainRow r)
    {
        var d = r.Domain;
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.Div); h.Class("cluster"u8);
        h.Open(Tag.H2); h.Open(Tag.A); h.SetUrl(Attr.Href, "/domains/", d.Id); new AddressText(d.Name).Write(ref h); h.Close(Tag.A); h.Close(Tag.H2);
        CertBadge.Until(ref h, r.Soonest);
        if (!d.Enabled) Badge.Write(ref h, "route.filter.off", BadgeKind.No, "power");
        h.Close(Tag.Div);
        new Muted(new Piece((ref Html w) =>
        {
            w.T(d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short"); w.Text(" · ");
            if (d.Challenge == "dns") { w.Text("DNS"); if (r.ProviderLabel is { } p) { w.Text(" "); w.Text(p); } } else w.Text("HTTP");
        })).Write(ref h);
        h.Close(Tag.Div);
    }

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
