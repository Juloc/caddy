using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Statistics;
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

    /// <summary>The requests of the last 24 hours and the server errors among them (a host row only; null when the statistics are not read).</summary>
    public HostCount? Requests { get; set; }
    public long MostRequests { get; set; }

    /// <summary>The days the certificate of a host still holds, whether they are few or not (the column; <see cref="CertDays"/> is the mark under the name).</summary>
    public int? Days { get; init; }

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
/// The routes (an explorer table). A folding block for every domain with its head (the name, its number of routes, a menu and the switch of the domain) and the routes under it as a tree: the domain's own host, its paths, its subdomains
/// and theirs. A row is pressed to edit the route; it shows the target, whether it answers, who reaches it, the requests of the last 24 hours, the way to its statistics and its switch; a wide window has more columns (errors, certificate, type).
/// The switch to the history, the search and the filters are one bar (the choice lives in the address), and everything works without script. Twenty-five rows to a page by cursor, so a page stays small whatever the number of routes is:
/// a domain with many routes goes on on the next page under its head again.
/// </summary>
[Page("/routes", "proxy.read")]
public sealed class RoutesPage(ReadRoutes read, ReadHostRequests requests) : Page
{
    private RouteList _list = new([], null, 0, false, false, 21);
    private string _q = "", _here = "/routes";
    private string[] _chosen = [], _domains = [];
    private string? _after;
    private bool _canWrite, _stats;
    private List<TableGroup<RouteNode>> _groups = [];

    public override async ValueTask Load(PageContext c)
    {
        if (c.Query("view") == "history") { c.Redirect("/routes/history"); return; }   // the switch of the bar (ViewSwitch) asks the list's own address
        _canWrite = c.Allows("proxy.write");
        _stats = c.Allows("stats.read");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _chosen = [.. c.QueryAll("f").Where(f => f is "wait" or "login" or "apps" or "home" or "off" or "down").Distinct()];
        _domains = [.. c.QueryAll("d").Where(d => d.Length is > 0 and <= 253 && !d.Contains(',')).Distinct()];
        _after = c.Query("after");
        _here = c.Here;
        var result = await c.Run(read, new RouteListQuery(_q, string.Join(',', _chosen), _after, string.Join(',', _domains)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        _groups = Groups(_list, _canWrite, _here);
        // one read for the whole page; a person who may not read the statistics gets no columns for them
        if (_stats && await c.Run(requests, default(None)) is { Ok: true } counted)
        {
            var most = counted.Value.ByHost.Count == 0 ? 0 : counted.Value.ByHost.Values.Max(static x => x.Requests);
            foreach (var g in _groups) Count(g.Rows, counted.Value.ByHost, most);
        }
    }

    private static void Count(IEnumerable<RouteNode> level, IReadOnlyDictionary<string, HostCount> byHost, long most)
    {
        foreach (var n in level)
        {
            if (n.Kind == "host" && !n.Host.Contains('*')) { n.Requests = byHost.GetValueOrDefault(n.Host); n.MostRequests = most; }
            if (n.Kids is { } kids) Count(kids, byHost, most);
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
            var node = new RouteNode(host ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, RoutePending.MarkedDays(row.CertDays, warnDays), row.Target, stillOpen: row.StillOpen) { Days = host ? row.CertDays : null };   // a certificate is marked from the days the settings say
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

    /// <summary>The statistics of one host.</summary>
    public static string StatsOf(string host) => "/statistics?host=" + Uri.EscapeDataString(host);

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

    /// <summary>Who reaches a route, in the words of its form: everyone, after a sign-in, only from the home network. A long one wraps beside its icon.</summary>
    private static void Access(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("line"u8);
        // a sign-in the proxy does not run yet is never called one: the address is served open until the apply
        if (n.StillOpen) { Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Strong); h.T("rt.state.still_open"); h.Close(Tag.Strong); h.Close(Tag.Span); return; }
        Icon.WriteSmall(ref h, r.Protected ? Ic.Lock : r.HomeOnly ? "home" : Ic.Globe);
        h.Open(Tag.Span);
        if (r.Protected) h.T("rt.access.login"); else if (!r.HomeOnly) h.T("rt.access.open");
        if (r.HomeOnly) { if (r.Protected) h.Text(" · "); h.T("rt.access.home"); }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    /// <summary>The number with its word (a card has no column head) and a bar that compares it with the busiest host.</summary>
    private static void Requests(ref Html h, RouteNode n)
    {
        if (n.Requests is not { } count) return;
        h.Text(StatsViewBody.Number(h.Texts, count.Requests) + " " + h.Plain("rt.requests.unit"));
        new Meter((double)count.Requests, Math.Max(1, n.MostRequests)) { Bare = true, LabelKey = "rt.col.requests" }.Write(ref h);
    }

    private static void Errors(ref Html h, RouteNode n)
    {
        if (n.Requests is not { Requests: > 0 } count) return;
        h.Text(StatsViewBody.Share(h.Texts, count.Errors * 1.0 / count.Requests));
    }

    private static void Certificate(ref Html h, RouteNode n)
    {
        if (n.Days is not { } days) return;
        if (days < 0) h.T("rt.mark.expired"); else if (days < 1) h.T("rt.mark.less_day"); else h.Plural("cert.days_left", days);
    }

    private static void Kind(ref Html h, RouteNode n) => h.T("rt.type." + n.Route!.Kind);

    private static void StatsButton(ref Html h, RouteNode n)
    {
        if (n.Kind != "host" || n.Host.Contains('*')) return;
        new LinkButton(StatsOf(n.Host), "nav.stats", ButtonKind.Quiet) { IconName = Ic.Activity, IconOnly = true, Mini = true }.Write(ref h);
    }

    private static void EditButton(ref Html h, RouteNode n)
    {
        if (n.Route is { } r) new LinkButton("/routes/" + r.Id.ToString("D"), "rt.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Mini = true }.Write(ref h);
    }

    /// <summary>The columns: host, target, reachability, access, requests, statistics (and on a wide window errors, certificate, type); edit stands in the column of the domain's menu, and the switch is the table's own last column.</summary>
    private Column<RouteNode>[] Columns()
    {
        var list = new List<Column<RouteNode>>(10)
        {
            new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n), Wrap = true, Width = ColumnWidth.Wide },     // a fixed width: without it the name takes 44 % and the target nothing
            new("rt.col.target", static (ref Html h, RouteNode n) => Target(ref h, n)) { OwnLine = true, Wrap = true },
            new("rt.col.health", static (ref Html h, RouteNode n) => Health.Write(ref h, n.Target, h.Context.Now)) { Wrap = true },
            new("rt.access", static (ref Html h, RouteNode n) => Access(ref h, n)) { Wrap = true, OwnLine = true },     // a line of its own on a card, so it is never cut
        };
        if (_stats)
        {
            list.Add(new("rt.col.requests", static (ref Html h, RouteNode n) => Requests(ref h, n)) { Width = ColumnWidth.Narrow, Wrap = true });
            list.Add(new("rt.col.errors", static (ref Html h, RouteNode n) => Errors(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Small, End = true, PhoneHide = true });
        }
        list.Add(new("rt.note.cert", static (ref Html h, RouteNode n) => Certificate(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Narrow, PhoneHide = true });
        list.Add(new("rt.type", static (ref Html h, RouteNode n) => Kind(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Narrow, PhoneHide = true });
        if (_stats) list.Add(new("nav.stats", static (ref Html h, RouteNode n) => StatsButton(ref h, n)) { Width = ColumnWidth.Small, PhoneHide = true });
        return [.. list];
    }

    /// <summary>What is special about a route, quiet under its name; nothing for a route that is as most are (made by hand, applied, with a certificate that lasts). Who reaches it has a column of its own.</summary>
    internal static void Notes(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var waits = n.Pending && r.Enabled && !n.StillOpen;     // an address that is still open says so in the column "access"
        var runsOut = n.Kind == "host" && n.CertDays is not null;
        if (!waits && n.MadeBy is null && !runsOut) return;
        h.Open(Tag.Div);
        new Muted(new Piece((ref Html w) =>
        {
            var any = false;
            if (waits) { Dot(ref w, ref any); w.T("rt.state.wait"); }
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

    private string Address(string? after)
    {
        var parts = new List<string>(3);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        foreach (var f in _chosen) parts.Add("f=" + f);
        foreach (var d in _domains) parts.Add("d=" + Uri.EscapeDataString(d));
        if (after is not null) parts.Add("after=" + after);
        return parts.Count == 0 ? "/routes" : "/routes?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.routes");     // the heading stands on a wide screen, with "New route" beside it (the owner, 22 Dec)
        if (_canWrite && _list.AnyDomain) page.Add(new ActionBar(null, null, new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus }));
        var filtered = _q.Length > 0 || _chosen.Length > 0 || _domains.Length > 0;
        if (!_list.AnyDomain && !filtered)
        {
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.no_domain", _canWrite ? DomainLinks.List : null, "domains.new"));
            return;
        }
        // a choice that would find nothing for want of such routes is not offered
        List<Choice> shows = [new("wait", "rt.filter.wait"), new("login", "rt.filter.login")];
        if (_list.FromApps > 0 || _chosen.Contains("apps")) shows.Add(new("apps", "rt.filter.apps"));
        if (_list.HomeOnly > 0 || _chosen.Contains("home")) shows.Add(new("home", "rt.filter.home"));
        if (_list.Down > 0 || _chosen.Contains("down")) shows.Add(new("down", "rt.filter.down"));
        shows.Add(new("off", "route.filter.off"));
        // ONE bar above the table (UI-20): search, domain, what to show and the switch to the history
        var head = new FilterBar("rt.search", "/routes",
            [FilterItem.Multi("d", "rt.filter.domain", [.. (_list.Domains ?? []).Select(d => new Choice(d, "", Text: d))], _domains), FilterItem.Multi("f", "route.filter", [.. shows], _chosen)])
        {
            SearchValue = _q, SearchPlaceholderKey = "rt.search",
            Views = new ViewSwitch("view", "routes", new ViewChoice("routes", "nav.routes", "list"), new ViewChoice("history", "rt.history", Ic.Clock)),
        };
        var here = _here;
        page.Add(new Table<RouteNode>(new TableGroups<RouteNode>(_groups), Columns(), "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Children = static n => n.Kids,
            Key = "routes-4",     // a new key with the new columns: widths a browser kept for the old ones would squeeze the name
            Head = head,
            Status = new TableStatus(RoutesPendingStatusPart.Place(), TextCh: 40),
            Foot = new Pager(_list.Next is { } next ? Address(next) : null),
            // a search or a filter that finds nothing keeps its bar and the head of the table; the table itself says "No matches" and leads back to all of them
            KeepHeadWhenEmpty = true,
            // the edit key of a wide row stands in the column that holds the domain's menu; a card and a right click have the menu
            Actions = _canWrite ? static (ref Html h, RouteNode n) => EditButton(ref h, n) : null,
            RowMenu = _canWrite ? new TableMenu<RouteNode>(static n => n.Route!.Id, _stats
                    ? [MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit), MenuItem.Link("nav.stats", "/routes/" + TableMenu<RouteNode>.IdMark + "?stats=1", Ic.Activity),
                       MenuItem.Separator(), MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))]
                    : [MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit), MenuItem.Separator(), MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))])
                { PhoneOnly = true } : null,
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null } : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        });
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}
