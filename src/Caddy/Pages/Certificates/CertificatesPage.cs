using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// All certificates of all domains on one page (a tab beside the domains): the name, the days left as a pill, until when it is valid, who issued it, its domain, when the proxy was last asked and what went wrong, and "Check now" (the same service as the tab of a domain).
/// A column "Letzter Versuch" (the proxy's last attempt to get one) is there as soon as <see cref="ICertificateEvents"/> knows anything; the default knows nothing. On a phone the table is a list of rows of two lines.
/// </summary>
// Budget (PERF-04): the stores of the certificates and the routes open their own connections (docs/migration-1.0.md, Stopgaps), and base 1.0.2 counts every connection of a request.
[Budget(Trips = 12)]
[Page("/certificates", "proxy.read", MaxBody = 4096)]
public sealed class CertificatesPage(ReadAllCertificates read, CheckCertificates check, CountPending count) : Page
{
    private CertificateOverview _data = new([], false);
    private bool _canCheck;
    private int _pending;
    private string[] _domains = [];
    private string _q = "", _sort = "expiry";
    private bool _down;

    private static readonly Column<CertificateLine>[] Columns =
    [
        new("cert.col.name", static (ref Html h, CertificateLine l) => Name(ref h, l)) { Wrap = true, KeepWide = true, SortKey = "name" },
        new("cert.col.days", static (ref Html h, CertificateLine l) => CertBadge.Write(ref h, l.Cert)) { State = true, SortKey = "expiry" },
        new("cert.col.until", static (ref Html h, CertificateLine l) => { if (l.Cert.NotAfter is { } until) h.On(until); else h.Text("–"); }) { Width = ColumnWidth.Narrow },
        new("cert.col.issuer", static (ref Html h, CertificateLine l) => h.Text(Issuer(l.Cert.Issuer))) { PhoneHide = true, From = ColumnFrom.L, Wrap = true },
        new("cert.col.checked", static (ref Html h, CertificateLine l) => { if (l.Cert.CheckedAt is { } at) h.Ago(at); else h.T("cert.not_checked"); }) { PhoneHide = true, SortKey = "checked", Width = ColumnWidth.Medium },
    ];

    /// <summary>The name and, under it, why there is no good certificate: what the authority said at the last attempt, else in plain words what the last look at the proxy found.</summary>
    private static void Name(ref Html h, CertificateLine l)
    {
        h.Open(Tag.Strong); new AddressText(l.Cert.Subject).Write(ref h); h.Close(Tag.Strong);
        if (l.Attempt?.Detail is null && l.Cert.Error is null) return;
        h.Open(Tag.Div);
        new Muted(l.Attempt?.Detail is { } said ? new Text(said) : new T(NoAnswer(l.Cert.Error!) ? "cert.why.no_answer" : "cert.why.none")) { Inline = true }.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>Whether a failed look means that the proxy did not answer at all (the rest: it answered and had no certificate for the name).</summary>
    private static bool NoAnswer(string error) => error.Contains("refused", StringComparison.OrdinalIgnoreCase) || error.Contains("cancel", StringComparison.OrdinalIgnoreCase) || error.Contains("timed out", StringComparison.OrdinalIgnoreCase) || error.Contains("unreachable", StringComparison.OrdinalIgnoreCase) || error.Contains("known", StringComparison.OrdinalIgnoreCase);

    /// <summary>The common name of the issuer ("CN=Let's Encrypt R11, O=..." gives the first CN), or the whole text; a dash when none.</summary>
    internal static string Issuer(string? issuer)
    {
        if (string.IsNullOrWhiteSpace(issuer)) return "–";
        foreach (var part in issuer.Split(',', StringSplitOptions.TrimEntries)) if (part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) return part[3..];
        return issuer;
    }

    public override async ValueTask Load(PageContext c)
    {
        _canCheck = c.Allows("proxy.apply");
        _pending = await PendingAction.Count(c, count);
        (_sort, _down) = TableSort.Parse(c.Query("sort"), c.Query("dir"), ["expiry", "name", "checked"], "expiry", false);
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length > 100) _q = _q[..100];
        var asked = c.QueryAll("domain");
        var result = await c.Run(read, new CertificatesIn(c.Query("after"), string.Join(',', asked), _q, _sort, _down));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _domains = [.. (_data.Domains ?? []).Where(n => asked.Contains(n, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>The address of the list with its search and its domains, without the order; <paramref name="order"/> adds it.</summary>
    private string Address(bool order, string? after = null)
    {
        var parts = new List<string>();
        if (_q.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_q));
        foreach (var d in _domains) parts.Add("domain=" + Uri.EscapeDataString(d));
        if (order && (_sort != "expiry" || _down)) { parts.Add("sort=" + _sort); parts.Add("dir=" + (_down ? "desc" : "asc")); }
        if (after is not null) parts.Add("after=" + after);
        return parts.Count == 0 ? "/certificates" : "/certificates?" + string.Join('&', parts);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = "/certificates" + c.Request.QueryString.Value;
        if (form.Get("do") != "check") return PageResult.Redirect(here);
        var checkedNow = await c.Run(check, default);
        return checkedNow.Ok ? PageResult.Redirect(here, "cert.checked") : PageResult.From(checkedNow.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains").HeadInBarOnly();
        // the one action of the page: a button with its words in the page's bar, sent by the form at the end
        if (PendingAction.Bar(_canCheck ? new Button("cert.check", ButtonKind.Primary) { FormId = "check-form", IconName = Ic.Refresh } : null, _pending) is { } bar) page.Add(bar);
        page.Add(new Tabs("dm.tabs", new NavLink("/domains", "nav.domains"), new NavLink("/certificates", "cert.title", true)));
        FilterItem[] filters = _data.Domains is { Count: > 1 } names ? [FilterItem.Multi("domain", "cert.filter.label", [.. names.Select(n => new Choice(n, "stats.host", null, n))], _domains)] : [];
        page.Add(new Table<CertificateLine>(_data.Lines, Columns, "cert.none")
        {
            LabelKey = "cert.title",
            Explorer = true,
            Key = "certificates",
            Head = new FilterBar("cert.search", "/certificates", filters) { SearchValue = _q, SearchPlaceholderKey = "cert.search", Keep = _sort != "expiry" || _down ? [("sort", _sort), ("dir", _down ? "desc" : "asc")] : [] },
            Sort = new TableSort(_sort, _down, Address(false)),
            Empty = new EmptyState(Ic.Lock, "cert.none.title", "cert.none"),
            Foot = new Pager(_data.Next is { } next ? Address(true, next.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null),
        });
        if (_canCheck) page.Add(new Form(Address(true), new HiddenField("do", "check")) { Id = "check-form", Layout = "" });     // last on the page: it holds no visible field
    }
}
