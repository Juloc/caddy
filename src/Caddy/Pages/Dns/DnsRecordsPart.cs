using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The records of a domain, as the provider holds them: the part of the DNS tab that arrives after the page, because reading them is a login at the provider (the list of the last minute is reused; "Read again" asks the provider anew). Fifty rows to a page by cursor, a search
/// by text, the changes that wait laid over the rows (new, will change, will be deleted), the deleted ones of the last 24 hours with "Undo", the ones whose result was not confirmed or whose DDNS value changed elsewhere flagged with "Resolve". Two service calls: the records (the
/// provider) and the rest (one trip to our database). A failure of the provider is a notice in the place of the table, not an error page.
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the live records go through the provider and the store of the domain.
[Budget(Trips = 10)]
[Part("/domains/{id:guid}/dns/records", "dns.read")]
public sealed class DnsRecordsPart(ReadDnsListed list, ReadDnsTabState state, TimeProvider clock) : Part
{
    private Guid _domain;
    private bool _canWrite;
    private string _query = "";
    private DnsRows.Table _table = new([], null, 0);
    private DateTimeOffset _at;
    private Error? _error;

    public override string? TitleKey => "dm.part.dns";

    public override async ValueTask Load(PageContext c)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        _canWrite = c.Allows("dns.write");
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        var tabState = await c.Run(state, new ById(_domain));
        if (!tabState.Ok) { c.Fail(tabState.Error!); return; }
        var listed = await c.Run(list, new DnsListIn(_domain, c.QueryFlag("refresh")));
        if (!listed.Ok) { _error = listed.Error; return; }          // the provider said no: the notice stands in the place of the table
        _at = listed.Value.At;
        var changes = tabState.Value.Changes;
        _table = DnsRows.Build(tabState.Value.DomainName, listed.Value.Zone.Records, c.Query("after"), _query, changes, tabState.Value.Jobs, tabState.Value.Staged, clock.GetUtcNow());
    }

    /// <summary>A record that can be changed leads to its own page (the edit page); on a phone the quiet icons of the row are hidden, so this is how a person gets there. A row that cannot be changed has no address.</summary>
    private void EditLink(ref Html h, DnsRow r)
    {
        if (!_canWrite || r.Staged is not null || r.Kind != DnsRow.Rec || !r.Editable || r.RecordId is not { } rid) return;
        h.Set(Attr.Href, $"/domains/{_domain}/dns/records/{Uri.EscapeDataString(rid)}/edit");
    }

    private void Name(ref Html h, DnsRow r)
    {
        h.Open(Tag.Span); h.Class("dns-namecell"u8); if (r.Kind == DnsRow.Gone || r.Staged?.Kind == "delete") h.Class("dns-del"u8);
        h.Open(Tag.Span); h.Class("mono"u8); h.Text(r.Full); h.Close(Tag.Span);
        Flag(ref h, r);
        h.Close(Tag.Span);
    }

    private static void Flag(ref Html h, DnsRow r)
    {
        if (r.Staged is { } s) { h.Open(Tag.Span); h.Class("badge"u8); h.Class("accent"u8); h.T("dp.pend." + (r.Kind == DnsRow.New ? "create" : s.Kind)); h.Close(Tag.Span); return; }
        if (r.Kind == DnsRow.Gone && r.At is { } at) { h.Open(Tag.Span); h.Class("muted"u8); h.T("dn.gone"); h.Text(" "); h.Ago(at); h.Close(Tag.Span); return; }
        if (r.Flag is { } flag) { h.Open(Tag.Span); h.Class("badge"u8); h.Class("warn"u8); h.T(flag == DnsRow.Elsewhere ? "dn.flag.elsewhere" : "dn.flag.unconfirmed"); h.Close(Tag.Span); }
    }

    private static void Owner(ref Html h, DnsRow r)
    {
        h.Open(Tag.Span); h.Class("dns-owns"u8);
        if (r.Kind == DnsRow.Rec && !r.Editable && !r.OwnedByJob) { Icon.Write(ref h, Ic.Eye); h.Text(" "); h.T("dp.readonly"); }
        else if (r.OwnedByJob) { Icon.Write(ref h, Ic.Refresh); h.Text(" "); h.T("dn.owner.ddns"); }
        else if (r.CarriesRoute) { Icon.Write(ref h, "bolt"); h.Text(" "); h.T("dn.owner.route"); }
        h.Close(Tag.Span);
    }

    private void Actions(ref Html h, DnsRow r)
    {
        if (!_canWrite || r.Staged is not null) return;
        string Base() => $"/domains/{_domain}/dns";
        if (r.Kind == DnsRow.Gone) { Link(ref h, Base() + "/undo/" + r.GoneChange, "dn.undo", Ic.Refresh, true); return; }
        if (r.Flag == DnsRow.Elsewhere && r.FlagJob is { } job) { Link(ref h, "/ddns/" + job, "dn.clear", Ic.Check, true); return; }
        if (r.Flag == DnsRow.Unconfirmed && r.FlagChange is { } change) { Link(ref h, Base() + "/clear/" + change, "dn.clear", Ic.Check, true); return; }
        if (r.Kind != DnsRow.Rec || !r.Editable || r.RecordId is not { } rid) return;
        Link(ref h, Base() + "/records/" + Uri.EscapeDataString(rid) + "/edit", "rt.edit", Ic.Edit, false);
        // a record without a route is put on the list of changes at once ("Rückgängig" in the message); one a route answers on keeps its page with the warning and the tick
        if (r.CarriesRoute) Link(ref h, Base() + "/records/" + Uri.EscapeDataString(rid) + "/delete", "common.delete", Ic.Trash, false, danger: true);
        else new Form(Base() + "/records/" + Uri.EscapeDataString(rid) + "/delete", new Button("common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true }) { Layout = "" }.Write(ref h);
    }

    private static void Link(ref Html h, string href, string labelKey, string icon, bool main, bool danger = false)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8);
        if (!main) { h.Class("quiet"u8); h.Class("icon-only"u8); }
        if (danger) h.Class("danger-ink"u8);
        h.Set(Attr.Href, href);
        if (!main) { h.AttrT(Attr.AriaLabel, labelKey); h.AttrT(Attr.Title, labelKey); }
        Icon.Write(ref h, icon);
        if (main) h.T(labelKey);
        h.Close(Tag.A);
    }

    private sealed class Notes(Error error, Guid domain) : IComponent
    {
        public void Write(ref Html h)
        {
            new RefusedNotice(error).Write(ref h);
            h.Open(Tag.Div); h.Class("cluster"u8);
            new LinkButton($"/domains/{domain}?refresh=1", "dn.retry", ButtonKind.Tonal) { IconName = Ic.Refresh }.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    private sealed class Table2(DnsRecordsPart part) : IComponent
    {
        public void Write(ref Html h)
        {
            var rows = part._table.Rows;
            h.Use("p/DnsTabPage.css");
            h.Open(Tag.Div); h.Class("dns-head"u8);
            h.Open(Tag.Strong); h.T("dp.records", "n", part._table.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Strong);
            h.Open(Tag.Span); h.Class("muted"u8); h.T("dn.read_at"); h.Text(" "); h.Ago(part._at); h.Close(Tag.Span);
            h.Close(Tag.Div);
            new Table<DnsRow>(rows, [
                new("dn.col.name", part.Name) { Link = part.EditLink },
                new("dn.col.type", static (ref Html w, DnsRow r) => { w.Open(Tag.Span); if (r.Kind == DnsRow.Gone || r.Staged?.Kind == "delete") w.Class("dns-del"u8); w.Text(r.Type); w.Close(Tag.Span); }),
                new("dn.col.value", static (ref Html w, DnsRow r) => { w.Open(Tag.Span); w.Class("mono"u8); if (r.Kind == DnsRow.Gone || r.Staged?.Kind == "delete") w.Class("dns-del"u8); w.Text(r.Value); w.Close(Tag.Span); }),
                new("dn.col.owner", static (ref Html w, DnsRow r) => Owner(ref w, r)) { From = ColumnFrom.M },
            ], "dn.empty")
            { LabelKey = "dm.part.dns", Empty = new EmptyState(Ic.List, "dn.empty"), Actions = part._canWrite ? part.Actions : null }.Write(ref h);
            new Pager(part._table.Next is { } next ? $"/domains/{part._domain}?after={next}" + (part._query.Length > 0 ? "&q=" + Uri.EscapeDataString(part._query) : "") : null).Write(ref h);
        }
    }

    public override IComponent Define() => _error is { } error ? new Notes(error, _domain) : new Table2(this);
}
