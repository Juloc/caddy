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
/// The switch to the history stands beside the heading, the search and the filters are one bar, and everything works without script. Twenty-five rows to a page by cursor, so a page stays small whatever the number of routes is:
/// a domain with many routes goes on on the next page under its head again.
/// </summary>
[Page("/routes", "proxy.read")]
public sealed class RoutesPage(ReadRoutes read, ReadHostRequests requests, CountPending pending) : Page
{
    private RouteList _list = new([], null, 0, false, false, 21);
    private string _q = "", _here = "/routes";
    private string[] _chosen = [], _domains = [];
    private string? _after;
    private bool _canWrite, _stats;
    private int _waiting;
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
        // the key "Review changes (n)" of the page's pill: only for a person who may apply, and only when something waits (one trip)
        if (c.Allows("proxy.apply") && await c.Run(pending, default(None)) is { Ok: true } waiting) _waiting = waiting.Value.Count;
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

    /// <summary>The name of a route on one line: what is new at its level is strong ("docs", "nas", a path), the rest of the host quiet behind it; what is cut ends in dots and stands whole in the title. The marks stand behind the name.</summary>
    private static void Host(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        h.Open(Tag.Span); h.Class("rt-host"u8); h.Set(Attr.Title, r.PathPrefix == "/" ? n.Host : n.Host + r.PathPrefix);
        Icon.Write(ref h, KindIcon(r.Kind));
        h.Open(Tag.Span); h.Class("rt-name"u8);
        if (n.Kind == "path" && n.Under is not null) { h.Open(Tag.Strong); new MonoText(r.PathPrefix).Write(ref h); h.Close(Tag.Strong); }
        else
        {
            h.Open(Tag.Strong); h.Text(n.Own); h.Close(Tag.Strong);
            if (n.Host.Length > n.Own.Length) new Muted(new Text(n.Host[n.Own.Length..])) { Inline = true }.Write(ref h);
            if (r.PathPrefix != "/") { h.Text(" "); new MonoText(r.PathPrefix).Write(ref h); }
        }
        h.Close(Tag.Span);
        Notes(ref h, n);
        h.Close(Tag.Span);
    }

    /// <summary>Who reaches a route, in one short word; a sign-in the proxy does not run yet is never called one (the address is served open until the apply) and stands out.</summary>
    private static void Access(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        if (n.StillOpen) { StateTag.Write(ref h, "warn", text: h.Plain("rt.state.still_open"), even: false); return; }
        var words = r.Protected ? h.Plain("rt.short.login") + (r.HomeOnly ? " · " + h.Plain("rt.short.home") : "") : h.Plain(r.HomeOnly ? "rt.short.home" : "rt.access.open");
        h.Open(Tag.Span); h.Class("rt-cut"u8); h.Set(Attr.Title, words); h.Text(words); h.Close(Tag.Span);
    }

    /// <summary>Whether the target answers, as ONE tag: the time when it does, else the words.</summary>
    private static void Reach(ref Html h, RouteNode n)
    {
        if (n.Target is not { } t) return;
        // a redirect, a fixed answer and a custom text have no target to ask; the column of the target says what they are
        if (t.State is TargetState.Redirect or TargetState.Fixed or TargetState.Custom) { new Muted(new T("rt.short.noneed")) { Inline = true }.Write(ref h); return; }
        if (t.State is not (TargetState.Answers or TargetState.Down or TargetState.Errors)) { Health.Tag(ref h, t); return; }
        var ms = t.Ms is { } time ? time.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u00a0ms" : null;
        var (state, icon, word) = t.State switch
        {
            TargetState.Answers => ("ok", Ic.CheckCircle, h.Plain("rt.health.answers")),
            TargetState.Errors => ("warn", Ic.Alert, h.Plain("rt.health.errors")),
            _ => ("blocked", Ic.XCircle, h.Plain("rt.short.down")),
        };
        var title = word;
        if (t.State != TargetState.Down && ms is not null) title = word + " · " + ms;
        else if (t.State == TargetState.Down && t.Since is { } since) title = word + " · " + Since(h, h.Context.Now - since);
        h.Open(Tag.Span); h.Set(Attr.Title, title);
        StateTag.Write(ref h, state, text: t.State == TargetState.Answers ? ms ?? word : word, icon: icon, even: false);
        h.Close(Tag.Span);

        static string Since(in Html h, TimeSpan span)
        {
            var (key, n) = span.TotalMinutes < 60 ? ("rt.down.min", Math.Max(1, (int)span.TotalMinutes)) : span.TotalHours < 48 ? ("rt.down.hour", (int)span.TotalHours) : ("rt.down.day", (int)span.TotalDays);
            return h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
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

    /// <summary>The number, on a card with its word (it has no column head), and on a wide row a thin bar that compares it with the busiest host.</summary>
    private static void Requests(ref Html h, RouteNode n)
    {
        if (n.Requests is not { } count) return;
        h.Open(Tag.Span); h.Class("rt-num"u8); h.Text(StatsViewBody.Number(h.Texts, count.Requests));
        h.Open(Tag.Span); h.Class("rt-unit"u8); h.Text(" " + h.Plain("rt.requests.unit")); h.Close(Tag.Span);
        h.Close(Tag.Span);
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

    /// <summary>Statistics and edit, two signs of one size side by side; a row without statistics keeps the place empty (UI-19).</summary>
    private void RowButtons(ref Html h, RouteNode n)
    {
        if (n.Route is not { } r) return;
        if (_stats)
        {
            if (n.Kind == "host" && !n.Host.Contains('*')) new LinkButton(StatsOf(n.Host), "nav.stats", ButtonKind.Quiet) { IconName = Ic.Activity, IconOnly = true, Mini = true }.Write(ref h);
            else RowAction.Gap(ref h);
        }
        if (!_canWrite) return;
        new LinkButton("/routes/" + r.Id.ToString("D"), "rt.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Mini = true }.Write(ref h);
    }

    /// <summary>The columns: host, reachability, target, access, requests (on a wide window errors, certificate, type); statistics and edit stand in the column of the domain's menu, the switch is the table's own last column.
    /// A column that says <c>From</c> gives its room to the name on a narrower table.</summary>
    private Column<RouteNode>[] Columns()
    {
        var list = new List<Column<RouteNode>>(8)
        {
            new("rt.col.host", static (ref Html h, RouteNode n) => Host(ref h, n)) { Link = static (ref Html h, RouteNode n) => EditLink(ref h, n) },
            new("rt.col.health", static (ref Html h, RouteNode n) => Reach(ref h, n)) { Width = ColumnWidth.Wide },     // app.css sets the widths: room for "antwortet nicht"
            new("rt.col.target", static (ref Html h, RouteNode n) => TargetCell(ref h, n)) { Width = ColumnWidth.Medium, From = ColumnFrom.M, PhoneHide = true },
            new("rt.access", static (ref Html h, RouteNode n) => Access(ref h, n)) { Width = ColumnWidth.Small },     // app.css makes it wide enough for "Anmeldung · Heimnetz"
        };
        if (_stats)
        {
            list.Add(new("rt.col.requests", static (ref Html h, RouteNode n) => Requests(ref h, n)) { Width = ColumnWidth.Narrow, End = true, Priority = ColumnPriority.Medium });
            list.Add(new("rt.col.errors", static (ref Html h, RouteNode n) => Errors(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Narrow, End = true, PhoneHide = true });
        }
        list.Add(new("rt.note.cert", static (ref Html h, RouteNode n) => Certificate(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Narrow, PhoneHide = true });
        list.Add(new("rt.type", static (ref Html h, RouteNode n) => Kind(ref h, n)) { From = ColumnFrom.Xl, Width = ColumnWidth.Narrow, PhoneHide = true });
        return [.. list];
    }

    /// <summary>What is special about a route, as small signs behind its name (the words in the title): it waits for an apply, its certificate runs out, an app made it. A route that is as most are has none.</summary>
    internal static void Notes(ref Html h, RouteNode n)
    {
        var r = n.Route!;
        if (n.Pending && r.Enabled && !n.StillOpen) Sign(ref h, Ic.Clock, h.Plain("rt.state.wait"));     // an address that is still open says so in the column "access"
        if (n.Kind == "host" && n.CertDays is { } days)
        {
            var left = days < 0 ? h.Plain("rt.mark.expired") : days < 1 ? h.Plain("rt.mark.less_day") : h.Plain("rt.mark.days").Replace("{n}", days.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Sign(ref h, Ic.Alert, h.Plain("rt.note.cert") + " " + left);
        }
        if (n.MadeBy is { } app) Sign(ref h, Ic.Grid, h.Plain("rt.note.app").Replace("{app}", app, StringComparison.Ordinal));

        static void Sign(ref Html h, string icon, string words)
        {
            h.Open(Tag.Span); h.Class("rt-sign"u8); h.Set(Attr.Role, "img"); h.Set(Attr.AriaLabel, words); h.Set(Attr.Title, words);
            Icon.WriteSmall(ref h, icon);
            h.Close(Tag.Span);
        }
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
        List<IComponent> keys = [];
        if (_canWrite && _list.AnyDomain) keys.Add(new LinkButton("/routes/new", "route.new", ButtonKind.Primary) { IconName = Ic.Plus });
        if (_waiting > 0) keys.Add(new LinkButton("/apply", "rt.review.n", ButtonKind.Tonal) { IconName = Ic.Send, Words = [("n", _waiting.ToString(System.Globalization.CultureInfo.InvariantCulture))] });
        if (keys.Count > 0) page.Add(new ActionBar(null, null, [.. keys]));
        // below 900 px there is no pill at the bottom and the top bar keeps to search, plus and profile: the same key floats above the phone's menu (app.css)
        if (_waiting > 0) page.Add(new El(Tag.Div, new LinkButton("/apply", "rt.review.n", ButtonKind.Primary) { IconName = Ic.Send, Words = [("n", _waiting.ToString(System.Globalization.CultureInfo.InvariantCulture))] }).Class("rt-review"));
        page.HeadTabs(new Capsule("nav.routes", new NavLink("/routes", "nav.routes", true), new NavLink("/routes/history", "rt.history")));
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
        // ONE bar above the table (UI-20): search, domain and what to show; on a phone the search key of the top bar opens it
        var head = new FilterBar("rt.search", "/routes",
            [FilterItem.Multi("d", "rt.filter.domain", [.. (_list.Domains ?? []).Select(d => new Choice(d, "", Text: d))], _domains), FilterItem.Multi("f", "route.filter", [.. shows], _chosen)])
        {
            SearchValue = _q, SearchPlaceholderKey = "rt.search", PhoneOnAsk = true,
        };
        var here = _here;
        page.Add(new Table<RouteNode>(new TableGroups<RouteNode>(_groups), Columns(), "routes.none.title")
        {
            LabelKey = "nav.routes",
            Explorer = true,
            Children = static n => n.Kids,
            Key = "routes-5",     // a new key with the new columns: widths a browser kept for the old ones would squeeze the name; app.css finds the table by it
            Head = head,
            Foot = new Pager(_list.Next is { } next ? Address(next) : null),
            // a search or a filter that finds nothing keeps its bar and the head of the table; the table itself says "No matches" and leads back to all of them
            KeepHeadWhenEmpty = true,
            // statistics and edit stand in the column that holds the domain's menu; a card opens the route when pressed, a right click or a long press has the menu
            Actions = _canWrite || _stats ? RowButtons : null,
            RowMenu = _canWrite ? new TableMenu<RouteNode>(static n => n.Route!.Id, _stats
                    ? [MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit), MenuItem.Link("nav.stats", "/routes/" + TableMenu<RouteNode>.IdMark + "?stats=1", Ic.Activity),
                       MenuItem.Separator(), MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))]
                    : [MenuItem.Link("rt.edit", "/routes/" + TableMenu<RouteNode>.IdMark, Ic.Edit), MenuItem.Separator(), MenuItem.Post("common.delete", "/routes/" + TableMenu<RouteNode>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<RouteNode>.HereMark))])
                { Button = false } : null,
            Active = _canWrite ? new TableActive<RouteNode>("rt.active", static n => n.Route?.Enabled ?? true, static n => n.Route?.Id ?? Guid.Empty, "/routes/", "/active", here) { Has = static n => n.Route is not null } : null,
            Selection = _canWrite ? new TableSelection<RouteNode>("/routes/bulk", "id", static (ref Html h, RouteNode n) => h.SetValue(Attr.Value, n.Route?.Id ?? Guid.Empty),
                new BulkAction("rt.enable", "enable", Ic.Check), new BulkAction("rt.disable", "disable", "power"), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger)) { Choosable = static n => n.Route is not null } : null,
        });
        if (!_list.AnyRoute && !filtered)
            page.Add(new EmptyState(Ic.Globe, "routes.empty.title", "routes.empty.text", _canWrite ? "/routes/new" : null, "route.new"));
    }
}
