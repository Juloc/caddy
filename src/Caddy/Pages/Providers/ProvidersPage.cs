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
        new Muted(new Markup((ref Html w) =>
        {
            w.Text(ProviderForm.KindName(r.Provider.Kind));
            if (r.Provider.Kind == DnsKinds.Netcup) { w.Text(" · "); w.T("provider.customer", "number", r.Provider.CustomerNumber); }
        })).Write(ref h);
    }

    private static void Domains(ref Html h, ProviderRow r)
    {
        if (r.Domains.Count == 0) { new Muted("pv.no_domains").Write(ref h); return; }
        for (var i = 0; i < r.Domains.Count; i++) { if (i > 0) h.Text(", "); h.Text(r.Domains[i].Name); }
    }

    /// <summary>The state of one kind of call: never tried, fine and when, or what failed and when. It names the kind (read or write) before the badge, so a phone row says which state it shows.</summary>
    internal static void State(ref Html h, string nameKey, ProviderCallView? call)
    {
        h.Open(Tag.Span); h.Class("line"u8);
        h.T(nameKey); h.Text(":");
        if (call is null) Badge.Write(ref h, "pv.never", "");
        else
        {
            Badge.Write(ref h, call.Ok ? "pv.test_ok" : WhyKey(ref h, call), call.Ok ? "ok" : "danger");
            h.Ago(call.At);
        }
        h.Close(Tag.Span);
    }

    private static string WhyKey(ref Html h, ProviderCallView call)
    {
        if (call.What == "login.failed") return "pv.login_refused";
        if (call.ErrorCode is { } code && h.Texts.Has("err." + code)) return "err." + code;
        return "pv.failed";
    }

    internal static void Detail(ref Html h, ProviderRow r)
    {
        var facts = new List<(string, IComponent)>
        {
            ("pv.provider", new Text(ProviderForm.KindName(r.Provider.Kind))),
        };
        if (r.Provider.Kind == DnsKinds.Netcup) facts.Add(("provider.customer_number", new El(Tag.Code, new Text(r.Provider.CustomerNumber))));
        facts.Add((r.Provider.Kind == DnsKinds.Netcup ? "pv.key" : "provider.api_token", new T(r.Provider.HasSecret ? "pv.key_stored" : "provider.no_secret")));
        facts.Add(("pv.col.domains", new Markup((ref Html w) => Domains(ref w, r))));
        IComponent calls;
        if (r.Calls.Count == 0) calls = new Muted("pv.no_calls");
        else
        {
            var rows = new List<IComponent>();
            foreach (var c in r.Calls)
            {
                var call = c;
                rows.Add(new ListRow(new Lead(call.Ok ? Ic.Check : Ic.X, call.Ok ? "c" : "d"), new Markup((ref Html w) =>
                {
                    if (!w.TryT("pv.call." + call.What)) w.Text(call.What);
                    if (call.Domain is { } d) { w.Text(" · "); w.Text(d); }
                }), null, new Muted(new Markup((ref Html w) => { w.Ago(call.At); w.Text(" · "); w.Text(call.DurationMs.ToString(System.Globalization.CultureInfo.InvariantCulture)); w.Text(" ms"); }))));
            }
            calls = new RowList(rows);
        }
        new El(Tag.Div, new Card("pv.account", new Facts([.. facts])), new Card("pv.calls", calls)).Class("stack").Write(ref h);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.providers").HeadInBarOnly();
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/providers/new", "pv.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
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
