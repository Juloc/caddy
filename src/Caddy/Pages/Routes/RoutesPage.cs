using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>One line of the tree of a domain: a host (with its own route), a path under a host, a host that has paths but no route of its own (<c>Pseudo</c>) or a domain that has no route at all (<c>Empty</c>).</summary>
internal sealed class RouteNode(string kind, RouteDomain domain, string label, RouteData? route, string? madeBy, bool pending, int? certDays)
{
    public string Kind { get; } = kind;
    public RouteDomain Domain { get; } = domain;
    public string Label { get; } = label;
    public RouteData? Route { get; } = route;
    public string? MadeBy { get; } = madeBy;
    public bool Pending { get; } = pending;
    public int? CertDays { get; } = certDays;
    public List<RouteNode> Kids { get; } = [];

    public string Host => Label.Length == 0 ? Domain.Name : Label + "." + Domain.Name;
}

/// <summary>
/// The routes (0.x: a table as a tree). A folding block for every domain with its head (the name, its number of routes, an add button, a menu and the switch of the domain) and the routes under it as a tree: the domain's own host, its paths, its subdomains
/// and theirs; each route row has its switch, and a route that is off is grey. The search and the filter are a form that asks (they live in the address), the choice of rows for the bulk actions is the table's form, and everything works without script.
/// One trip to the database; twenty-five rows to a page by cursor, so a page stays small whatever the number of routes is: a domain with many routes goes on on the next page under its head again.
/// </summary>
[Page("/routes", "proxy.read")]
public sealed class RoutesPage(ReadRoutes read) : Page
{
    private RouteList _list = new([], null, 0, false, false, 21);
    private string _q = "", _here = "/routes";
    private string? _filter, _after;
    private bool _canWrite;
    private List<TableGroup<RouteNode>> _groups = [];

    private static readonly Column<RouteNode>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n) },
        new("rt.col.target", static (ref Html h, RouteNode n) => Target(ref h, n)) { OwnLine = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _filter = c.Query("f") is "wait" or "login" or "apps" or "home" or "off" ? c.Query("f") : null;
        _after = c.Query("after");
        _here = c.Here;
        var result = await c.Run(read, new RouteListQuery(_q, _filter, _after));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _groups = Groups(_list, _after is not null, _canWrite, _here);
    }

    /// <summary>The rows of the page, in the order the statement gave them (a domain after a domain, a host after its paths), as the blocks of the table with their trees.</summary>
    private static List<TableGroup<RouteNode>> Groups(RouteList list, bool continued, bool canWrite, string here)
    {
        var groups = new List<TableGroup<RouteNode>>();
        for (var i = 0; i < list.Rows.Count;)
        {
            var domain = list.Rows[i].Domain;
            var rows = new List<RouteListRow>();
            while (i < list.Rows.Count && list.Rows[i].Domain.Id == domain.Id) rows.Add(list.Rows[i++]);
            var top = Tree(domain, rows, continued && groups.Count == 0, list.WarnDays);
            groups.Add(new TableGroup<RouteNode>(domain.Name, top)
            {
                Count = domain.Routes,
                Active = canWrite ? new TableSwitch("/routes/domains/" + domain.Id + "/active", domain.Enabled, "rt.active", here) : null,
                Actions = (ref Html h) => GroupButtons(ref h, domain, canWrite),
            });
        }
        return groups;
    }

    /// <summary>[the domain's own host] > [its paths, its subdomains] > [the paths of a subdomain]. A page that continues a domain begins in the middle of its tree: it has no line "no route of its own" of the domain then.</summary>
    private static List<RouteNode> Tree(RouteDomain domain, List<RouteListRow> rows, bool continued, int warnDays)
    {
        RouteNode? apex = null, current = null;
        var subs = new List<RouteNode>();
        foreach (var row in rows)
        {
            if (row.Route is not { } r) continue;
            var node = new RouteNode(r.PathPrefix == "/" ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, row.CertDays is { } d && d <= warnDays ? d : null);   // a certificate is marked from the days the settings say
            if (r.Label.Length == 0)
            {
                if (r.PathPrefix == "/") apex = node;
                else (apex ??= new RouteNode("pseudo", domain, "", null, null, false, null)).Kids.Add(node);
            }
            else if (r.PathPrefix == "/") { current = node; subs.Add(node); }
            else
            {
                if (current is null || current.Label != r.Label) { current = new RouteNode("pseudo", domain, r.Label, null, null, false, null); subs.Add(current); }
                current.Kids.Add(node);
            }
        }
        if (apex is null && !continued) apex = new RouteNode("empty", domain, "", null, null, false, null);
        if (apex is null) return subs;
        apex.Kids.AddRange(subs);
        return [apex];
    }

    // ---------- the cells


    private static void EditLink(ref Html h, RouteNode n)
    {
        if (n.Route is { } r) h.SetUrl(Attr.Href, "/routes/", r.Id);
        else h.Set(Attr.Href, "/routes/new?domain=" + n.Domain.Id + (n.Kind == "empty" ? "&label=" : "&label=" + Uri.EscapeDataString(n.Label)));
    }

    private static void Host(ref Html h, RouteNode n)
    {
        h.Open(Tag.Span); h.Class("rt-host"u8);
        if (n.Kind is "empty" or "pseudo")
        {
            h.Class("rt-pseudo"u8);
            h.Open(Tag.Span); h.Class("rt-icon"u8); h.Class("quiet"u8); Icon.Write(ref h, Ic.Globe); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("rt-name"u8);
            Parts(ref h, n);
            if (n.Kind == "empty") { h.Open(Tag.Span); h.Class("rt-quiet"u8); h.T("rt.no_own"); h.Close(Tag.Span); }
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            return;
        }
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("rt-icon"u8); Icon.Write(ref h, KindIcon(r.Kind)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rt-name"u8);
        if (n.Kind == "path") { h.Open(Tag.Strong); h.Class("mono"u8); h.Text(r.PathPrefix); h.Close(Tag.Strong); }
        else Parts(ref h, n);
        if (n.Pending) { h.Open(Tag.Span); h.Class("rt-mark"u8); h.Class("dot"u8); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, "rt.mark.pending"); h.AttrT(Attr.Title, "rt.mark.pending"); h.Close(Tag.Span); }     // the dot of a change that waits stays beside the name
        h.Close(Tag.Span);
        Marks(ref h, n);
        h.Close(Tag.Span);
    }

    private static void Parts(ref Html h, RouteNode n)
    {
        if (n.Label.Length == 0) { h.Open(Tag.Strong); h.Text(n.Domain.Name); h.Close(Tag.Strong); return; }
        h.Open(Tag.Strong); h.Text(n.Label); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("rt-dom"u8); h.Text("." + n.Domain.Name); h.Close(Tag.Span);
    }

    /// <summary>The marks of a row, as symbols that a screen reader reads too: made by an app, sign-in required, not applied yet, a certificate that runs out.</summary>
    private static void Marks(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var certMark = n.CertDays is not null && n.Kind == "host";
        if (n.MadeBy is null && !r.Protected && !r.HomeOnly && !certMark) return;
        h.Open(Tag.Span); h.Class("rt-marks"u8);     // one box for the marks: on a phone they stand together on the line under the name
        if (n.MadeBy is { } app)
        {
            h.Open(Tag.Span); h.Class("ap-made"u8); Icon.Write(ref h, "grid");
            h.Open(Tag.Span); h.T("rt.from_app", "name", app); h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
        if (r.Protected) Mark(ref h, "lock"u8, "rt.mark.login", Ic.Lock);
        if (r.HomeOnly) { h.Open(Tag.Span); h.Class("ap-made"u8); h.Class("rt-home"u8); h.AttrT(Attr.Title, "rt.mark.home_title"); Icon.Write(ref h, "home"); h.Open(Tag.Span); h.T("rt.mark.home"); h.Close(Tag.Span); h.Close(Tag.Span); }
        if (n.CertDays is { } days && n.Kind == "host")
        {
            h.Open(Tag.Span); h.Class("rt-mark"u8); h.Class("clock"u8); h.AttrT(Attr.Title, "rt.mark.cert_title");
            Icon.Write(ref h, Ic.Clock);
            h.Open(Tag.Span);
            if (days < 0) h.T("rt.mark.expired"); else if (days < 1) h.T("rt.mark.less_day"); else h.T("rt.mark.days", ("n", days));
            h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }

    private static void Mark(ref Html h, ReadOnlySpan<byte> cls, string key, string icon)
    {
        h.Open(Tag.Span); h.Class("rt-mark"u8); h.Class(cls); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, key); h.AttrT(Attr.Title, key);
        Icon.Write(ref h, icon);
        h.Close(Tag.Span);
    }

    internal static string KindIcon(string kind) => kind switch { RouteKinds.Proxy => "bolt", RouteKinds.Redirect => "external", RouteKinds.Answer => "file", _ => "sliders" };

    /// <summary>What a route does, in one line: the service it passes on to, where it sends, the fixed answer, or the custom text.</summary>
    internal static void Target(ref Html h, RouteNode n)
    {
        if (n.Route is not { } r) return;
        h.Open(Tag.Span); h.Class("rt-target"u8);
        switch (r.Kind)
        {
            case RouteKinds.Proxy: h.Text(r.UpstreamHost + ":" + r.UpstreamPort); break;
            case RouteKinds.Redirect: h.Text((r.RedirectPermanent ? "301 → " : "302 → ") + r.RedirectTarget); break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
        h.Close(Tag.Span);
    }

    private static void RowButtons(ref Html h, RouteNode n)
    {
        if (n.Route is not { } r)
        {
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8);
            EditLink(ref h, n); h.AttrT(Attr.AriaLabel, "rt.add_route_here"); h.AttrT(Attr.Title, "rt.add_route_here");
            Icon.Write(ref h, Ic.Plus);
            h.Close(Tag.A);
            return;
        }
        if (r.Label != "*")
        {
            // the public address of the route: a plain link (the page works without script); the person leaves Caddy for it, so it opens in a new tab
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8);
            h.Set(Attr.Href, "https://" + n.Host + (r.PathPrefix == "/" ? "" : r.PathPrefix)); h.NewTab();
            h.AttrT(Attr.AriaLabel, "rt.open"); h.AttrT(Attr.Title, "rt.open");
            Icon.Write(ref h, "external");
            h.Close(Tag.A);
        }
        RowAction.Link(ref h, "/routes/", r.Id, "", "rt.edit", Ic.Edit);
    }

    private static void GroupButtons(ref Html h, RouteDomain domain, bool canWrite)
    {
        if (!canWrite) return;
        h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Class("quiet"u8); h.Class("icon-only"u8);
        h.Set(Attr.Href, "/routes/new?domain=" + domain.Id); h.AttrT(Attr.AriaLabel, "rt.add_route_here"); h.AttrT(Attr.Title, "rt.add_route_here");
        Icon.Write(ref h, Ic.Plus);
        h.Close(Tag.A);
        new Menu("rt.domain.menu",
            MenuItem.Link("rt.domain.open", DomainLinks.Page(domain.Id), Ic.Right),
            MenuItem.Link("rt.domain.edit", DomainLinks.Edit(domain.Id), Ic.Edit),
            MenuItem.Separator(),
            MenuItem.Link("rt.domain.delete", DomainLinks.Delete(domain.Id), Ic.Trash, danger: true)).Write(ref h);
    }

    // ---------- the page

    private string Address(string? filter, string? after)
    {
        var parts = new List<string>(3);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        if (filter is not null) parts.Add("f=" + filter);
        if (after is not null) parts.Add("after=" + after);
        return parts.Count == 0 ? "/routes" : "/routes?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.routes");
        if (_canWrite && _list.AnyDomain) page.Action(new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(new Tabs("rt.tabs", new NavLink("/routes", "nav.routes", true), new NavLink("/routes/history", "rt.history")));
        if (!_list.AnyDomain && _q.Length == 0 && _filter is null)
        {
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.no_domain", _canWrite ? DomainLinks.List : null, "domains.new"));
            return;
        }
        page.Add(new Toolbar("rt.search", "/routes") { SearchValue = _q, SearchPlaceholderKey = "rt.search", Keep = _filter is null ? [] : [("f", _filter)] });
        List<Chip> chips = [new(Address(null, null), "route.filter.all", _filter is null), new(Address("wait", null), "rt.filter.wait", _filter == "wait"), new(Address("login", null), "rt.filter.login", _filter == "login", IconName: Ic.Lock)];
        if (_list.FromApps > 0 || _filter == "apps") chips.Add(new(Address("apps", null), "rt.filter.apps", _filter == "apps", IconName: "grid"));
        if (_list.HomeOnly > 0 || _filter == "home") chips.Add(new(Address("home", null), "rt.filter.home", _filter == "home", IconName: "home"));
        chips.Add(new(Address("off", null), "route.filter.off", _filter == "off"));
        page.Add(new Chips("route.filter", [.. chips]));
        page.Add(RoutesPendingPart.Bar());
        var filtered = _q.Length > 0 || _filter is not null;
        var here = _here;
        page.Add(new El(Tag.Div, new Table<RouteNode>(new TableGroups<RouteNode>(_groups), Columns, "routes.none.title")
        {
            LabelKey = "nav.routes",
            Children = static n => n.Kids,
            Empty = new EmptyState(Ic.Search, "routes.none.title", "routes.none.text"),
            Actions = static (ref Html h, RouteNode n) => RowButtons(ref h, n),
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null } : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        }).Class("rt-dense"));
        page.Add(new Pager(_list.Next is { } next ? Address(_filter, next) : null));
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}
