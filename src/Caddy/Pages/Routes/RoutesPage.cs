using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>One line of the tree of a domain: a host (with its own route), a path under a host, a host that has paths but no route of its own (<c>Pseudo</c>) or a domain that has no route at all (<c>Empty</c>).</summary>
internal sealed class RouteNode(string kind, RouteDomain domain, string label, RouteData? route, string? madeBy, bool pending, int? certDays, TargetStatus? target = null, IReadOnlyList<Caddy.Statistics.LiveLine>? recent = null, bool stillOpen = false)
{
    public bool StillOpen { get; } = stillOpen;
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

    /// <summary>The rows under this one: the paths of the host, and the hosts below it (<c>nas.os</c> under <c>os</c>). Null when there are none.</summary>
    public List<RouteNode>? Kids { get; private set; }

    /// <summary>The label of the row this one stands under; null at the first level.</summary>
    public string? Under { get; private set; }

    /// <summary>What names the row at its level: the part of the host the row above does not say yet ("docs", "nas"), or the domain itself.</summary>
    public string Own => Label.Length == 0 ? Domain.Name : Under is { Length: > 0 } up && Label.EndsWith("." + up, StringComparison.Ordinal) ? Label[..^(up.Length + 1)] : Label;

    public void Add(RouteNode kid) { kid.Under = Label; (Kids ??= []).Add(kid); }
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

    // Three columns, so the name always has the room (measured with forty long hosts at 1280, 1440 and 375): who may reach the route, where it came from, a certificate that runs out and "waits for an apply" are said under the name, and only when there
    // is something to say; a column that is empty in most rows takes the room of the one that matters.
    private static readonly Column<RouteNode>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n), Wrap = true, KeepWide = true },
        new("rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now)) { State = true, Wrap = true },
        new("rt.col.target", static (ref Html h, RouteNode n) => Target(ref h, n)) { Width = ColumnWidth.Medium, OwnLine = true, Wrap = true },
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
        _groups = Groups(_list, _canWrite, _here);
    }

    /// <summary>The rows of the page, in the order the statement gave them (a domain after a domain, a host after its paths), as the blocks of the table with their trees.</summary>
    private static List<TableGroup<RouteNode>> Groups(RouteList list, bool canWrite, string here)
    {
        var groups = new List<TableGroup<RouteNode>>();
        for (var i = 0; i < list.Rows.Count;)
        {
            var domain = list.Rows[i].Domain;
            var rows = new List<RouteListRow>();
            while (i < list.Rows.Count && list.Rows[i].Domain.Id == domain.Id) rows.Add(list.Rows[i++]);
            var top = Tree(domain, rows, list.WarnDays);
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

    /// <summary>
    /// The routes of a domain as levels (UI-21), in the order the statement gave them (a host, then its paths, then its subdomains): a path stands under its host, a host under the nearest host above it that has a route on this page
    /// (<c>nas.os</c> under <c>os</c>). A row whose host above is not here (it has no route, or stands on the page before) stays at the first level with its whole label.
    /// </summary>
    internal static List<RouteNode> Tree(RouteDomain domain, IReadOnlyList<RouteListRow> rows, int warnDays)
    {
        var top = new List<RouteNode>(rows.Count);
        var hosts = new Dictionary<string, RouteNode>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Route is not { } r) continue;
            var host = r.PathPrefix == "/";
            var node = new RouteNode(host ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, RoutePending.MarkedDays(row.CertDays, warnDays), row.Target, stillOpen: row.StillOpen);   // a certificate is marked from the days the settings say
            RouteNode? above = null;
            if (host)
            {
                hosts.TryAdd(r.Label, node);
                // the domain's own host is not a row above its subdomains: the domain's head is
                for (var dot = r.Label.IndexOf('.'); dot >= 0 && above is null; dot = r.Label.IndexOf('.', dot + 1)) hosts.TryGetValue(r.Label[(dot + 1)..], out above);
            }
            else hosts.TryGetValue(r.Label, out above);
            if (above is null) top.Add(node); else above.Add(node);
        }
        return top;
    }

    // ---------- the cells


    private static void EditLink(ref Html h, RouteNode n) => h.SetUrl(Attr.Href, "/routes/", n.Route!.Id);

    /// <summary>The name of a route: what is new at its level is strong ("docs", "nas", a path), the rest of the host quiet behind it, so the subdomains read at a glance and the whole address still stands there.</summary>
    private static void Host(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        // the icon and the name are one line; a long name wraps beside the icon, not under it
        h.Open(Tag.Span); h.Class("line"u8);
        Icon.Write(ref h, KindIcon(r.Kind));
        h.Open(Tag.Span);
        if (n.Kind == "path" && n.Under is not null) { h.Open(Tag.Strong); new MonoText(new AddressText(r.PathPrefix)).Write(ref h); h.Close(Tag.Strong); }
        else
        {
            h.Open(Tag.Strong); new AddressText(n.Own).Write(ref h); h.Close(Tag.Strong);
            if (n.Host.Length > n.Own.Length) new Muted(new AddressText(n.Host[n.Own.Length..])) { Inline = true }.Write(ref h);
            if (r.PathPrefix != "/") { h.Text(" "); new MonoText(new AddressText(r.PathPrefix)).Write(ref h); }
        }
        Notes(ref h, n);
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    /// <summary>What is special about a route, quiet under its name; nothing for a route that is as most are (open, made by hand, applied, with a certificate that lasts).</summary>
    internal static void Notes(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var waits = n.StillOpen || n.Pending && r.Enabled;
        var runsOut = n.Kind == "host" && n.CertDays is not null;
        if (!waits && !r.Protected && !r.HomeOnly && n.MadeBy is null && !runsOut) return;
        h.Open(Tag.Div);
        new Muted(new Piece((ref Html w) =>
        {
            var any = false;
            if (waits) { Dot(ref w, ref any); w.T(n.StillOpen ? "rt.state.still_open" : "rt.state.wait"); }
            if (r.Protected || r.HomeOnly) { Dot(ref w, ref any); w.T(r.Protected ? "rt.protect.login" : "rt.protect.home"); }
            if (runsOut) { Dot(ref w, ref any); w.T("rt.note.cert"); w.Text(" "); Cert(ref w, n.CertDays!.Value); }
            if (n.MadeBy is { } app) { Dot(ref w, ref any); w.T("rt.note.app", "app", app); }
        })) { Inline = true }.Write(ref h);
        h.Close(Tag.Div);

        static void Dot(ref Html w, ref bool any) { if (any) w.Text(" · "); any = true; }
    }

    internal static string KindIcon(string kind) => kind switch { RouteKinds.Proxy => "bolt", RouteKinds.Redirect => "external", RouteKinds.Answer => "file", _ => "sliders" };

    /// <summary>What a route does, in one line: the service it passes on to, where it sends, the fixed answer, or the custom text.</summary>
    internal static void Target(ref Html h, RouteNode n)
    {
        if (n.Route is not { } r) return;
        switch (r.Kind)
        {
            case RouteKinds.Proxy: new MonoText(r.UpstreamHost + ":" + r.UpstreamPort).Write(ref h); break;
            case RouteKinds.Redirect: new MonoText(new AddressText((r.RedirectPermanent ? "301 → " : "302 → ") + (r.RedirectTarget ?? ""))).Write(ref h); break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
    }

    /// <summary>The state in words (KIT-05, UI-08): off, waiting for an apply, or active. A tag with an icon, all of one width. The route's panel and page show all three.</summary>
    internal static void State(ref Html h, RouteNode n)
    {
        if (!n.Route!.Enabled) StateTag.Write(ref h, "hidden", "rt.state.off");
        else if (n.Pending) StateTag.Write(ref h, "waiting", "rt.state.wait");
        else StateTag.Write(ref h, "ok", "rt.state.on");
    }

    /// <summary>The days a certificate has left, when it runs out soon (from the days the settings say).</summary>
    private static void Cert(ref Html h, int days)
    {
        if (days < 0) h.T("rt.mark.expired"); else if (days < 1) h.T("rt.mark.less_day"); else h.T("rt.mark.days", ("n", days));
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
        page.Title("nav.routes").WithoutHead();     // no heading: the marked place in the menu and the tab say it (the owner)
        if (_canWrite && _list.AnyDomain) page.Add(new ActionBar(null, null, new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus }));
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
        var filtered = _q.Length > 0 || _filter is not null;
        var head = new RoutesBar(filtered,
            new Toolbar("rt.search", "/routes") { SearchValue = _q, SearchPlaceholderKey = "rt.search", Keep = _filter is null ? [] : [("f", _filter)] },
            new Chips("route.filter", [.. chips]));
        var here = _here;
        page.Add(new Table<RouteNode>(new TableGroups<RouteNode>(_groups), Columns, "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Children = static n => n.Kids,
            Key = "routes-3",     // a new key with the new columns: widths a browser kept for the old ones would squeeze the name
            Head = head,
            Status = new TableStatus(RoutesPendingStatusPart.Place(), TextCh: 40),
            Foot = new Pager(_list.Next is { } next ? Address(_filter, next) : null),
            // a search or a filter that finds nothing keeps its bar and the head of the table; the table itself says "No matches" and leads back to all of them (RoutesBar)
            KeepHeadWhenEmpty = true,
            // one "⋯" in every row (and a right click) holds edit and delete (UI-19)
            RowMenu = _canWrite ? new TableMenu<RouteNode>(static n => n.Route!.Id,
                MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit),
                MenuItem.Separator(),
                MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))) : null,
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null } : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        });
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}

/// <summary>The bar of the routes table: the search and the filter chips, one after the other without a box of their own. It tells the table whether one of them is on and where the whole list is, so the table can offer "Reset filters".</summary>
internal sealed class RoutesBar(bool filtered, IComponent first, IComponent second) : IComponent, IFilterHead
{
    public bool Filtered => filtered;

    public string ResetHref => "/routes";

    public void Write(ref Html h) { first.Write(ref h); second.Write(ref h); }
}
