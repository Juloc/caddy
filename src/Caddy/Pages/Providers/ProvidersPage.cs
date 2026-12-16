using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The DNS providers (the accounts Caddy reads and writes DNS with): a table whose rows fold open to the account and the last calls to the provider, the state of the last read and of the last write of each account, and "Test" and "Edit" per row.
/// One service call (ReadProviderList: the providers, their calls, states and domains in one trip). The row detail is already in the page, so it needs no script (PAGE-01).
/// </summary>
[Page("/providers", "dns.read")]
public sealed class ProvidersPage(ReadProviderList read) : Page
{
    /// <summary>A row carries its detail (the account and five calls: about 3 kB), so a page of twenty stays well under the 100 kB of the page budget; a hundred accounts are five pages.</summary>
    private const int RowsPerPage = 20;

    private Page<ProviderRow> _list = new([], null);
    private bool _canWrite;

    private static readonly Column<ProviderRow>[] Columns =
    [
        new("pv.col.account", static (ref Html h, ProviderRow r) => Account(ref h, r)) { Link = static (ref Html h, ProviderRow r) => h.SetUrl(Attr.Href, "/providers/", r.Provider.Id, "/edit") },
        new("pv.col.domains", static (ref Html h, ProviderRow r) => Domains(ref h, r)) { From = ColumnFrom.L, PhoneHide = true },
        new("pv.col.read", static (ref Html h, ProviderRow r) => State(ref h, "pv.read", r.LastRead)) { From = ColumnFrom.M, OwnLine = true },
        new("pv.col.write", static (ref Html h, ProviderRow r) => State(ref h, "pv.write", r.LastWrite)) { From = ColumnFrom.M, OwnLine = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("dns.write");
        var result = await c.Run(read, new PageIn(RowsPerPage, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value.Providers;
    }

    internal static void Account(ref Html h, ProviderRow r)
    {
        h.Open(Tag.Strong); h.Text(r.Provider.Label); h.Close(Tag.Strong);
        h.Open(Tag.Span); h.Class("muted"u8); h.Class("pv-line"u8);
        h.Text(ProviderForm.KindName(r.Provider.Kind));
        if (r.Provider.Kind == DnsKinds.Netcup) { h.Text(" · "); h.T("provider.customer", "number", r.Provider.CustomerNumber); }
        h.Close(Tag.Span);
    }

    private static void Domains(ref Html h, ProviderRow r)
    {
        if (r.Domains.Count == 0) { h.Open(Tag.Span); h.Class("muted"u8); h.T("pv.no_domains"); h.Close(Tag.Span); return; }
        for (var i = 0; i < r.Domains.Count; i++) { if (i > 0) h.Text(", "); h.Text(r.Domains[i].Name); }
    }

    /// <summary>
    /// The state of one kind of call: never tried, fine and when, or what failed and when. On a phone the state stands in the second line of the row, where it needs its name (read or write); on a wide screen the column head says it.
    /// </summary>
    internal static void State(ref Html h, string nameKey, ProviderCallView? call)
    {
        h.Open(Tag.Span); h.Class("pv-state"u8);
        h.Open(Tag.Span); h.Class("pv-k"u8); h.T(nameKey); h.Close(Tag.Span);
        if (call is null) Badge.Write(ref h, "pv.never", "");
        else
        {
            h.Open(Tag.Span); h.Class("badge"u8); h.Class(call.Ok ? "ok"u8 : "danger"u8);
            if (!call.Ok) { Why(ref h, call); h.Text(" · "); }
            h.Ago(call.At);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }

    private static void Why(ref Html h, ProviderCallView call)
    {
        if (call.What == "login.failed") { h.T("pv.login_refused"); return; }
        if (call.ErrorCode is { } code && h.TryT("err." + code)) return;
        h.T("pv.failed");
    }

    private static void Detail(ref Html h, ProviderRow r)
    {
        h.Open(Tag.Div); h.Class("pv-detail"u8);
        h.Open(Tag.Div); h.Class("pv-card"u8);
        h.Open(Tag.Strong); h.T("pv.account"); h.Close(Tag.Strong);
        h.Open(Tag.Dl); h.Class("facts"u8);
        Fact(ref h, "pv.provider", static (ref Html w, ProviderRow x) => w.Text(ProviderForm.KindName(x.Provider.Kind)), r);
        if (r.Provider.Kind == DnsKinds.Netcup) Fact(ref h, "provider.customer_number", static (ref Html w, ProviderRow x) => { w.Open(Tag.Code); w.Text(x.Provider.CustomerNumber); w.Close(Tag.Code); }, r);
        Fact(ref h, r.Provider.Kind == DnsKinds.Netcup ? "pv.key" : "provider.api_token", static (ref Html w, ProviderRow x) => w.T(x.Provider.HasSecret ? "pv.key_stored" : "provider.no_secret"), r);
        Fact(ref h, "pv.col.domains", static (ref Html w, ProviderRow x) => Domains(ref w, x), r);
        h.Close(Tag.Dl);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("pv-card"u8);
        h.Open(Tag.Strong); h.T("pv.calls"); h.Close(Tag.Strong);
        if (r.Calls.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("pv.no_calls"); h.Close(Tag.P); }
        else
        {
            h.Open(Tag.Ul); h.Class("pv-calls"u8);
            foreach (var call in r.Calls)
            {
                h.Open(Tag.Li);
                h.Open(Tag.Span); h.Class("pv-dot"u8); h.Class(call.Ok ? "ok"u8 : "bad"u8); h.Close(Tag.Span);
                h.Open(Tag.Span);
                if (!h.TryT("pv.call." + call.What)) h.Text(call.What);
                if (call.Domain is { } d) { h.Text(" · "); h.Text(d); }
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("muted"u8); h.Ago(call.At); h.Text(" · "); h.Text(call.DurationMs.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Text(" ms"); h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Fact(ref Html h, string labelKey, Cell<ProviderRow> value, ProviderRow r)
    {
        h.Open(Tag.Dt); h.T(labelKey); h.Close(Tag.Dt);
        h.Open(Tag.Dd); value(ref h, r); h.Close(Tag.Dd);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.providers").Sub("pv.sub");
        if (_canWrite) page.Action(new LinkButton("/providers/new", "pv.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        page.Add(new Table<ProviderRow>(_list.Items, Columns, "pv.empty.title")
        {
            LabelKey = "nav.providers",
            Detail = static (ref Html h, ProviderRow r) => Detail(ref h, r),
            Empty = new EmptyState(Ic.Key, "pv.empty.title", "pv.empty.text", _canWrite ? "/providers/new" : null, "pv.add"),
            Actions = _canWrite ? static (ref Html h, ProviderRow r) =>
            {
                RowAction.Link(ref h, "/providers/", r.Provider.Id, "/test", "pv.test", "play", RowKind.Main);
                RowAction.Link(ref h, "/providers/", r.Provider.Id, "/edit", "common.edit", Ic.Edit);
            } : null,
        });
        page.Add(new Pager(_list.Next is { } next ? "/providers?after=" + next : null));
    }
}
