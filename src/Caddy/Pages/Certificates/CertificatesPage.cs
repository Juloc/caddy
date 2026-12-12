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
public sealed class CertificatesPage(ReadAllCertificates read, CheckCertificates check) : Page
{
    private CertificateOverview _data = new([], false);
    private bool _canCheck;

    private static Column<CertificateLine>[] Columns(bool attempts)
    {
        var columns = new List<Column<CertificateLine>>
        {
            new("cert.col.name", static (ref Html h, CertificateLine l) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(l.Cert.Subject); h.Close(Tag.Span); }),
            new("cert.col.days", static (ref Html h, CertificateLine l) => CertBadge.Write(ref h, l.Cert, false)) { Width = ColumnWidth.Medium },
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
        if (r.Error is { } error) { h.Open(Tag.Span); h.Class("cert-error"u8); h.Text(error); h.Close(Tag.Span); }
    }

    private static void Attempt(ref Html h, CertificateAttempt? a)
    {
        if (a is null) { h.Text("–"); return; }
        h.Ago(a.At);
        if (a.Detail is { } d) { h.Open(Tag.Span); h.Class("cert-error"u8); h.Text(d); h.Close(Tag.Span); }
    }

    public override async ValueTask Load(PageContext c)
    {
        _canCheck = c.Allows("proxy.apply");
        var result = await c.Run(read, new PageIn(25, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") != "check") return PageResult.Redirect("/certificates");
        var checkedNow = await c.Run(check, default);
        return checkedNow.Ok ? PageResult.Redirect("/certificates", "cert.checked") : PageResult.From(checkedNow.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.domains").Sub("dm.sub");
        if (_canCheck) page.Action(new PostButton("/certificates", "cert.check") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Refresh, Name = "do", Value = "check" });
        page.Add(new Tabs("dm.tabs", new NavLink("/domains", "nav.domains"), new NavLink("/certificates", "cert.title", true)));
        page.Add(RoutesPendingPart.Bar());   // the same head as the tab Domains, so the page does not jump between the tabs
        page.Add(new Table<CertificateLine>(_data.Lines, Columns(_data.AnyAttempt), "cert.none") { LabelKey = "cert.title", Empty = new EmptyState(Ic.Lock, "cert.none.title", "cert.none"), Foot = new Pager(_data.Next is { } next ? "/certificates?after=" + next : null) });
    }
}
