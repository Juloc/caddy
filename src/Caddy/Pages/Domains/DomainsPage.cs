using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains: a table with the ring of the days until the certificate that runs out first, the plan and the proof, the certificate and its date, the routes and the DDNS jobs of each. One service call reads a page of twenty-five with all of it (no call per row);
/// a longer list is more pages by cursor. A row leads to the page of the domain, "Edit" to its form.
/// </summary>
[Page("/domains", "proxy.read")]
public sealed class DomainsPage(ReadDomainList read) : Page
{
    private const int RowsPerPage = 25;

    private Page<DomainRow> _list = new([], null);
    private bool _canWrite;

    private static readonly Column<DomainRow>[] Columns =
    [
        new("domain.name", static (ref Html h, DomainRow r) => Name(ref h, r)) { Link = static (ref Html h, DomainRow r) => h.SetUrl(Attr.Href, "/domains/", r.Domain.Id) },
        new("domain.plan", static (ref Html h, DomainRow r) => Plan(ref h, r)) { From = ColumnFrom.M, PhoneHide = true },
        new("dm.part.certs", static (ref Html h, DomainRow r) => CertBadge.Write(ref h, r.Soonest, false)),
        new("dp.col.until", static (ref Html h, DomainRow r) => Until(ref h, r)) { From = ColumnFrom.M, PhoneHide = true },
        new("nav.routes", static (ref Html h, DomainRow r) => h.Plural("dm.routes", r.Routes)),
        new("dm.part.ddns", static (ref Html h, DomainRow r) => Jobs(ref h, r)) { From = ColumnFrom.L, PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        var result = await c.Run(read, new PageIn(RowsPerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value.Domains;
    }

    private static void Name(ref Html h, DomainRow r)
    {
        h.Open(Tag.Span); h.Class("dm-namerow"u8); if (!r.Domain.Enabled) h.Class("off"u8);
        CertBadge.Ring(ref h, r.Soonest);
        h.Open(Tag.Strong); h.Text(r.Domain.Name); h.Close(Tag.Strong);
        if (!r.Domain.Enabled) Badge.Write(ref h, "route.filter.off", "");
        h.Close(Tag.Span);
    }

    private static void Plan(ref Html h, DomainRow r)
    {
        h.Open(Tag.Span); h.Class("dm-chips"u8);
        Badge.Write(ref h, r.Domain.CertPlan == "wildcard" ? "domain.plan.wildcard.short" : "domain.plan.single.short", "");
        h.Open(Tag.Span); h.Class("muted"u8);
        if (r.Domain.Challenge == "dns") { h.Text("DNS"); if (r.ProviderLabel is { } p) { h.Text(" · "); h.Text(p); } } else h.Text("HTTP");
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    private static void Until(ref Html h, DomainRow r)
    {
        if (r.Soonest is { NotAfter: { } until }) h.On(until);
        else { h.Open(Tag.Span); h.Class("muted"u8); h.T("dm.until.unknown"); h.Close(Tag.Span); }     // no certificate yet, or one that has not been read: said, not left empty
    }

    private static void Jobs(ref Html h, DomainRow r)
    {
        if (r.Jobs > 0) { h.Plural("dp.jobs", r.Jobs); return; }
        h.Open(Tag.Span); h.Class("muted"u8); h.T("dp.ddns.none_short"); h.Close(Tag.Span);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains").Sub("dm.sub");
        if (_canWrite) page.Action(new LinkButton("/domains/new", "domains.new", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(RoutesPendingPart.Bar());   // what waits for an apply (the part of the routes page): a domain that was changed waits too
        page.Add(new Table<DomainRow>(_list.Items, Columns, "domains.empty.title")
        {
            LabelKey = "nav.domains",
            Empty = new EmptyState(Ic.Globe, "domains.empty.title", "domains.empty.text", _canWrite ? "/domains/new" : null, "domains.new"),
            Off = static r => !r.Domain.Enabled,
            Actions = _canWrite ? static (ref Html h, DomainRow r) => RowAction.Link(ref h, "/domains/", r.Domain.Id, "/edit", "dm.edit", Ic.Edit) : null,
        });
        page.Add(new Pager(_list.Next is { } next ? "/domains?after=" + next : null));
    }
}
