using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Edit domain" as a dialog page: the form, "Disable" or "Enable" (a button of the same form that changes nothing else) and "Delete" (its own question) bottom left. A change reaches the proxy with the next apply.
/// </summary>
[Page("/domains/{id:guid}/edit", "proxy.write")]
public sealed class DomainEditPage(ReadDomain read, ReadProviders providers, UpdateDomain update, SetDomainEnabled enable) : Page
{
    private DomainHead _head = null!;
    private IReadOnlyList<ProviderView> _providers = [];

    public override async ValueTask Load(PageContext c)
    {
        var found = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _head = found.Value;
        var list = await c.Run(providers, new PageIn(PageRequest.MaxLimit));
        if (!list.Ok) { c.Fail(list.Error!); return; }
        _providers = list.Value.Items;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        var held = found.Value.Domain;
        if (form.Get("do") == "toggle")
        {
            var toggled = await c.Run(enable, new EnabledChange(id, !held.Enabled));
            return toggled.Ok ? PageResult.Redirect("/domains/" + id + "/dns", "domain.saved") : PageResult.From(toggled.Error!);
        }
        var result = await c.Run(update, DomainForm.Request(form, id, held));
        return result.Ok ? PageResult.Redirect("/domains/" + id + "/dns", "domain.saved") : DomainForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var d = _head.Domain;
        page.Title("domain.edit").AddDialog(DomainForm.Dialog("domain.edit", $"/domains/{d.Id}/edit", $"/domains/{d.Id}/dns", Form, d, _providers, true, $"/domains/{d.Id}/delete", d.Enabled ? "dm.disable" : "dm.enable"));
    }
}
