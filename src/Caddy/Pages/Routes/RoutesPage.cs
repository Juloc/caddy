using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>One line of the tree of a domain: a host (with its own route), a path under a host, a host that has paths but no route of its own (<c>Pseudo</c>) or a domain that has no route at all (<c>Empty</c>).</summary>
internal sealed class RouteNode(string kind, RouteDomain domain, string label, RouteData? route, string? madeBy, bool pending, int? certDays, TargetStatus? target = null, IReadOnlyList<Caddy.Statistics.LiveLine>? recent = null)
{
    public TargetStatus? Target { get; } = target;
    public IReadOnlyList<Caddy.Statistics.LiveLine> Recent { get; } = recent ?? [];
    public string Kind { get; } = kind;
    public RouteDomain Domain { get; } = domain;
    public string Label { get; } = label;
    public RouteData? Route { get; } = route;
    public string? MadeBy { get; } = madeBy;
    public bool Pending { get; } = pending;
    public int? CertDays { get; } = certDays;

    public string Host => Label.Length == 0 ? Domain.Name : Label + "." + Domain.Name;
}

/// <summary>
/// The routes (an explorer table). A folding block for every domain with its head (the name, its number of routes, an add button, a menu and the switch of the domain) and the routes under it as a tree: the domain's own host, its paths, its subdomains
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

    // UI-17, UI-18: every important property of a route is a column with text: the name, the target, who may reach it, where it came from, the certificate and the state (a tag with icon and word).
    private static readonly Column<RouteNode>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n) },
        new("rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now, false)) { Width = ColumnWidth.Medium, From = ColumnFrom.M },
        new("rt.col.target", static (ref Html h, RouteNode n) => Target(ref h, n)) { Width = ColumnWidth.Medium },
        new("rt.col.state", static (ref Html h, RouteNode n) => ListState(ref h, n)) { State = true, From = ColumnFrom.L },
        new("rt.col.protect", static (ref Html h, RouteNode n) => Protection(ref h, n)) { PhoneHide = true, From = ColumnFrom.Xl, Width = ColumnWidth.Narrow },
        new("rt.col.origin", static (ref Html h, RouteNode n) => Origin(ref h, n)) { PhoneHide = true, From = ColumnFrom.Xl, Width = ColumnWidth.Narrow },
        new("rt.col.cert", static (ref Html h, RouteNode n) => Cert(ref h, n)) { PhoneHide = true, From = ColumnFrom.Xl, Width = ColumnWidth.Narrow },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _filter = c.Query("f") is "wait" or "login" or "apps" or "home" or "off" or "down" ? c.Query("f") : null;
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
                Open = top.Count > 0,          // a domain without a route is one closed line
                Active = canWrite ? new TableSwitch("/routes/domains/" + domain.Id + "/active", domain.Enabled, "rt.active", here) : null,
                Actions = (ref Html h) => GroupButtons(ref h, domain, canWrite),
            });
        }
        return groups;
    }

    /// <summary>The routes of a domain as one flat list, in the order the statement gave them (a host, then its paths, then its subdomains): one level under the domain's head (UI-21).</summary>
    private static List<RouteNode> Tree(RouteDomain domain, List<RouteListRow> rows, bool continued, int warnDays)
    {
        var list = new List<RouteNode>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Route is not { } r) continue;
            list.Add(new RouteNode(r.PathPrefix == "/" ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, RoutePending.MarkedDays(row.CertDays, warnDays), row.Target));   // a certificate is marked from the days the settings say
        }
        return list;
    }

    // ---------- the cells


    private static void EditLink(ref Html h, RouteNode n) => h.SetUrl(Attr.Href, "/routes/", n.Route!.Id);

    /// <summary>The name of a route on one line (it ends in dots when it is long, the whole name stands in the title): the host, and its path when it has one.</summary>
    private static void Host(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("rt-host"u8);
        h.Open(Tag.Span); h.Class("rt-icon"u8); Icon.Write(ref h, KindIcon(r.Kind)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rt-name"u8);
        h.Open(Tag.Strong); h.Text(n.Host); h.Close(Tag.Strong);
        if (r.PathPrefix != "/") { h.Open(Tag.Span); h.Class("rt-dom"u8); h.Class("mono"u8); h.Text(r.PathPrefix); h.Close(Tag.Span); }
        h.Close(Tag.Span);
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
            case RouteKinds.Redirect: h.Text(r.RedirectPermanent ? "301 → " : "302 → "); Url(ref h, r.RedirectTarget ?? ""); break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
        h.Close(Tag.Span);
    }

    /// <summary>
    /// An address that may break only after "/", "?", "&amp;" or "." and before "{", never inside a word or a {placeholder}: each part is an inline-block (a line may end between two of them), a {placeholder} sits in a span that does not wrap.
    /// (The base has no &lt;wbr&gt; to write; the parts do the same without a character that a copy would carry along.)
    /// </summary>
    internal static void Url(ref Html h, string url)
    {
        var open = false;
        var i = 0;
        while (i < url.Length)
        {
            if (url[i] == '{' && url.IndexOf('}', i) is var end and > 0)
            {
                if (open) h.Close(Tag.Span);   // a line may break before "{"
                h.Open(Tag.Span); h.Class("rt-seg"u8); open = true;
                h.Open(Tag.Span); h.Class("rt-ph"u8); h.Text(url[i..(end + 1)]); h.Close(Tag.Span);
                i = end + 1;
                continue;
            }
            if (!open) { h.Open(Tag.Span); h.Class("rt-seg"u8); open = true; }
            var c = url[i++];
            h.Text(c.ToString());
            if (c is '/' or '?' or '&' or '.') { h.Close(Tag.Span); open = false; }
        }
        if (open) h.Close(Tag.Span);
    }

    /// <summary>The state in words (KIT-05, UI-08): off, waiting for an apply, or active. A tag with an icon, all of one width. The route's panel and page show all three.</summary>
    internal static void State(ref Html h, RouteNode n)
    {
        if (!n.Route!.Enabled) StateTag.Write(ref h, "hidden", "rt.state.off");
        else if (n.Pending) StateTag.Write(ref h, "waiting", "rt.state.wait");
        else StateTag.Write(ref h, "ok", "rt.state.on");
    }

    /// <summary>The state in the list: only a tag that tells something, "Off" or "Waiting". A route that is on and applied shows none (its switch says it is on; beside "does not answer" a green "Active" read as a contradiction).</summary>
    internal static void ListState(ref Html h, RouteNode n)
    {
        if (!n.Route!.Enabled || n.Pending) State(ref h, n);
    }

    internal static void Protection(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("rt-quiet"u8);
        h.T(r.Protected ? "rt.protect.login" : r.HomeOnly ? "rt.protect.home" : "rt.protect.open");
        h.Close(Tag.Span);
    }

    internal static void Origin(ref Html h, RouteNode n)
    {
        h.Open(Tag.Span); h.Class("rt-quiet"u8);
        if (n.MadeBy is { } app) h.Text(app); else h.T("rt.origin.manual");
        h.Close(Tag.Span);
    }

    /// <summary>The days a certificate has left, when it runs out soon (from the days the settings say); a dash otherwise.</summary>
    internal static void Cert(ref Html h, RouteNode n)
    {
        h.Open(Tag.Span); h.Class("rt-quiet"u8);
        if (n.CertDays is not { } days || n.Kind != "host") h.Text("–");
        else if (days < 0) h.T("rt.mark.expired"); else if (days < 1) h.T("rt.mark.less_day"); else h.T("rt.mark.days", ("n", days));
        h.Close(Tag.Span);
    }

    /// <summary>The one menu of a domain's head: add a route, open and edit the domain, delete it (UI-19: no row of icons).</summary>
    private static void GroupButtons(ref Html h, RouteDomain domain, bool canWrite)
    {
        if (!canWrite) return;
        new Menu("rt.domain.menu",
            MenuItem.Link("rt.add_route_here", "/routes/new?domain=" + domain.Id, Ic.Plus),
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
        // ONE bar above the table (UI-20): the search and the filters at the left, "Select" on a phone, and at the right end what waits for an apply with its review
        List<Chip> chips = [new(Address(null, null), "route.filter.all", _filter is null), new(Address("wait", null), "rt.filter.wait", _filter == "wait"), new(Address("login", null), "rt.filter.login", _filter == "login", IconName: Ic.Lock)];
        if (_list.FromApps > 0 || _filter == "apps") chips.Add(new(Address("apps", null), "rt.filter.apps", _filter == "apps", IconName: "grid"));
        if (_list.HomeOnly > 0 || _filter == "home") chips.Add(new(Address("home", null), "rt.filter.home", _filter == "home", IconName: "home"));
        if (_list.Down > 0 || _filter == "down") chips.Add(new(Address("down", null), "rt.filter.down", _filter == "down", IconName: Ic.Alert, Count: _list.Down));
        chips.Add(new(Address("off", null), "route.filter.off", _filter == "off"));
        var head = new El(Tag.Div,
            new Toolbar("rt.search", "/routes") { SearchValue = _q, SearchPlaceholderKey = "rt.search", Keep = _filter is null ? [] : [("f", _filter)] },
            new Chips("route.filter", [.. chips])).Class("table-bar-head");
        var filtered = _q.Length > 0 || _filter is not null;
        var here = _here;
        page.Add(new El(Tag.Div, new Table<RouteNode>(new TableGroups<RouteNode>(_groups), Columns, "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Key = "routes",
            Head = head,
            Status = new TableStatus(RoutesPendingStatusPart.Place(), TextCh: 40),
            Foot = new Pager(_list.Next is { } next ? Address(_filter, next) : null),
            Empty = new EmptyState(Ic.Search, "routes.none.title", "routes.none.text"),
            // one "⋯" in every row (and a right click) holds edit and delete (UI-19)
            RowMenu = _canWrite ? new TableMenu<RouteNode>(static n => n.Route!.Id,
                MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit),
                MenuItem.Separator(),
                MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))) : null,
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null } : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        }).Class("rt-list"));
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}
