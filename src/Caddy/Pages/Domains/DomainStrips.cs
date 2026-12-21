using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains as cards, two beside each other on a computer: the ring with the days of the certificate, the name and how it is proved, the state in tags, the numbers that lead on (routes, targets that do not answer, DDNS jobs) and the first hosts
/// with the state of their targets. Everything comes from the one read of the list (no call per card).
/// </summary>
internal sealed class DomainStrips(IReadOnlyList<DomainRow> rows, bool canEdit) : IComponent
{
    public void Write(ref Html h)
    {
        var cards = new IComponent[rows.Count];
        for (var i = 0; i < cards.Length; i++) cards[i] = Of(rows[i]);
        new El(Tag.Div, cards).Class("page").Class("columns").Write(ref h);
    }

    private Card Of(DomainRow r)
    {
        var d = r.Domain;
        var parts = new List<IComponent> { new Piece((ref Html h) => Head(ref h, r)), new Piece((ref Html h) => State(ref h, r)) };
        List<TrioItem> numbers = [new(new Text(Number(r.Routes)), new T("dm.n.routes"), "/routes?q=" + Uri.EscapeDataString(d.Name)), new(new Text(Number(r.Down)), new T("dm.n.down"), r.Down > 0 ? "/routes?f=down" : null)];
        if (d.Challenge == "dns" || r.Jobs > 0) numbers.Add(new(new Text(Number(r.Jobs)), new T("dm.n.jobs"), $"/domains/{d.Id}#ddns"));
        parts.Add(new NumberTrio([.. numbers]));
        if (r.Hosts is { Count: > 0 } hosts)
        {
            parts.Add(new RowList([.. hosts.Select(x => Host(d, x))]) { Variant = ListVariant.Dense });
            if (r.Routes > hosts.Count) parts.Add(new MoreLink("/routes?q=" + Uri.EscapeDataString(d.Name), "dm.all_routes"));
        }
        else parts.Add(new Muted("dm.no_routes"));
        return new Card(null, new El(Tag.Div, [.. parts]).Class("stack"));
    }

    /// <summary>The ring, the name with the plan and the proof under it, and "Edit" at the right.</summary>
    private void Head(ref Html h, DomainRow r)
    {
        var d = r.Domain;
        h.Open(Tag.Div); h.Class("line"u8);
        CertBadge.Ring(ref h, r.Soonest);
        h.Open(Tag.Div); h.Class("grow"u8);
        h.Open(Tag.H2); h.Open(Tag.A); h.SetUrl(Attr.Href, "/domains/", d.Id); new AddressText(d.Name).Write(ref h); h.Close(Tag.A); h.Close(Tag.H2);
        new Muted(new Piece((ref Html w) =>
        {
            w.T(d.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short"); w.Text(" · ");
            if (d.Challenge == "dns") { w.Text("DNS"); if (r.ProviderLabel is { } p) { w.Text(" "); w.Text(p); } } else w.Text("HTTP");
        })).Write(ref h);
        h.Close(Tag.Div);
        if (canEdit) RowAction.Link(ref h, "/domains/", d.Id, "/edit", "dm.edit", Ic.Edit);
        h.Close(Tag.Div);
    }

    /// <summary>The states of the domain, each a tag with its word: the certificate, targets that do not answer, and "Off".</summary>
    private static void State(ref Html h, DomainRow r)
    {
        h.Open(Tag.Div); h.Class("cluster"u8);
        CertBadge.Write(ref h, r.Soonest);
        if (!r.Domain.Enabled) Badge.Write(ref h, "route.filter.off", BadgeKind.No, "power");
        h.Close(Tag.Div);
    }

    private static Base.Ui.ListRow Host(DomainData d, DomainHost x)
    {
        var name = new Piece((ref Html h) =>
        {
            h.Open(Tag.Strong); new AddressText(x.Label.Length == 0 ? d.Name : x.Label).Write(ref h); h.Close(Tag.Strong);
            if (x.Label.Length > 0) new Muted(new AddressText("." + d.Name)) { Inline = true }.Write(ref h);
            if (x.Path != "/") { h.Text(" "); new MonoText(new AddressText(x.Path)).Write(ref h); }
        });
        return new Base.Ui.ListRow(null, name, null, new Piece((ref Html h) => Health.Tag(ref h, x.Target))) { Href = "/routes/" + x.RouteId.ToString("D") };
    }

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
