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

    /// <summary>The days the certificate of a host still holds, whether they are few or not (the column; <see cref="CertDays"/> is the mark under the name).</summary>
    public int? Days { get; init; }

    /// <summary>What an apply would do with the route ("new", "changed", "off", "on"); null while nothing waits.</summary>
    public string? Change { get; init; }

    /// <summary>How far under a host of the list the row stands (0: at the first level).</summary>
    public int Depth { get; set; }

    public string Host => Label.Length == 0 ? Domain.Name : Label + "." + Domain.Name;

    /// <summary>The person folded the rows under this one away (<c>?closed=</c>).</summary>
    public bool Closed { get; set; }

    /// <summary>The rows under this one: the paths of the host, and the hosts below it (<c>nas.os</c> under <c>os</c>). Null when there are none.</summary>
    public List<RouteNode>? Kids { get; private set; }

    /// <summary>The label of the row this one stands under; null at the first level.</summary>
    public string? Under { get; private set; }

    /// <summary>What names the row at its level: the part of the host the row above does not say yet ("docs", "nas"), or the domain itself.</summary>
    public string Own => Label.Length == 0 ? Domain.Name : Under is { Length: > 0 } up && Label.EndsWith("." + up, StringComparison.Ordinal) ? Label[..^(up.Length + 1)] : Label;

    public void Add(RouteNode kid) { kid.Under = Label; (Kids ??= []).Add(kid); }
}

/// <summary>
/// The routes, one list: a line for every route, a route's paths and the hosts below it indented under it and folded away with a key that says how many. A line shows the host, the target, who reaches it, whether the target answers and the requests of the last
/// 24 hours as a number with its course; its keys open the address and the window of the route, its switch turns it on or off, and the rest (statistics, delete) is behind "⋯". The history is the other tab of the same head. Search, domain and what to show stand in ONE bar,
/// the head of a column sorts, and everything works without script. The list is read whole (the requests are not in the database, and a tree is cut between hosts, never inside one) and shown twenty rows to a page.
/// </summary>
[Page("/routes", "proxy.read")]
// every row carries its switch, its two keys and its course of the day: twenty rows are about 130 kB
[Budget(Kb = 160)]
public sealed class RoutesPage(ReadRouteTable read, ReadHostRequests requests, CountPending pending) : Page
{
    private const int PerPage = 20;
    private static readonly string[] SortKeys = ["host", "target", "access", "health", "requests"];

    private RouteList _list = new([], null, 0, false, false, 21);
    private string _q = "", _here = "/routes";
    private string[] _chosen = [], _domains = [];
    private Guid[] _closed = [];
    private Guid? _after;
    private (string Key, bool Descending) _sort = ("host", false);
    private bool _canWrite, _stats;
    private int _waiting, _count;
    private List<RouteNode> _shown = [];
    private readonly List<RouteNode> _rows = [];
    private Guid? _next;

    public override async ValueTask Load(PageContext c)
    {
        if (c.Query("view") == "history") { c.Redirect("/routes/history"); return; }   // the switch of the bar (ViewSwitch) asks the list's own address
        _canWrite = c.Allows("proxy.write");
        _stats = c.Allows("stats.read");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        _chosen = [.. c.QueryAll("f").Where(f => f is "wait" or "login" or "apps" or "home" or "off" or "down").Distinct()];
        _domains = [.. c.QueryAll("d").Where(d => d.Length is > 0 and <= 253 && !d.Contains(',')).Distinct()];
        _closed = [.. c.QueryAll("closed").Select(static x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Where(static id => id != Guid.Empty).Distinct().Take(100)];
        _after = c.QueryGuid("after");
        _sort = TableSort.Parse(c.Query("sort"), c.Query("dir"), SortKeys, "host", false);
        _here = c.Here;
        var result = await c.Run(read, new RouteListQuery(_q, string.Join(',', _chosen), null, string.Join(',', _domains)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        var top = new List<RouteNode>(_list.Rows.Count);
        for (var i = 0; i < _list.Rows.Count;)
        {
            var domain = _list.Rows[i].Domain;
            var rows = new List<RouteListRow>();
            while (i < _list.Rows.Count && _list.Rows[i].Domain.Id == domain.Id) rows.Add(_list.Rows[i++]);
            top.AddRange(Tree(domain, rows, _list.WarnDays));
        }
        // one read for the whole page; a person who may not read the statistics gets no column for them
        if (_stats && await c.Run(requests, default(None)) is { Ok: true } counted) Count(top, counted.Value.ByHost);
        _count = _list.Rows.Count(static r => r.Route is not null);
        Sort(top, _sort.Key, _sort.Descending);
        // twenty rows to a page, cut between two hosts of the first level
        var from = _after is { } a ? top.FindIndex(n => n.Route!.Id == a) + 1 : 0;
        for (var rows = 0; from < top.Count && rows < PerPage; from++)
        {
            _shown.Add(top[from]);
            rows += Size(top[from]);
        }
        _next = from < top.Count && _shown.Count > 0 ? _shown[^1].Route!.Id : null;
        foreach (var n in _shown) Lay(n, 0);
        // the key "Review changes (n)": only for a person who may apply, and only when something waits (one trip)
        _waiting = await PendingKey.Count(c, pending);
    }

    private static int Size(RouteNode n) => 1 + (n.Kids?.Sum(Size) ?? 0);

    /// <summary>The rows of the table in order: a route, then what stands under it unless it was folded away. The table is flat; how deep a row stands is said by its indentation.</summary>
    private void Lay(RouteNode n, int depth)
    {
        n.Depth = depth;
        n.Closed = _closed.Contains(n.Route!.Id);
        _rows.Add(n);
        if (n.Kids is { } kids && !n.Closed) foreach (var kid in kids) Lay(kid, depth + 1);
    }

    private static void Count(IEnumerable<RouteNode> level, IReadOnlyDictionary<string, HostCount> byHost)
    {
        foreach (var n in level)
        {
            if (n.Kind == "host" && !n.Host.Contains('*')) n.Requests = byHost.GetValueOrDefault(n.Host);
            if (n.Kids is { } kids) Count(kids, byHost);
        }
    }

    /// <summary>Every level by the chosen column; "host" is the order of the statement (domain, then host and path).</summary>
    private static void Sort(List<RouteNode> level, string key, bool descending)
    {
        if (key == "host") { if (descending) level.Reverse(); }
        else
        {
            Func<RouteNode, IComparable> by = key switch
            {
                "target" => static n => TargetWords(n.Route!),
                "access" => static n => (n.Route!.Protected ? 0 : n.Route!.HomeOnly ? 1 : 2),
                "health" => static n => n.Target?.State switch { TargetState.Down => 0, TargetState.Errors => 1, TargetState.Unknown => 2, TargetState.Answers => 3, _ => 4 },
                _ => static n => n.Requests?.Requests ?? -1,
            };
            var ordered = (descending ? level.OrderByDescending(by) : level.OrderBy(by)).ToList();
            level.Clear(); level.AddRange(ordered);
        }
        foreach (var n in level) if (n.Kids is { } kids) Sort(kids, key, descending);
    }

    private static string TargetWords(RouteData r) => r.Kind switch
    {
        RouteKinds.Proxy => r.UpstreamHost + ":" + r.UpstreamPort,
        RouteKinds.Redirect => r.RedirectTarget ?? "",
        _ => r.Kind,
    };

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
            var node = new RouteNode(host ? "host" : "path", domain, r.Label, r, row.MadeByLabel, row.Pending, RoutePending.MarkedDays(row.CertDays, warnDays), row.Target, stillOpen: row.StillOpen) { Days = host ? row.CertDays : null, Change = row.Change };   // a certificate is marked from the days the settings say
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

    /// <summary>The statistics of one host.</summary>
    public static string StatsOf(string host) => "/statistics?host=" + Uri.EscapeDataString(host);

    /// <summary>The address a route answers at; null for the host "*", which is no one address.</summary>
    internal static string? AddressOf(RouteNode n) => n.Route is not { } r || n.Host.Contains('*') ? null : "https://" + n.Host + (r.PathPrefix == "/" ? "" : r.PathPrefix);

    /// <summary>
    /// The name (it leads to the address itself) and how many stand under it, with the key that folds them away. What is new at its level is strong ("docs", "nas", a path) and stays whole; the rest of the host is quiet and gives way first.
    /// </summary>
    private void Host(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var address = AddressOf(n);
        var title = r.PathPrefix == "/" ? n.Host : n.Host + r.PathPrefix;
        if (n.MadeBy is { } app) title += " · " + h.Plain("rt.note.app").Replace("{app}", app, StringComparison.Ordinal);
        h.Open(Tag.Span); h.Class("rt-host"u8); if (n.Depth > 0) h.Class(n.Depth == 1 ? "rt-d1"u8 : "rt-d2"u8); h.Set(Attr.Title, title);
        h.Open(address is null ? Tag.Span : Tag.A); h.Class("rt-name"u8);
        if (address is not null) { h.Set(Attr.Href, address); h.NewTab(); }
        if (n.Kind == "path" && n.Under is not null) { h.Open(Tag.Strong); new MonoText(r.PathPrefix).Write(ref h); h.Close(Tag.Strong); }
        else
        {
            h.Open(Tag.Strong); h.Text(n.Own); h.Close(Tag.Strong);
            if (n.Host.Length > n.Own.Length) new Muted(new Text(n.Host[n.Own.Length..])) { Inline = true }.Write(ref h);
            if (r.PathPrefix != "/") { h.Text(" "); new MonoText(r.PathPrefix).Write(ref h); }
        }
        h.Close(address is null ? Tag.Span : Tag.A);
        if (n.Kids is { Count: > 0 })
        {
            var closed = n.Closed ? _closed.Where(id => id != r.Id) : _closed.Append(r.Id);
            h.Open(Tag.Span); h.Class("rt-below"u8);
            // an element of its own and no button of the kit: the links of this cell are blocks, which would stand the sign over the number
            var size = (Size(n) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            h.Open(Tag.A); h.Class("rt-fold"u8); h.Set(Attr.Href, Address(_after, _sort, closed)); h.AttrT(Attr.AriaLabel, "rt.below.name", ("n", size));
            h.Open(Tag.Span); Icon.WriteSmall(ref h, n.Closed ? Ic.Right : Ic.Down); h.Text(size); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }

    /// <summary>Who reaches a route, as a tag: behind the sign-in and home only are calm, open to everybody stands out in amber with an open lock. A sign-in the proxy does not run yet is never called one (the address is served open until the apply).</summary>
    private static void Access(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        if (n.StillOpen) { StateTag.Write(ref h, "warn", text: h.Plain("rt.state.still_open"), icon: "unlock", even: false); return; }
        var (state, icon, key, more) = r.Protected ? ("hidden", r.HomeOnly ? "home" : Ic.Lock, "rt.zugang.login", r.HomeOnly ? "rt.zugang.login_home" : null)
            : r.HomeOnly ? ("hidden", "home", "rt.zugang.home", (string?)null) : ("warn", "unlock", "rt.zugang.open", null);
        h.Open(Tag.Span); h.Set(Attr.Title, h.Plain(more ?? key));
        StateTag.Write(ref h, state, key, icon: icon, even: false);
        h.Close(Tag.Span);
    }

    /// <summary>
    /// How a row stands, as ONE tag with a word: a target that does not answer first, else a certificate that runs out, else what an apply would do with the route, else whether the target answers. What the word means is in its title.
    /// </summary>
    private static void Reach(ref Html h, RouteNode n)
    {
        var down = n.Target is { State: TargetState.Down or TargetState.Errors };
        if (!down && n.Kind == "host" && n.CertDays is { } days)
        {
            var left = days < 0 ? h.Plain("rt.mark.expired") : days < 1 ? h.Plain("rt.mark.less_day") : h.Plain("rt.mark.days").Replace("{n}", days.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Word(ref h, "warn", Ic.Alert, "rt.badge.cert", h.Plain("rt.note.cert") + " " + left);
        }
        else if (!down && n.Change is { } change) Word(ref h, "waiting", Ic.Clock, "rt.badge." + change, h.Plain("rt.badge." + change + ".line"));
        else if (n.Target is { } t) Health.Pill(ref h, t);

        static void Word(ref Html h, string state, string icon, string key, string line)
        {
            h.Open(Tag.Span); h.Set(Attr.Title, line);
            StateTag.Write(ref h, state, key, icon: icon, even: false);
            h.Close(Tag.Span);
        }
    }

    /// <summary>The target on one line, the whole of it in the title.</summary>
    private static void TargetCell(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        var whole = r.Kind switch
        {
            RouteKinds.Proxy => r.UpstreamHost + ":" + r.UpstreamPort,
            RouteKinds.Redirect => (r.RedirectPermanent ? "301 → " : "302 → ") + r.RedirectTarget,
            RouteKinds.Answer => h.Plain("route.answer.short").Replace("{status}", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            _ => h.Plain("route.custom.short"),
        };
        h.Open(Tag.Span); h.Class("rt-cut"u8); h.Set(Attr.Title, whole); Target(ref h, n); h.Close(Tag.Span);
    }

    /// <summary>The number of the last 24 hours and its course by the hour (nothing to draw without a request).</summary>
    private static void Requests(ref Html h, RouteNode n)
    {
        if (n.Kind != "host" || n.Host.Contains('*')) return;
        var count = n.Requests ?? default;
        var number = StatsViewBody.Number(h.Texts, count.Requests);
        h.Open(Tag.Div); h.Class("line"u8);
        h.Open(Tag.Span); h.Class("rt-num"u8); h.Text(number); h.Close(Tag.Span);
        if (count.Requests > 0 && count.Hours is { } hours)
        {
            h.Open(Tag.Span); h.Class("grow"u8);
            new Spark([.. hours.Select(static x => (double)x)]) { Form = PartForm.A }.Write(ref h);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
    }

    /// <summary>The two keys of a row: open the address, open the window of the route. A row without one of them keeps its place (UI-19).</summary>
    private void RowButtons(ref Html h, RouteNode n)
    {
        if (AddressOf(n) is { } address)
        {
            // base's RowAction.Link knows only addresses made of an id; this one leads out, to the route's own address
            h.Open(Tag.A); h.Class("btn"u8); h.Class("tbl"u8); h.Class("quiet"u8); h.Class("icon-only"u8); h.Set(Attr.Href, address); h.NewTab();
            h.AttrT(Attr.AriaLabel, "rt.open"); h.AttrT(Attr.Title, "rt.open");
            Icon.WriteSmall(ref h, Ic.External);
            h.Close(Tag.A);
        }
        else RowAction.Gap(ref h);
        if (_canWrite) RowAction.Link(ref h, "/routes/", n.Route!.Id, "", "rt.edit", Ic.Edit, dialog: true);
    }

    private Column<RouteNode>[] Columns()
    {
        var list = new List<Column<RouteNode>>(5)
        {
            new("rt.col.host", (ref Html h, RouteNode n) => Host(ref h, n)) { SortKey = "host", KeepWide = true },
            new("rt.col.target", static (ref Html h, RouteNode n) => TargetCell(ref h, n)) { SortKey = "target", Width = ColumnWidth.Wide, PhoneHide = true, Priority = ColumnPriority.Medium },
            new("rt.access", static (ref Html h, RouteNode n) => Access(ref h, n)) { SortKey = "access", Width = ColumnWidth.Narrow, },
            new("rt.col.state", static (ref Html h, RouteNode n) => Reach(ref h, n)) { SortKey = "health", Width = ColumnWidth.Narrow, State = true, PhoneOrder = 0 },
        };
        if (_stats)
            list.Add(new("rt.col.requests", static (ref Html h, RouteNode n) => Requests(ref h, n))
            {
                SortKey = "requests", Width = ColumnWidth.Narrow, Priority = ColumnPriority.Low,
                PhoneHide = true,
            });
        return [.. list];
    }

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


    // ---------- the page

    private string Address(Guid? after, (string Key, bool Descending)? sort = null, IEnumerable<Guid>? closed = null)
    {
        var parts = new List<string>(6);
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        foreach (var f in _chosen) parts.Add("f=" + f);
        foreach (var d in _domains) parts.Add("d=" + Uri.EscapeDataString(d));
        if (sort is { } s && (s.Key != "host" || s.Descending)) { parts.Add("sort=" + s.Key); parts.Add("dir=" + (s.Descending ? "desc" : "asc")); }
        foreach (var id in closed ?? _closed) parts.Add("closed=" + id.ToString("D"));
        if (after is { } a) parts.Add("after=" + a.ToString("D"));
        return parts.Count == 0 ? "/routes" : "/routes?" + string.Join('&', parts);
    }

    /// <summary>The head of the list and of the history: the same title and the same tabs at the same place.</summary>
    internal static void Head(PageBody page, bool history) =>
        page.Title("nav.routes").HeadTabs(new Capsule("rt.tabs", new NavLink("/routes", "nav.routes", !history), new NavLink("/routes/history", "rt.history", history)));

    public override void Define(PageBody page)
    {
        Head(page, false);
        List<IComponent> keys = [];
        if (_canWrite && _list.AnyDomain) keys.Add(new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus });
        if (_waiting > 0) keys.Add(PendingKey.Key(_waiting));
        if (keys.Count > 0) page.Add(new ActionBar(null, null, [.. keys]) { Pill = true });
        var filtered = _q.Length > 0 || _chosen.Length > 0 || _domains.Length > 0;
        if (!_list.AnyDomain && !filtered)
        {
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.no_domain", _canWrite ? DomainLinks.List : null, "domains.new"));
            return;
        }
        if (!_list.AnyRoute && !filtered)
        {
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
            return;
        }
        // a choice that would find nothing for want of such routes is not offered
        List<Choice> shows = [new("wait", "rt.filter.wait"), new("login", "rt.filter.login")];
        if (_list.FromApps > 0 || _chosen.Contains("apps")) shows.Add(new("apps", "rt.filter.apps"));
        if (_list.HomeOnly > 0 || _chosen.Contains("home")) shows.Add(new("home", "rt.filter.home"));
        if (_list.Down > 0 || _chosen.Contains("down")) shows.Add(new("down", "rt.filter.down"));
        shows.Add(new("off", "route.filter.off"));
        // ONE bar above the table (UI-20): search, domain and what to show; on a phone the search key of the top bar opens it
        var head = new FilterBar("rt.search", "/routes",
            [FilterItem.Multi("d", "rt.filter.domain", [.. (_list.Domains ?? []).Select(d => new Choice(d, "", Text: d))], _domains), FilterItem.Multi("f", "route.filter", [.. shows], _chosen)])
        {
            SearchValue = _q, SearchPlaceholderKey = "rt.search", PhoneOnAsk = true,
            Keep = _sort.Key == "host" && !_sort.Descending ? [] : [("sort", _sort.Key), ("dir", _sort.Descending ? "desc" : "asc")],
        };
        var here = _here;
        var shown = new List<(string, string)> { ("n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture)) };
        page.Add(new Table<RouteNode>(_rows, Columns(), "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Key = "routes-6",
            Head = head,
            Sort = new TableSort(_sort.Key, _sort.Descending, Address(null, ("host", false))),
            Foot = new El(Tag.Div, new Say("table.shown", [.. shown]), new Pager(_next is { } next ? Address(next, _sort) : null)).Class("table-foot-row"),
            // a search or a filter that finds nothing keeps its bar and the head of the table; the table itself says "No matches" and leads back to all of them
            KeepHeadWhenEmpty = true,
            Actions = RowButtons,
            RowMenu = _canWrite ? new TableMenu<RouteNode>(static n => n.Route!.Id, [
                MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit, dialog: true),
                .. _stats ? [MenuItem.Link("nav.stats", "/routes/" + TableMenu<RouteNode>.IdMark + "?stats=1", Ic.Activity)] : Array.Empty<MenuItem>(),
                MenuItem.Separator(), MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))]) : null,
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route!.Enabled, static n => n.Route!.Id, "/routes/", "/active", here) : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route!.Id),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) : null,
        });
    }
}
