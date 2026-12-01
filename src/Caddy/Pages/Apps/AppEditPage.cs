using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>"Edit app" as a dialog page: the shown name, the domains, the names and the limits. Its id, its target and its access stay as they were made (its routes were made with them). Delete is the question before it, bottom left.</summary>
[Page("/apps/{id:guid}/edit", "apps.manage", MaxBody = 8192)]
public sealed class AppEditPage(ReadAppForm read, UpdateGrant update) : Page
{
    private AppForm _form = new(null, [], false);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new AppFormQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _form = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(update, AppFormView.Request(form, id, false));
        return result.Ok ? PageResult.Redirect("/apps", "ap.saved") : AppFormView.Refusal(result.Error!);   // the form is shown again: its page is loaded again, with the grant and the domains
    }

    public override void Define(PageBody page)
    {
        var g = _form.Grant!;
        page.Title("ap.edit").AddDialog(AppFormView.Dialog("ap.edit", $"/apps/{g.Id}/edit", "/apps", Form, g, _form.Domains, _form.MoreDomains, $"/apps/{g.Id}/delete"));
    }
}
