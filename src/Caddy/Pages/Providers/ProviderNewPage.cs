using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New provider" as a dialog page (DIALOG-01). The keys reach the DNS of the domains, so the step needs the person's confirmation (AUTH-15): the button "Save" of the form is that confirmation (Form.Confirms, decision 465), one press, no confirm page; a post without the press is still refused by the service and leads to the confirm page (KeepOnStepUp keeps the plain fields). A wrong input shows the form again with every
/// wrong field named (FORM-02).
/// </summary>
[Page("/providers/new", "dns.write", KeepOnStepUp = ["label", "customerNumber"])]
public sealed class ProviderNewPage(CreateProvider create) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(create, new NewProvider(form.Get("label"), form.Get("customerNumber"), form.Get("endpoint"), form.Get("apiKey"), form.Get("apiPassword")));
        return result.Ok ? PageResult.Redirect("/providers", "hint.saved") : ProviderForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("provider.new").AddDialog(ProviderForm.Dialog("provider.new", "/providers/new", "/providers", Form, "common.save", "", "", "", false, [], null));
}
