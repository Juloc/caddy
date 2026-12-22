using Base.Core;
using Base.Service;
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

    /// <summary>The requests of the host in the last 24 hours, and the most any host had (the bar under the number); null where the list does not say them (a path, a wildcard, no statistics).</summary>
    public long? Requests { get; set; }
    public long MostRequests { get; set; }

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
public sealed class RoutesPage(ReadRoutes read, CountPending count, ReadHostRequests requests) : Page
{
    private RouteList _list = new([], null, 0, false, false, 21);
    private string _q = "", _here = "/routes";
    private string? _filter, _after;
    private string[] _chosen = [], _domains = [], _allDomains = [];
    private string _sort = "host";
    private bool _down;
    private bool _canWrite;
    private int _pending;
    private List<TableGroup<RouteNode>> _groups = [];

    // Three columns, so the name always has the room (measured with forty long hosts at 1280, 1440 and 375): who may reach the route, where it came from, a certificate that runs out and "waits for an apply" are said under the name, and only when there
    // is something to say; a column that is empty in most rows takes the room of the one that matters.
    internal static readonly Column<RouteNode>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n), Beside = static (ref Html h, RouteNode n) => OpenSite(ref h, n), KeepWide = true, SortKey = "host" },
        new("rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now)) { State = true, Wrap = true, SortKey = "health" },
        new("rt.col.target", static (ref Html h, RouteNode n) => Target(ref h, n)) { OwnLine = true, SortKey = "target" },
    ];

    /// <summary>The columns of this page: host (with what is special about it as small marks), target and the requests of the last 24 hours. The page of a domain keeps <see cref="Columns"/>.</summary>
    private static readonly Column<RouteNode>[] ListColumns =
    [
        new("rt.col.host", static (ref Html h, RouteNode n) => Name(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n), Beside = static (ref Html h, RouteNode n) => Marks(ref h, n), KeepWide = true, SortKey = "host" },
        new("rt.col.target", static (ref Html h, RouteNode n) => TargetAndTags(ref h, n)) { OwnLine = true, SortKey = "target" },
        new("rt.col.requests", static (ref Html h, RouteNode n) => Requests(ref h, n)) { End = true, Width = ColumnWidth.Narrow, PhoneHide = true, SortKey = "requests" },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _pending = await PendingAction.Count(c, count);
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _chosen = [.. c.QueryAll("f").Where(f => f is "wait" or "login" or "apps" or "home" or "off" or "down").Distinct()];
        _filter = _chosen.Length == 0 ? null : string.Join(',', _chosen);
        _after = c.Query("after");
        _domains = [.. c.QueryAll("d").Where(d => d.Length is > 0 and <= 253).Distinct()];
        (_sort, _down) = TableSort.Parse(c.Query("sort"), c.Query("dir"), ["host", "target", "requests"], "host", false);
        _here = c.Here;
        var result = await c.Run(read, new RouteListQuery(_q, _filter, _after));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _groups = Groups(_list, _canWrite, _here);
        // one read for the whole page; a person who may not read the statistics sees the column empty
        if (c.Allows("stats.read") && await c.Run(requests, default(None)) is { Ok: true } counted) Count(_groups.SelectMany(static g => g.Rows), counted.Value.ByHost);
        _allDomains = [.. _groups.Select(g => g.Title).Distinct()];
        // one domain or several (the filter), and the order of the head of each table block (the owner: sorting by the column heads)
        if (_domains.Length > 0) _groups = [.. _groups.Where(g => _domains.Contains(g.Title))];
        if (_sort != "host" || _down) foreach (var g in _groups) if (g.Rows is List<RouteNode> rows) Order(rows, _sort, _down);
    }

    private static void Count(IEnumerable<RouteNode> rows, IReadOnlyDictionary<string, long> byHost)
    {
        var most = byHost.Count == 0 ? 0 : byHost.Values.Max();
        Each(rows);

        void Each(IEnumerable<RouteNode> level)
        {
            foreach (var n in level)
            {
                if (n.Kind == "host" && !n.Host.Contains('*')) { n.Requests = byHost.GetValueOrDefault(n.Host); n.MostRequests = most; }
                if (n.Kids is { } kids) Each(kids);
            }
        }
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
            var node = new RouteNode(host ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, RoutePending.MarkedDays(row.CertDays, warnDays), row.Target);   // a certificate is marked from the days the settings say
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

    /// <summary>The rows of a block in the order of a column head; the paths and subdomains stay under their host.</summary>
    private static void Order(IList<RouteNode> rows, string key, bool down)
    {
        static string TargetText(RouteNode n) => n.Route is not { } r ? "" : r.UpstreamHost is { } u ? u + ":" + r.UpstreamPort : r.RedirectTarget ?? r.AnswerStatus?.ToString() ?? "";
        Comparison<RouteNode> by = key switch
        {
            "requests" => (a, b) => (a.Requests ?? -1).CompareTo(b.Requests ?? -1),
            "target" => (a, b) => string.Compare(TargetText(a), TargetText(b), StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase),
        };
        var sorted = rows.ToList();
        sorted.Sort((a, b) => down ? by(b, a) : by(a, b));
        rows.Clear();
        foreach (var n in sorted) rows.Add(n);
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

    /// <summary>The name of a route in one line: what is new at its level strong, the rest of the host quiet behind it.</summary>
    private static void Name(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("line"u8);
        Icon.Write(ref h, KindIcon(r.Kind));
        h.Open(Tag.Span);
        if (n.Kind == "path" && n.Under is not null) { h.Open(Tag.Strong); new MonoText(r.PathPrefix).Write(ref h); h.Close(Tag.Strong); }
        else
        {
            h.Open(Tag.Strong); new AddressText(n.Own).Write(ref h); h.Close(Tag.Strong);
            if (n.Host.Length > n.Own.Length) new Muted(new AddressText(n.Host[n.Own.Length..])) { Inline = true }.Write(ref h);
            if (r.PathPrefix != "/") { h.Text(" "); new MonoText(r.PathPrefix).Write(ref h); }
        }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    /// <summary>Behind the name: the site in a new tab and a lock when it needs a sign-in. The tags stand with the target, so the name has the room.</summary>
    private static void Marks(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        OpenSite(ref h, n);
        if (r.Protected)
        {
            h.Open(Tag.Span); h.AttrT(Attr.Title, "rt.protect.login");
            Icon.Write(ref h, Ic.Lock);
            h.Open(Tag.Span); h.Class("sr-only"u8); h.T("rt.protect.login"); h.Close(Tag.Span);
            h.Close(Tag.Span);
        }
    }

    /// <summary>The target, and beside it the app that made the route and a red tag only when the target does not answer (the second line of a phone row).</summary>
    private static void TargetAndTags(ref Html h, RouteNode n)
    {
        var down = n.Target?.State == TargetState.Down;
        if (n.MadeBy is null && !down) { Target(ref h, n); return; }
        h.Open(Tag.Span); h.Class("t-beside"u8);
        Target(ref h, n);
        if (n.MadeBy is { } app) Badge.Text(ref h, System.Text.Encoding.UTF8.GetString(h.Texts.Get("rt.note.app")).Replace("{app}", app, StringComparison.Ordinal), "", Ic.Grid);
        if (down) Badge.Write(ref h, "rt.health.down", BadgeKind.Danger);
        h.Close(Tag.Span);
    }

    private static void Requests(ref Html h, RouteNode n)
    {
        if (n.Requests is not { } count) return;
        h.Text(StatsViewBody.Number(h.Texts, count));
        new Meter((double)count, Math.Max(1, n.MostRequests)) { Bare = true, LabelKey = "rt.col.requests" }.Write(ref h);
    }

    /// <summary>What is special about a route, quiet under its name; nothing for a route that is as most are (open, made by hand, applied, with a certificate that lasts).</summary>
    internal static void Notes(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var waits = n.Pending && r.Enabled;
        var runsOut = false;     // a certificate that runs out is the certificates page's business, not a note under the name (the owner, 22 Dec)
        if (!waits && !r.Protected && !r.HomeOnly && n.MadeBy is null && !runsOut) return;
        h.Open(Tag.Div);
        new Muted(new Piece((ref Html w) =>
        {
            var any = false;
            if (waits) { Dot(ref w, ref any); w.T("rt.state.wait"); }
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
        h.Open(Tag.Span); h.Class("t-beside"u8);     // the target and its icon on one line
        switch (r.Kind)
        {
            case RouteKinds.Proxy:
                new MonoText(r.UpstreamHost + ":" + r.UpstreamPort).Write(ref h);
                // a target a browser can reach (an address or a name with a dot); the name of a container (no dot) answers only inside the proxy's network
                if (r.UpstreamHost is { Length: > 0 } up && (up.Contains('.') || up.Contains(':')) && r.UpstreamPort is { } port)
                    Open(ref h, (r.UpstreamTls ? "https://" : "http://") + (up.Contains(':') ? "[" + up + "]" : up) + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/", "rt.open_target");
                break;
            case RouteKinds.Redirect:
                new MonoText(new AddressText((r.RedirectPermanent ? "301 → " : "302 → ") + (r.RedirectTarget ?? ""))).Write(ref h);
                if (r.RedirectTarget is { } to && (to.StartsWith("https://", StringComparison.Ordinal) || to.StartsWith("http://", StringComparison.Ordinal))) Open(ref h, to, "rt.open_target");
                break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
        h.Close(Tag.Span);
    }

    /// <summary>The site of a route, opened in a new tab: a small icon behind its name (the name itself opens the route). A wildcard host has no one address: nothing.</summary>
    private static void OpenSite(ref Html h, RouteNode n)
    {
        if (n.Route is not { } r || n.Host.Length == 0 || n.Host.Contains('*')) return;
        Open(ref h, "https://" + n.Host + (r.PathPrefix is { Length: > 1 } path ? path : "/"), "rt.open_site");
    }

    private static void Open(ref Html h, string href, string labelKey) =>
        new LinkButton(href, labelKey, ButtonKind.Quiet) { IconName = Ic.External, IconOnly = true, Mini = true, NewTab = true }.Write(ref h);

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

    /// <summary>The menu of a row (edit, delete) and its switch: the same on the routes page and on the page of a domain.</summary>
    internal static TableMenu<RouteNode> RowMenu() => new(static n => n.Route!.Id,
        MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit),
        MenuItem.Separator(),
        MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark)));

    internal static TableActive<RouteNode> Active(string here) =>
        new("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null };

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

    private string Address(string? after, bool withSort = true)
    {
        var parts = new List<string>(3);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        foreach (var f in _chosen) parts.Add("f=" + f);
        foreach (var d in _domains) parts.Add("d=" + Uri.EscapeDataString(d));
        if (withSort && (_sort != "host" || _down)) { parts.Add("sort=" + _sort); parts.Add("dir=" + (_down ? "desc" : "asc")); }
        if (after is not null) parts.Add("after=" + after);
        return parts.Count == 0 ? "/routes" : "/routes?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.routes");     // a wide screen draws no heading (the marked place in the menu and the tab say it), a phone keeps the name in its top bar (the owner)
        if (PendingAction.Bar(_canWrite && _list.AnyDomain ? new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus } : null, _pending) is { } bar) page.Add(bar);
        page.Add(new Tabs("rt.tabs", new NavLink("/routes", "nav.routes", true), new NavLink("/routes/history", "rt.history")));
        if (!_list.AnyDomain && _q.Length == 0 && _filter is null)
        {
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.no_domain", _canWrite ? DomainLinks.List : null, "domains.new"));
            return;
        }
        // ONE bar above the table (UI-20): the search and the filters at the left, "Select" on a phone, and at the right end what waits for an apply with its review
        // one field with several choices (a route that fits any of them is shown); a choice that would find nothing for want of such routes is not offered
        List<Choice> shows = [new("wait", "rt.filter.wait"), new("login", "rt.filter.login")];
        if (_list.FromApps > 0 || _chosen.Contains("apps")) shows.Add(new("apps", "rt.filter.apps"));
        if (_list.HomeOnly > 0 || _chosen.Contains("home")) shows.Add(new("home", "rt.filter.home"));
        if (_list.Down > 0 || _chosen.Contains("down")) shows.Add(new("down", "rt.filter.down"));
        shows.Add(new("off", "route.filter.off"));
        var head = new FilterBar("rt.search", "/routes", [FilterItem.Multi("d", "rt.filter.domain", [.. _allDomains.Select(d => new Choice(d, "", Text: d))], _domains), FilterItem.Multi("f", "route.filter", [.. shows], _chosen)]) { SearchValue = _q, SearchPlaceholderKey = "rt.search" };
        var filtered = _q.Length > 0 || _filter is not null;
        var here = _here;
        page.Add(new Table<RouteNode>(new TableGroups<RouteNode>(_groups), ListColumns, "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Children = static n => n.Kids,
            Key = "routes-4",     // a new key with the new columns: widths a browser kept for the old ones would squeeze the name
            Head = head,
            Sort = new TableSort(_sort, _down, Address(null, withSort: false)),
            Foot = new Pager(_list.Next is { } next ? Address(next) : null),
            // one "⋯" in every row (and a right click) holds edit and delete (UI-19)
            RowMenu = _canWrite ? RowMenu() : null,
            Active = _canWrite ? Active(here) : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        });
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}

/// <summary>Two parts written one after the other without a box of their own (the search and the filter chips of the table's bar).</summary>
internal sealed class Both(IComponent first, IComponent second) : IComponent
{
    public void Write(ref Html h) { first.Write(ref h); second.Write(ref h); }
}
