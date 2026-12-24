using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The records of a domain, as the provider holds them: a part of the domain page, written with it. Loading the page never asks the provider (reading is a login there): it shows the last list that was read, with its time, or, when
/// there is none, one quiet line. "Read again" (<c>refresh=1</c>) asks the provider. Fifty rows to a page by cursor, a search by text, the changes that wait laid over the rows (new, will change, will be deleted), the deleted ones of
/// the last 24 hours with "Undo", the ones whose result was not confirmed or whose DDNS value changed elsewhere flagged with "Resolve". Two service calls: the records and the rest (one trip to our database). A failure of the provider
/// is a notice in the place of the table, not an error page.
/// </summary>
// Budget (PERF-04): the Execute services of the stores open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request: the live records go through the provider and the store of the domain.
// Ms: a part written into a page is cut off after ten times its Ms (else 2 s); "Read again" waits for the provider's login and list, so it gets 20 s. Without it nothing here waits for anybody.
[Budget(Trips = 10, Ms = 2000)]
[Part("/domains/{id:guid}/dns/records", "dns.read")]
public sealed class DnsRecordsPart(ReadDnsListed list, ReadDnsHeld held, ReadDnsTabState state, TimeProvider clock) : Part
{
    private Guid _domain;
    private bool _canWrite;
    private string _query = "";
    private DnsRows.Table _table = new([], null, 0);
    private DateTimeOffset _at;
    private Error? _error;
    private bool _unread;

    public override string? TitleKey => "dm.part.dns";

    public override async ValueTask Load(PageContext c)
    {
        _domain = c.RouteGuid("id") ?? Guid.Empty;
        _canWrite = c.Allows("dns.write");
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        var tabState = await c.Run(state, new ById(_domain));
        if (!tabState.Ok) { c.Fail(tabState.Error!); return; }
        DnsListed? listed;
        if (c.QueryFlag("refresh") == true)
        {
            var read = await c.Run(list, new DnsListIn(_domain, true));
            if (!read.Ok) { _error = read.Error; return; }          // the provider said no: the notice stands in the place of the table
            listed = read.Value;
        }
        else
        {
            var kept = await c.Run(held, new ById(_domain));
            if (!kept.Ok) { c.Fail(kept.Error!); return; }
            listed = kept.Value.List;
        }
        if (listed is null) { _unread = true; return; }
        _at = listed.At;
        var changes = tabState.Value.Changes;
        _table = DnsRows.Build(tabState.Value.DomainName, listed.Zone.Records, c.Query("after"), _query, changes, tabState.Value.Jobs, tabState.Value.Staged, clock.GetUtcNow());
    }

    /// <summary>A record that can be changed leads to its own page (the edit page); on a phone the quiet icons of the row are hidden, so this is how a person gets there. A row that cannot be changed has no address.</summary>
    private void EditLink(ref Html h, DnsRow r)
    {
        if (!_canWrite || r.Staged is not null || r.Kind != DnsRow.Rec || !r.Editable || r.RecordId is not { } rid) return;
        h.Set(Attr.Href, $"/domains/{_domain}/dns/records/{Uri.EscapeDataString(rid)}/edit");
    }

    private void Name(ref Html h, DnsRow r)
    {
        new MonoText(r.Full).Write(ref h);
        h.Text(" ");
        Flag(ref h, r);
    }

    private static void Flag(ref Html h, DnsRow r)
    {
        if (r.Staged is { } s) { Badge.Write(ref h, "dp.pend." + (r.Kind == DnsRow.New ? "create" : s.Kind), "accent"); return; }
        if (r.Kind == DnsRow.Gone && r.At is { } at) { h.T("dn.gone"); h.Text(" "); h.Ago(at); return; }
        if (r.Flag is { } flag) Badge.Write(ref h, flag == DnsRow.Elsewhere ? "dn.flag.elsewhere" : "dn.flag.unconfirmed", "warn");
    }

    private static void Owner(ref Html h, DnsRow r)
    {
        string? icon = null, key = null;
        if (r.Kind == DnsRow.Rec && !r.Editable && !r.OwnedByJob) { icon = Ic.Eye; key = "dp.readonly"; }
        else if (r.OwnedByJob) { icon = Ic.Refresh; key = "dn.owner.ddns"; }
        else if (r.CarriesRoute) { icon = "bolt"; key = "dn.owner.route"; }
        if (icon is null) return;
        Badge.Write(ref h, key!, "", icon);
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
        new LinkButton(href, labelKey, main ? ButtonKind.Tonal : danger ? ButtonKind.QuietDanger : ButtonKind.Quiet) { IconName = icon, IconOnly = !main, Mini = true }.Write(ref h);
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

    /// <summary>No list was read yet: one quiet line and the way to read it.</summary>
    private sealed class Unread(Guid domain) : IComponent
    {
        public void Write(ref Html h)
        {
            new QuietLine(Ic.Clock, new T("dn.not_read")).Write(ref h);
            h.Open(Tag.Div); h.Class("cluster"u8);
            new LinkButton($"/domains/{domain}?refresh=1", "dn.refresh", ButtonKind.Tonal) { IconName = Ic.Refresh }.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    private sealed class Table2(DnsRecordsPart part) : IComponent
    {
        public void Write(ref Html h)
        {
            var rows = part._table.Rows;
            h.Open(Tag.Div); h.Class("cluster"u8);
            h.Open(Tag.Strong); h.T("dp.records", "n", part._table.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Strong);
            h.Open(Tag.Span); h.T("dn.read_at"); h.Text(" "); h.Ago(part._at); h.Close(Tag.Span);
            h.Close(Tag.Div);
            new Table<DnsRow>(rows, [
                new("dn.col.name", part.Name) { Link = part.EditLink },
                new("dn.col.type", static (ref Html w, DnsRow r) => w.Text(r.Type)),
                new("dn.col.value", static (ref Html w, DnsRow r) => new MonoText(r.Value).Write(ref w)),
                new("dn.col.owner", static (ref Html w, DnsRow r) => Owner(ref w, r)) { From = ColumnFrom.M },
            ], "dn.empty")
            { LabelKey = "dm.part.dns", Empty = part._query.Length > 0 ? new EmptyState(Ic.Search, "routes.none.title", "dn.none.text", $"/domains/{part._domain}#dns", "list.reset", Ic.X) : new EmptyState(Ic.List, "dn.empty"), Actions = part._canWrite ? part.Actions : null }.Write(ref h);
            new Pager(part._table.Next is { } next ? $"/domains/{part._domain}?after={next}" + (part._query.Length > 0 ? "&q=" + Uri.EscapeDataString(part._query) : "") : null).Write(ref h);
        }
    }

    public override IComponent Define() => _error is { } error ? new Notes(error, _domain) : _unread ? new Unread(_domain) : new Table2(this);
}
