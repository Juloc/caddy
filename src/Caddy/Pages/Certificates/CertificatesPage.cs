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
public sealed class CertificatesPage(ReadAllCertificates read, CheckCertificates check, CountPending pending) : Page
{
    private CertificateOverview _data = new([], false);
    private bool _canCheck;
    private int _waiting;
    private string? _domain;

    private static Column<CertificateLine>[] Columns(bool attempts)
    {
        var columns = new List<Column<CertificateLine>>
        {
            new("cert.col.name", static (ref Html h, CertificateLine l) => new MonoText(l.Cert.Subject).Write(ref h)),
            new("cert.col.days", static (ref Html h, CertificateLine l) => CertBadge.Write(ref h, l.Cert)) { Width = ColumnWidth.Medium },
            new("cert.col.until", static (ref Html h, CertificateLine l) => { if (l.Cert.NotAfter is { } until) h.On(until); else h.Text("–"); }) { Width = ColumnWidth.Medium },
            new("cert.col.issuer", static (ref Html h, CertificateLine l) => h.Text(Issuer(l.Cert.Issuer))) { PhoneHide = true, From = ColumnFrom.Xl },
            new("cert.col.domain", static (ref Html h, CertificateLine l) => h.Text(l.Domain.Length == 0 ? "–" : l.Domain)) { PhoneHide = true, From = ColumnFrom.L },
            new("cert.col.checked", static (ref Html h, CertificateLine l) => Checked(ref h, l.Cert)) { PhoneHide = true },
        };
        if (attempts) columns.Add(new("cert.col.attempt", static (ref Html h, CertificateLine l) => Attempt(ref h, l.Attempt)) { PhoneHide = true });
        return [.. columns];
    }

    /// <summary>The common name of the issuer ("CN=Let's Encrypt R11, O=..." gives the first CN), or the whole text; a dash when none.</summary>
    internal static string Issuer(string? issuer)
    {
        if (string.IsNullOrWhiteSpace(issuer)) return "–";
        foreach (var part in issuer.Split(',', StringSplitOptions.TrimEntries)) if (part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) return part[3..];
        return issuer;
    }

    private static void Checked(ref Html h, CertificateRow r)
    {
        if (r.CheckedAt is { } at) h.Ago(at); else h.T("cert.not_checked");
        if (r.Error is { } error) new LateText(null, error).Write(ref h);
    }

    private static void Attempt(ref Html h, CertificateAttempt? a)
    {
        if (a is null) { h.Text("–"); return; }
        h.Ago(a.At);
        if (a.Detail is { } d) new LateText(null, d).Write(ref h);
    }

    public override async ValueTask Load(PageContext c)
    {
        _canCheck = c.Allows("proxy.apply");
        var result = await c.Run(read, new CertificatesIn(c.Query("after"), c.Query("domain")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
        _waiting = await PendingKey.Count(c, pending);
        var asked = c.Query("domain");
        _domain = _data.Domains?.FirstOrDefault(n => n.Equals(asked, StringComparison.OrdinalIgnoreCase));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var here = c.Query("domain") is { Length: > 0 } d ? "/certificates?domain=" + Uri.EscapeDataString(d) : "/certificates";
        if (form.Get("do") != "check") return PageResult.Redirect(here);
        var checkedNow = await c.Run(check, default);
        return checkedNow.Ok ? PageResult.Redirect(here, "cert.checked") : PageResult.From(checkedNow.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains");
        page.CompactHead();
        page.HeadTabs(new Capsule("dm.tabs", new NavLink("/domains", "nav.domains"), new NavLink("/certificates", "cert.title", true)));     // the same head as Domains, so nothing jumps between the two
        // the actions of the page in its bar: "Check now" is sent by the form at the end
        List<IComponent> keys = [];
        if (_canCheck) keys.Add(new Button("cert.check", ButtonKind.Primary) { FormId = "check-form", IconName = Ic.Refresh });
        if (_waiting > 0) keys.Add(PendingKey.Key(_waiting));
        if (keys.Count > 0) page.Add(new ActionBar(null, null, [.. keys]));
        if (_waiting > 0) page.Add(PendingKey.Floating(_waiting));
        if (_data.Domains is { Count: > 1 }) page.Add(new DomainFilter(_data.Domains, _domain));
        var keep = _domain is null ? "" : "&domain=" + Uri.EscapeDataString(_domain);
        page.Add(new Table<CertificateLine>(_data.Lines, Columns(_data.AnyAttempt), "cert.none") { LabelKey = "cert.title", Empty = _domain is null ? new EmptyState(Ic.Lock, "cert.none.title", "cert.none") : new EmptyState(Ic.Lock, "cert.none.title", "cert.none", "/certificates", "list.reset", Ic.X), Foot = new Pager(_data.Next is { } next ? "/certificates?after=" + next + keep : null) });
        if (_canCheck) page.Add(new Form(_domain is null ? "/certificates" : "/certificates?domain=" + Uri.EscapeDataString(_domain), new HiddenField("do", "check")) { Id = "check-form", Layout = "" });     // last on the page: it holds no field, so it takes no room above the list
    }
}

/// <summary>"Which domain": a list with a search, sent as a form that only asks (method get), so the choice lands in the address and works without script; the same way as the host of the statistics.</summary>
internal sealed class DomainFilter(IReadOnlyList<string> names, string? chosen) : IComponent
{
    public void Write(ref Html h)
    {
        var choices = new List<Choice>(names.Count + 1) { new("", "cert.filter.all") };
        foreach (var name in names) choices.Add(new Choice(name, "stats.host", null, name));
        h.Open(Tag.Form); h.Class("cluster"u8); h.Set(Attr.Method, "get"); h.Set(Attr.Action, "/certificates");
        new El(Tag.Div, new FormSelect("domain", "cert.filter.label", FormState.Empty, [.. choices], chosen ?? "") { Search = true }).Class("grow").Write(ref h);
        new Button("cert.filter.show", ButtonKind.Tonal).Write(ref h);
        h.Close(Tag.Form);
    }
}
