using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>"New domain" as a dialog page (DIALOG-01): the form, and a post that makes the domain and leads to its page. A wrong input shows the form again with every wrong field named (FORM-02).</summary>
[Page("/domains/new", "proxy.write")]
public sealed class DomainNewPage(ReadProviders providers, CreateDomain create) : Page
{
    private IReadOnlyList<ProviderView> _providers = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(providers, new PageIn(Base.Core.PageRequest.MaxLimit));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _providers = result.Value.Items;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(create, DomainForm.Request(form, null, null));
        return result.Ok ? PageResult.Redirect("/domains/" + result.Value.Id, "domain.saved") : DomainForm.Refusal(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("domains.new").AddDialog(DomainForm.Dialog("domains.new", "/domains/new", "/domains", Form, new DomainData(Guid.Empty, "", "single", true, "http", null, true), _providers, false, null, null));
}
