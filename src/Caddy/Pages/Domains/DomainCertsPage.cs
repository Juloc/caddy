using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The certificates of a domain: every name the plan and the routes need a certificate of its own for, what the proxy served for it at the last check and until when, "Check now" (a TLS handshake to the proxy for every name, a post) and, for a wildcard
/// plan proved by DNS, the extra wildcards. One service call; the checks are stored, so opening the tab costs no handshake.
/// </summary>
[Page("/domains/{id:guid}/certs", "proxy.read", MaxBody = 8192)]
public sealed class DomainCertsPage(ReadDomainCerts read, ReadDomain readDomain, UpdateDomain update, CheckCertificates check) : Page
{
    private DomainCerts _data = null!;
    private bool _canWrite, _canCheck;

    private static readonly Column<CertificateRow>[] Columns =
    [
        new("dp.col.cert", static (ref Html h, CertificateRow r) => { h.Open(Tag.Span); h.Class("mono"u8); h.Text(r.Subject); h.Close(Tag.Span); }),
        new("dp.col.until", static (ref Html h, CertificateRow r) => Until(ref h, r)),
        new("dp.col.state", static (ref Html h, CertificateRow r) => CertBadge.Write(ref h, r, false)),
    ];

    private static void Until(ref Html h, CertificateRow r)
    {
        if (r.NotAfter is { } until) { h.T("cert.valid_until"); h.Text(" "); h.On(until); }
        else h.T("cert.not_checked");
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("proxy.write");
        _canCheck = c.Allows("proxy.apply");
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = $"/domains/{id}/certs";
        if (form.Get("do") == "check")
        {
            var checkedNow = await c.Run(check, default);
            return checkedNow.Ok ? PageResult.Redirect(here, "cert.checked") : PageResult.From(checkedNow.Error!);
        }
        var found = await c.Run(readDomain, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        var d = found.Value.Domain;
        var result = await c.Run(update, new DomainRequest(id, d.Name, d.CertPlan, d.CoverApex, d.Challenge, d.DnsProviderId, d.Enabled, DomainInput.SplitLabels(form.Get("extraWildcards"))));
        return result.Ok ? PageResult.Redirect(here, "domain.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var d = _data.Head.Domain;
        DomainFrame.Add(page, _data.Head, DomainFrame.Certs, _canWrite);
        page.Add(new Table<CertificateRow>(_data.Certs, Columns, "dm.cert.none") { LabelKey = "dm.part.certs", Empty = new EmptyState(Ic.Lock, "dp.certs.none.title", "dm.cert.none") });
        if (_canCheck) page.Action(new PostButton($"/domains/{d.Id}/certs", "cert.check") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Refresh, Name = "do", Value = "check" });
        page.Add(new Card("domain.extra", ExtraBody(d)));
    }

    /// <summary>The extra wildcards: one certificate name each (*.os.example.com); only a wildcard domain proved by DNS can have them.</summary>
    private IComponent[] ExtraBody(DomainData d)
    {
        if (d.CertPlan != "wildcard" || d.Challenge != "dns") return [new El(Tag.P, new T("dp.extra.na")).Class("muted")];
        if (!_canWrite) return [new El(Tag.P, new Text(string.Join(", ", d.Extra))).Class("muted")];
        return [new Form($"/domains/{d.Id}/certs", new FormControl("extraWildcards", "domain.extra.field", Form, maxLength: 400, start: string.Join(", ", d.Extra)).Placeholder("domain.extra.ph").Hint("domain.extra.hint_static").Hints("off").Raw(),
            new El(Tag.Div, new Button("common.save", ButtonKind.Tonal) { IconName = Ic.Check }).Class("cluster")) { Id = "extra-wildcards" }];
    }
}
