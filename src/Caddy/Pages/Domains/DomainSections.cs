using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>The routes of a domain as a section of its page: the host (with its path), what the route does and whether it is active, fifty to a page. The routes themselves are made and changed on the pages of Routes; this only shows them next to the DNS and the certificates of the same domain and leads there.</summary>
internal static class DomainRoutesSection
{
    private static readonly Column<RouteData>[] Columns =
    [
        new("rt.col.host", static (ref Html h, RouteData r) => Host(ref h, r)) { Link = static (ref Html h, RouteData r) => h.SetUrl(Attr.Href, "/routes/", r.Id) },
        new("rt.col.target", static (ref Html h, RouteData r) => Target(ref h, r)),
        new("dp.col.state", static (ref Html h, RouteData r) => State(ref h, r)),
    ];

    private static void Host(ref Html h, RouteData r) { h.Open(Tag.Strong); h.Text(r.Label.Length == 0 ? "@" : r.Label); h.Close(Tag.Strong); if (r.PathPrefix != "/") { h.Text(" "); h.Open(Tag.Span); h.Class("mono"u8); h.Class("muted"u8); h.Text(r.PathPrefix); h.Close(Tag.Span); } }

    /// <summary>What a route does in one line: where it passes on to, where it redirects, or that it answers itself.</summary>
    private static void Target(ref Html h, RouteData r)
    {
        h.Open(Tag.Span); h.Class("rt-target"u8);
        switch (r.Kind)
        {
            case RouteKinds.Proxy: h.Text(r.UpstreamHost ?? ""); h.Text(":"); h.Text((r.UpstreamPort ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            case RouteKinds.Redirect: h.Text(r.RedirectPermanent ? "301 → " : "302 → "); h.Text(r.RedirectTarget ?? ""); break;
            case RouteKinds.Answer: h.T("route.answer.short", "status", (r.AnswerStatus ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
            default: h.T("route.custom.short"); break;
        }
        h.Close(Tag.Span);
    }

    private static void State(ref Html h, RouteData r)
    {
        h.Open(Tag.Span); h.Class("dm-state"u8);     // the badge and the lock stay on one line
        Badge.Write(ref h, r.Enabled ? "rt.active" : "route.filter.off", r.Enabled ? "ok" : "");
        if (r.Protected) { h.Open(Tag.Span); h.Class("dm-lock"u8); h.AttrT(Attr.Title, "rt.mark.login"); h.AttrT(Attr.AriaLabel, "rt.mark.login"); h.Set(Attr.Role, "img"); Icon.Write(ref h, Ic.Lock); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    public static IComponent Build(DomainRoutes data, bool canRoute)
    {
        var d = data.Head.Domain;
        var add = canRoute && data.Routes.Items.Count > 0 ? new LinkButton("/routes/new?domain=" + d.Id, "bar.route", ButtonKind.Tonal) { IconName = Ic.Plus } : null;
        return new PageSection("routes", "nav.routes", add,
            new Table<RouteData>(data.Routes.Items, Columns, "dp.routes.empty")
            {
                LabelKey = "nav.routes",
                Off = static r => !r.Enabled,
                Empty = new EmptyState(Ic.List, "dp.routes.empty", null, canRoute ? "/routes/new?domain=" + d.Id : null, "bar.route"),
            },
            new Pager(data.Routes.Next is { } next ? $"/domains/{d.Id}?routes_after={next}#routes" : null),
            new El(Tag.Div, new LinkButton("/routes", "dp.routes.open", ButtonKind.Quiet) { IconName = Ic.Right }).Class("cluster"));
    }
}

/// <summary>The DDNS jobs of a domain as a section of its page: the name each keeps, its type, the address it set last, its state (and why it is not fine) and when it ran. A job is paused and resumed by a small form in its row, edited and deleted on pages of their own. A domain without a provider has no jobs and says so.</summary>
internal static class DomainDdnsSection
{
    private static readonly Column<DdnsJob>[] Columns =
    [
        new("dn.name", static (ref Html h, DdnsJob j) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(j.FullName); h.Close(Tag.Span); }) { Link = static (ref Html h, DdnsJob j) => h.SetUrl(Attr.Href, "/ddns/", j.Id) },
        new("dn.col.type", static (ref Html h, DdnsJob j) => h.Text(j.RecordType)) { From = ColumnFrom.M },
        new("dp.col.address", static (ref Html h, DdnsJob j) => { h.Open(Tag.Span); h.Class("mono"u8); if (j.LastValue is { } v) h.Text(v); else h.T("ddns.no_value"); h.Close(Tag.Span); }),
        new("dp.col.state", static (ref Html h, DdnsJob j) => State(ref h, j)) { OwnLine = true },
        new("dp.col.checked", static (ref Html h, DdnsJob j) => Ran(ref h, j)) { From = ColumnFrom.L, OwnLine = true },
    ];

    internal static void State(ref Html h, DdnsJob j)
    {
        h.Open(Tag.Span); h.Class("dp-state"u8);
        var kind = !j.Enabled ? "" : j.State switch { "ok" => "ok", "new" => "", "uncertain" or "error" => "warn", _ => "danger" };
        h.Open(Tag.Span); h.Class("badge"u8); if (kind.Length > 0) h.Class(kind);
        if (!j.Enabled) h.T("dd.paused"); else h.T("ddns.state." + j.State);
        h.Close(Tag.Span);
        if (j.Enabled && Detail(ref h, j)) { }
        h.Close(Tag.Span);
    }

    /// <summary>Why a job is not fine, in words: its state detail is a code and a value ("ddns.found 192.0.2.7").</summary>
    internal static bool Detail(ref Html h, DdnsJob j)
    {
        if (j.StateDetail is not { Length: > 0 } detail || j.State == "ok") return false;
        var space = detail.IndexOf(' ');
        var code = space < 0 ? detail : detail[..space];
        var key = "ddns.detail." + code;
        if (!h.Texts.Has(key)) return false;
        h.Open(Tag.Span); h.Class("muted"u8); h.T(key, "value", space < 0 ? "" : detail[(space + 1)..]); h.Close(Tag.Span);
        return true;
    }

    private static void Ran(ref Html h, DdnsJob j)
    {
        h.Open(Tag.Span); h.Class("muted"u8);
        if (j.LastRunAt is { } at) { h.T("ddns.ran_prefix"); h.Text(" "); h.Ago(at); h.Text(" · "); h.T("dp.every", "n", Math.Max(1, j.IntervalSeconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        else h.T("ddns.not_run");
        h.Close(Tag.Span);
    }

    public static IComponent Build(DomainDdns data, bool canWrite, string here)
    {
        var d = data.Head.Domain;
        if (d.DnsProviderId is null) return new PageSection("ddns", "dm.part.ddns", null, new El(Tag.P, new T("dm.ddns.no_provider")).Class("muted"));
        var add = canWrite && d.Enabled && data.Jobs.Items.Count > 0 ? new LinkButton($"/domains/{d.Id}/ddns/new", "ddns.new", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true } : null;
        return new PageSection("ddns", "dm.part.ddns", add,
            new Table<DdnsJob>(data.Jobs.Items, Columns, "dp.ddns.empty.title")
            {
                LabelKey = "dm.part.ddns",
                Off = static j => !j.Enabled,
                Empty = new EmptyState(Ic.Refresh, "dp.ddns.empty.title", "ddns.hint", canWrite && d.Enabled ? $"/domains/{d.Id}/ddns/new" : null, "ddns.new"),
                Actions = canWrite ? (ref Html h, DdnsJob j) =>
                {
                    RowAction.Post(ref h, "/ddns/", j.Id, "/enabled", j.Enabled ? "dd.pause" : "dd.resume", j.Enabled ? "pause" : "play", RowKind.Quiet, "enabled", j.Enabled ? "0" : "1", here);
                    RowAction.Link(ref h, "/ddns/", j.Id, "", "rt.edit", Ic.Edit);
                    RowAction.Link(ref h, "/ddns/", j.Id, "/delete", "common.delete", Ic.Trash, RowKind.Danger);
                } : null,
            },
            new Pager(data.Jobs.Next is { } next ? $"/domains/{d.Id}?ddns_after={next}#ddns" : null));
    }
}

/// <summary>The certificates of a domain are not shown a second time (user test C2): the section says how the one that runs out first stands and leads to the list of all certificates, filtered to this domain.</summary>
internal static class DomainCertsSection
{
    public static IComponent Build(DomainHead head)
    {
        var d = head.Domain;
        var open = new LinkButton("/certificates?domain=" + Uri.EscapeDataString(d.Name), "dp.certs.open", ButtonKind.Tonal) { IconName = Ic.Lock };
        return new PageSection("certs", "dm.part.certs", open,
            new CertSummary(head.Soonest));
    }

    private sealed class CertSummary(CertificateRow? soonest) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.P); h.Class("dm-cert-line"u8);
            CertBadge.Write(ref h, soonest, true);
            h.Close(Tag.P);
        }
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
            return new PageSection("dns", "dm.part.dns", null, new El(Tag.P, new T("dm.dns.none")).Class("muted"), canEdit ? new El(Tag.Div, new LinkButton($"/domains/{d.Id}/edit", "dp.connect", ButtonKind.Tonal) { IconName = Ic.Plus }).Class("cluster") : new Text(""));
        if (head.Parent is { } parent)
            return new PageSection("dns", "dm.part.dns", null, new El(Tag.P, new T("err.dns.in_parent_zone")), new El(Tag.Div, new El(Tag.A, new Say("dp.open_parent", ("name", parent.Name))).Class("btn").Class("tonal").Set(Attr.Href, $"/domains/{parent.Id}")).Class("cluster"));
        var parts = new List<string>(3);
        if (query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(query));
        if (after.Length > 0) parts.Add("after=" + Uri.EscapeDataString(after));
        if (refresh) parts.Add("refresh=1");
        var partAddress = $"/domains/{d.Id}/dns/records" + (parts.Count == 0 ? "" : "?" + string.Join('&', parts));
        var search = new Form($"/domains/{d.Id}", new FormControl("q", "common.search", form, ControlKind.Search, maxLength: 100, start: query).LabelHidden("dn.search").Hints("off")) { Get = true, Layout = "" };
        List<IComponent> bar = [search, new LinkButton($"/domains/{d.Id}/dns/history", "dn.history", ButtonKind.Quiet) { IconName = Ic.Clock }, new LinkButton($"/domains/{d.Id}?refresh=1", "dn.refresh", ButtonKind.Quiet) { IconName = Ic.Refresh }];
        var body = new List<IComponent> { new StyleLink("p/DnsTabPage.css"), new El(Tag.Div, [.. bar]).Class("dns-toolbar") };
        if (tab.Staged.Count > 0) body.Add(new StagedPanel(d.Id, d.Name, tab.Staged, canWrite));
        body.Add(new Deferred(partAddress, 400, 400) { Uses = ["p/DnsTabPage.css"] });
        return new PageSection("dns", "dm.part.dns", canWrite ? new LinkButton($"/domains/{d.Id}/dns/new", "dp.add_record", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true } : null, [.. body]);
    }
}

/// <summary>Links a stylesheet of a page (a component that writes nothing else).</summary>
internal sealed class StyleLink(string file) : IComponent
{
    public void Write(ref Html h) => h.Use(file);
}
