using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The domains: folding cards over the whole width (<see cref="DomainCards"/>), twenty-five to a page by cursor, all their content in the one read of the list; the count of what waits is the second. The head is the one of
/// the routes: the heading with "Domains | Certificates" beside it, "New domain" and "Review changes (n)" in the pill.
/// </summary>
[Budget(Kb = 200)]       // 25 cards with up to six routes, certificates and DynDNS jobs each, all written with the page
[Page("/domains", "proxy.read")]
public sealed class DomainsPage(ReadDomainList read, CountPending pending) : Page
{
    private const int RowsPerPage = 25;

    private Page<DomainRow> _list = new([], null);
    private bool[] _open = [];
    private bool _canWrite, _canDns;
    private int _waiting;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _canDns = c.Allows("dns.write");
        var result = await c.Run(read, new PageIn(RowsPerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value.Domains;
        _open = [.. _list.Items.Select((r, i) => Folds.IsOpen(c, DomainCards.Set, i, r.Domain.Id))];
        _waiting = await PendingKey.Count(c, pending);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains").Layout("stack");
        page.CompactHead();
        page.HeadTabs(new Capsule("dm.tabs", new NavLink("/domains", "nav.domains", true), new NavLink("/certificates", "cert.title")));
        List<IComponent> keys = [];
        if (_canWrite) keys.Add(new LinkButton("/domains/new", "domains.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        if (_waiting > 0) keys.Add(PendingKey.Key(_waiting));
        if (keys.Count > 0) page.Add(new ActionBar(null, null, [.. keys]));
        if (_waiting > 0) page.Add(PendingKey.Floating(_waiting));
        if (_list.Items.Count == 0) page.Add(new EmptyState(Ic.Globe, "domains.empty.title", "domains.empty.text", _canWrite ? "/domains/new" : null, "domains.new"));
        else page.Add(new DomainCards(_list.Items, _open, _canWrite, _canDns));
        page.Add(new Pager(_list.Next is { } next ? "/domains?after=" + next : null));
    }
}
