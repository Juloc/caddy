using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains: strips with the head on top (docs/REDESIGN.md): the ring of the days until the certificate that runs out first, the plan and the proof, the certificate and its date, the routes and the DDNS jobs of each. One service call reads a page of twenty-five with all of it (no call per row);
/// a longer list is more pages by cursor. A strip leads to the page of the domain, "Edit" to its form.
/// </summary>
[Page("/domains", "proxy.read")]
public sealed class DomainsPage(ReadDomainList read, CountPending count) : Page
{
    private const int RowsPerPage = 25;

    private Page<DomainRow> _list = new([], null);
    private bool _canWrite;
    private int _pending;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _pending = await PendingAction.Count(c, count);
        var result = await c.Run(read, new PageIn(RowsPerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value.Domains;
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains").HeadInBarOnly();
        if (PendingAction.Bar(_canWrite ? new LinkButton("/domains/new", "domains.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true } : null, _pending) is { } bar) page.Add(bar);
        page.Add(new Tabs("dm.tabs", new NavLink("/domains", "nav.domains", true), new NavLink("/certificates", "cert.title")));
        if (_list.Items.Count == 0) page.Add(new EmptyState(Ic.Globe, "domains.empty.title", "domains.empty.text", _canWrite ? "/domains/new" : null, "domains.new"));
        else page.Add(new DomainStrips(_list.Items, _canWrite));
        page.Add(new Pager(_list.Next is { } next ? "/domains?after=" + next : null));
    }
}
