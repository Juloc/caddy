using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before an app is deleted with its key (DIALOG-01). An app that still holds routes is refused by the store and the page says so (its routes go first).</summary>
[Page("/apps/{id:guid}/delete", "apps.manage", MaxBody = 4096)]
public sealed class AppDeletePage(ReadAppForm read, DeleteGrant delete) : Page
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
        var result = await c.Run(delete, new ById(id));
        if (result.Ok) return PageResult.Redirect("/apps", "ap.deleted");
        return result.Error!.Code == "grant.has_routes" ? PageResult.Redirect($"/apps/{id}", "ap.has_routes_hint") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var g = _form.Grant!;
        page.Title("ap.delete.heading").AddDialog(new Confirm("ap.delete.heading", "ap.delete.text", "name", g.Label, "common.delete", $"/apps/{g.Id}/delete", $"/apps/{g.Id}/edit") { IconName = Ic.Trash });
    }
}
