using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New provider" as a dialog page (DIALOG-01). The keys reach the DNS of the domains, so the step needs the person's confirmation (AUTH-15): the button "Save" of the form is that confirmation (Form.Confirms, decision 465), one press, no confirm page; a post without the press is still refused by the service, and the same page asks "Really?" over the typed form (base AUTH-15). A wrong input shows the form again with every
/// wrong field named (FORM-02).
/// </summary>
[Page("/providers/new", "dns.write")]
public sealed class ProviderNewPage(CreateProvider create) : Page
{
    private string _kind = DnsKinds.Netcup;

    /// <summary>The kind comes from the address (the chips of the form are links, and the form posts to the same address, so a fault or the base's "Really?" shows the same fields again).</summary>
    public override ValueTask Load(PageContext c) { _kind = ProviderForm.KindOf(c.Query("kind")); return ValueTask.CompletedTask; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _kind = ProviderForm.KindOf(form.Get("kind"));      // the hidden field: what the person chose, whatever the address says
        var result = await c.Run(create, new NewProvider(form.Get("label"), form.Get("customerNumber"), form.Get("endpoint"), form.Get("apiKey"), form.Get("apiPassword"), _kind));
        return result.Ok ? PageResult.Redirect("/providers", "hint.saved") : ProviderForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("provider.new").AddDialog(ProviderForm.Dialog("provider.new", "/providers/new?kind=" + _kind, "/providers", Form, _kind, "common.save", "", "", "", false, [], null));
}
