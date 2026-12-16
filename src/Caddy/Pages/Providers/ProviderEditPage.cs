using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Edit provider" as a page of its own (the page frame with a way back, a card with the form; Escape and "Back" leave it): name, customer number, and new keys when they are given. Without keys it is a plain change (UpdateProvider); with keys it is the step that reaches the DNS of the domains and asks the person to confirm who they are
/// first (ReplaceProviderKeys, AUTH-15): the button "Save" of the form is that confirmation (Form.Confirms, decision 465), so there is one press and no confirm page. Delete is the question before it, bottom left.
/// </summary>
[Page("/providers/{id:guid}/edit", "dns.write")]
public sealed class ProviderEditPage(ReadProvider read, UpdateProvider update, ReplaceProviderKeys replace) : Page
{
    private ProviderRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        string label = form.Get("label"), customer = form.Get("customerNumber"), endpoint = form.Get("endpoint"), key = form.Get("apiKey"), password = form.Get("apiPassword"), kind = form.Get("kind");
        var result = key.Length == 0 && password.Length == 0
            ? await c.Run(update, new ProviderChange(id, label, customer, endpoint, kind))
            : await c.Run(replace, new ProviderKeysChange(id, label, customer, endpoint, key, password, kind));
        return result.Ok ? PageResult.Redirect("/providers", "hint.saved") : ProviderForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var p = _row.Provider;
        page.Title("provider.edit").Back("/providers").Layout("narrow stack");
        page.Add(new PageScript());
        List<IComponent> body = ProviderForm.Fields(Form, p.Kind, p.Label, p.CustomerNumber, p.Endpoint, true, [.. _row.Domains.Select(d => d.Name)]);
        body.Add(new El(Tag.Div,
            new LinkButton($"/providers/{p.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash },
            new LinkButton("/providers", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X },
            new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster"));
        page.Add(new Card(null, new Form($"/providers/{p.Id}/edit", [.. body]) { Confirms = ProxyInput.StepUpPurpose }));   // the press of "Save" confirms new keys (decision 465); without keys no step asks for it
    }

    /// <summary>Links the page's script: Escape leaves the page the way "Back" does (ProviderEditPage.js). Without script the back button and "Cancel" do it.</summary>
    private sealed class PageScript : IComponent
    {
        public void Write(ref Html h) => h.Use("p/ProviderEditPage.js");
    }
}
