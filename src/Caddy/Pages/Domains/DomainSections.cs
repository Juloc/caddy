using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>The first routes of a domain as a section of its page: the table of the routes page (the same columns, levels, menu and switch), so a route looks and works the same in both places; the rest is behind "All in Routes".</summary>
internal static class DomainRoutesSection
{
    public static IComponent Build(DomainRoutes data, bool canRoute, string here)
    {
        var d = data.Head.Domain;
        var add = canRoute && data.Routes.Items.Count > 0 ? new LinkButton("/routes/new?domain=" + d.Id, "bar.route", ButtonKind.Tonal) { IconName = Ic.Plus } : null;
        var domain = new RouteDomain(d.Id, d.Name, d.Enabled, data.Head.Routes);
        var rows = data.Routes.Items.Select((r, i) => new RouteListRow(domain, r, null, false, null, data.Targets?[i])).ToList();
        return new PageSection("routes", "nav.routes", add,
            new Table<RouteNode>(RoutesPage.Tree(domain, rows, 0), RoutesPage.Columns, "dp.routes.empty")
            {
                LabelKey = "nav.routes",
                Explorer = true,
                Key = "domain-routes",
                Children = static n => n.Kids,
                Empty = new EmptyState(Ic.List, "dp.routes.empty", null, canRoute ? "/routes/new?domain=" + d.Id : null, "bar.route"),
                RowMenu = canRoute ? RoutesPage.RowMenu() : null,
                Active = canRoute ? RoutesPage.Active(here) : null,
            },
            data.Head.Routes > data.Routes.Items.Count ? new MoreLink("/routes?q=" + Uri.EscapeDataString(d.Name), "dm.all_routes") : new Text(""));
    }
}

/// <summary>The DDNS jobs of a domain as a section of its page: the name each keeps, its type, the address it set last, its state (and why it is not fine) and when it ran. A job is paused and resumed by a small form in its row, edited and deleted on pages of their own. A domain without a provider has no jobs and says so.</summary>
internal static class DomainDdnsSection
{
    private static readonly Column<DdnsJob>[] Columns =
    [
        new("dn.name", static (ref Html h, DdnsJob j) => { h.Open(Tag.Strong); new AddressText(j.FullName).Write(ref h); h.Close(Tag.Strong); }) { Link = static (ref Html h, DdnsJob j) => h.SetUrl(Attr.Href, "/ddns/", j.Id), Wrap = true, KeepWide = true },
        new("dn.col.type", static (ref Html h, DdnsJob j) => h.Text(j.RecordType)) { From = ColumnFrom.M, Width = ColumnWidth.Narrow },
        new("dp.col.address", static (ref Html h, DdnsJob j) => { if (j.LastValue is { } v) new MonoText(v).Write(ref h); else h.T("ddns.no_value"); }) { OwnLine = true, Wrap = true },
        new("dp.col.state", static (ref Html h, DdnsJob j) => State(ref h, j)) { State = true, Wrap = true },
        new("dp.col.checked", static (ref Html h, DdnsJob j) => Ran(ref h, j)) { From = ColumnFrom.L, OwnLine = true, Wrap = true },
    ];

    internal static void State(ref Html h, DdnsJob j)
    {
        var kind = !j.Enabled ? "" : j.State switch { "ok" => "ok", "new" => "", "uncertain" or "error" => "warn", _ => "danger" };
        Badge.Write(ref h, j.Enabled ? "ddns.state." + j.State : "dd.paused", kind);
        if (j.Enabled) Detail(ref h, j);
    }

    /// <summary>Why a job is not fine, in words: its state detail is a code and a value ("ddns.found 192.0.2.7").</summary>
    internal static bool Detail(ref Html h, DdnsJob j)
    {
        if (j.StateDetail is not { Length: > 0 } detail || j.State == "ok") return false;
        var space = detail.IndexOf(' ');
        var code = space < 0 ? detail : detail[..space];
        var key = "ddns.detail." + code;
        if (!h.Texts.Has(key)) return false;
        h.Text(" "); h.T(key, "value", space < 0 ? "" : detail[(space + 1)..]);
        return true;
    }

    private static void Ran(ref Html h, DdnsJob j)
    {
        if (j.LastRunAt is { } at) { h.T("ddns.ran_prefix"); h.Text(" "); h.Ago(at); h.Text(" · "); h.T("dp.every", "n", Math.Max(1, j.IntervalSeconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        else h.T("ddns.not_run");
    }

    public static IComponent Build(DomainDdns data, bool canWrite, string here)
    {
        var d = data.Head.Domain;
        if (d.DnsProviderId is null) return new PageSection("ddns", "dm.part.ddns", null, new Muted("dm.ddns.no_provider"));
        var add = canWrite && d.Enabled && data.Jobs.Items.Count > 0 ? new LinkButton($"/domains/{d.Id}/ddns/new", "ddns.new", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true } : null;
        return new PageSection("ddns", "dm.part.ddns", add,
            new Table<DdnsJob>(data.Jobs.Items, Columns, "dp.ddns.empty.title")
            {
                LabelKey = "dm.part.ddns",
                Explorer = true,
                Key = "domain-ddns",
                Empty = new EmptyState(Ic.Refresh, "dp.ddns.empty.title", "ddns.hint", canWrite && d.Enabled ? $"/domains/{d.Id}/ddns/new" : null, "ddns.new"),
                RowMenu = canWrite ? new TableMenu<DdnsJob>(static j => j.Id,
                    MenuItem.Link("rt.edit", "/ddns/" + TableMenu<DdnsJob>.IdMark, Ic.Edit),
                    MenuItem.Separator(),
                    MenuItem.Link("common.delete", "/ddns/" + TableMenu<DdnsJob>.IdMark + "/delete", Ic.Trash, danger: true)) : null,
                Active = canWrite ? new TableActive<DdnsJob>("rt.active", static j => j.Enabled, static j => j.Id, "/ddns/", "/enabled", here) : null,
            },
            new Pager(data.Jobs.Next is { } next ? $"/domains/{d.Id}?ddns_after={next}#ddns" : null));
    }
}

/// <summary>The DNS records of a domain as a section of its page. The section itself is fast and holds no call to the provider: the search, the changes that wait and, in its place at a fixed height, the records, which are a part (DnsRecordsPart) because reading them is a login at the provider. Without script the place is a link to the part. A domain without a provider, or one that lives in the zone of another domain, says so and leads to what to do.</summary>
internal static class DomainDnsSection
{
    public static IComponent Build(DnsTab tab, bool canWrite, bool canEdit, FormState form, string query, string after, bool refresh)
    {
        var head = tab.Head;
        var d = head.Domain;
        if (d.DnsProviderId is null)
            return new PageSection("dns", "dm.part.dns", null, new Muted("dm.dns.none"), canEdit ? new El(Tag.Div, new LinkButton($"/domains/{d.Id}/edit", "dp.connect", ButtonKind.Tonal) { IconName = Ic.Plus }).Class("cluster") : new Text(""));
        if (head.Parent is { } parent)
            return new PageSection("dns", "dm.part.dns", null, new Muted("err.dns.in_parent_zone"), new El(Tag.Div, new El(Tag.A, new Say("dp.open_parent", ("name", parent.Name))).Set(Attr.Href, $"/domains/{parent.Id}")).Class("cluster"));
        var parts = new List<string>(3);
        if (query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(query));
        if (after.Length > 0) parts.Add("after=" + Uri.EscapeDataString(after));
        if (refresh) parts.Add("refresh=1");
        var partAddress = $"/domains/{d.Id}/dns/records" + (parts.Count == 0 ? "" : "?" + string.Join('&', parts));
        var body = new List<IComponent>();
        if (tab.Staged.Count > 0) body.Add(new StagedPanel(d.Id, d.Name, tab.Staged, canWrite));
        body.Add(new Deferred(partAddress, 400, 400));
        return new PageSection("dns", "dm.part.dns", canWrite ? new LinkButton($"/domains/{d.Id}/dns/new", "dp.add_record", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true } : null, [.. body]);
    }
}
