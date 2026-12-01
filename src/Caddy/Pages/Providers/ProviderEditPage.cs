using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Edit provider" as a dialog page: name, customer number, and new keys when they are given. Without keys it is a plain change (UpdateProvider); with keys it is the step that reaches the DNS of the domains and asks the person to confirm who they are
/// first (ReplaceProviderKeys, AUTH-15). Delete is the question before it, bottom left.
/// </summary>
[Page("/providers/{id:guid}/edit", "dns.write", KeepOnStepUp = ["label", "customerNumber"])]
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
        string label = form.Get("label"), customer = form.Get("customerNumber"), endpoint = form.Get("endpoint"), key = form.Get("apiKey"), password = form.Get("apiPassword");
        var result = key.Length == 0 && password.Length == 0
            ? await c.Run(update, new ProviderChange(id, label, customer, endpoint))
            : await c.Run(replace, new ProviderKeysChange(id, label, customer, endpoint, key, password));
        return result.Ok ? PageResult.Redirect("/providers", "hint.saved") : ProviderForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var p = _row.Provider;
        page.Title("provider.edit").AddDialog(ProviderForm.Dialog("provider.edit", $"/providers/{p.Id}/edit", "/providers", Form, "common.save", p.Label, p.CustomerNumber, p.Endpoint, true,
            [.. _row.Domains.Select(d => d.Name)], $"/providers/{p.Id}/delete"));
    }
}
