using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// A domain on one page (user test C11): its name and facts on top, then the sections DNS records, Certificates (a line and the way to the list of all certificates, filtered to this domain), DDNS and Routes, each with its own add button at its end; editing the domain is the one pencil in the head. The old tab addresses
/// (<c>/domains/{id}/dns</c>, <c>/certs</c>, <c>/ddns</c>, <c>/routes</c>) lead to the section. The records are a part that arrives after the page (reading them is a login at the provider); a person without the DNS right sees no DNS and DDNS section.
/// </summary>
// Budget (PERF-04, 150 kB: the section of the records, the DDNS jobs and fifty routes are one page): three reads of the domain's head (routes, DNS tab, DDNS) on the request's connection.
[Budget(Calls = 4, Trips = 12, Kb = 150)]
[Page("/domains/{id:guid}", "proxy.read")]
public sealed class DomainPage(ReadDomainRoutes readRoutes, ReadDnsTab readDns, ReadDomainDdns readDdns) : Page
{
    /// <summary>The routes the page shows: five, then "All N in Routes" (the list is the place for the rest).</summary>
    internal const int RoutesShown = 5;

    private DomainRoutes _routes = null!;
    private Error? _dnsError;
    private DnsTab? _dns;
    private DomainDdns? _ddns;
    private bool _canEdit, _canDns, _canWriteDns;
    private string _here = "", _query = "", _after = "";
    private bool _refresh;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        _canEdit = c.Allows("proxy.write");
        _canDns = c.Allows("dns.read");
        _canWriteDns = c.Allows("dns.write");
        _here = c.Here;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _after = c.Query("after") ?? "";
        _refresh = c.QueryFlag("refresh") == true;
        var routes = await c.Run(readRoutes, new DomainPageIn(id, RoutesShown, null));
        if (!routes.Ok) { c.Fail(routes.Error!); return; }
        _routes = routes.Value;
        if (!_canDns) return;
        var dns = await c.Run(readDns, new ById(id));
        if (!dns.Ok) { _dnsError = dns.Error; return; }          // the page stays; the error stands at its top
        _dns = dns.Value;
        var ddns = await c.Run(readDdns, new DomainPageIn(id, null, c.Query("ddns_after")));
        if (!ddns.Ok) { c.Fail(ddns.Error!); return; }
        _ddns = ddns.Value;
    }

    public override void Define(PageBody page)
    {
        // "History" and "Read again" belong to the records; the bar above them is hidden on a phone (base's Toolbar), so they stand in the page's one bar
        var d = _routes.Head.Domain;
        IComponent[] more = _dns is not null && d.DnsProviderId is not null && _dns.Head.Parent is null
            ? [new LinkButton($"/domains/{d.Id}/dns/history", "dn.history", ButtonKind.Quiet) { IconName = Ic.Clock }, new LinkButton($"/domains/{d.Id}?refresh=1", "dn.refresh", ButtonKind.Quiet) { IconName = Ic.Refresh }]
            : [];
        DomainFrame.Add(page, _routes.Head, _canEdit, more);
        if (_dnsError is { } error) page.Add(new RefusedNotice(error));
        page.Add(DomainCertsSection.Build(_routes.Head));
        if (_ddns is not null) page.Add(DomainDdnsSection.Build(_ddns, _canWriteDns, _here));
        page.Add(DomainRoutesSection.Build(_routes, _canEdit));
        // the records come last: they arrive after the page in a box of fixed height that is seldom their real height, and nothing may lie below them to move (SHELL-02)
        if (_dns is not null) page.Add(DomainDnsSection.Build(_dns, _canWriteDns, _canEdit, Form, _query, _after, _refresh));
    }
}

/// <summary>Leads an old tab address of a domain to its section on the page of the domain (the search and the cursor of the records go along).</summary>
internal static class DomainTabs
{
    public static void Lead(PageContext c, string section)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var query = c.Request.QueryString.Value ?? "";
        c.Redirect($"/domains/{id}{query}#{section}");
    }
}
