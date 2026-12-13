using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>An app is deleted with its key at once, and the message says "Rückgängig" (the app stays 30 days in the bin, its key works again). An app that still holds routes is refused by the store and the page says so (its routes go first). It takes no get.</summary>
[Page("/apps/{id:guid}/delete", "apps.manage", PostOnly = true, MaxBody = 4096)]
public sealed class AppDeletePage(DeleteGrant delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, new ById(id));
        if (result.Ok) return PageResult.Redirect("/apps", "ap.deleted", null, new HintAction($"/apps/{id}/restore", "common.undo", Post: true));
        return result.Error!.Code == "grant.has_routes" ? PageResult.Redirect($"/apps/{id}", "ap.has_routes_hint") : PageResult.From(result.Error!);
    }
}

/// <summary>"Rückgängig" after an app was deleted.</summary>
[Page("/apps/{id:guid}/restore", "apps.manage", PostOnly = true, MaxBody = 4096)]
public sealed class AppRestorePage(RestoreGrant restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (result.Ok) return PageResult.Redirect("/apps", "ap.restored");
        if (result.Error!.Kind == ErrorKind.NotFound) return PageResult.Redirect("/apps", "ap.undo_gone");
        return result.Error!.Code switch
        {
            "grant.name_taken" => PageResult.Redirect("/apps", "ap.undo_name_taken"),
            "grant.domain_missing" => PageResult.From(result.Error),   // the message names the domains that were deleted meanwhile
            _ => PageResult.Redirect("/apps", "ap.undo_failed"),
        };
    }
}
