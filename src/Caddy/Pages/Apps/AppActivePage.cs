using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The switch of an app's row (a small form that posts <c>active</c> and where to come back to). Switching on is done at once; switching off asks first (<c>/apps/{id}/off</c>): its routes leave the proxy at once, so the question comes before it, as in 0.x.
/// It takes no get.
/// </summary>
[Page("/apps/{id:guid}/active", "apps.manage", PostOnly = true, MaxBody = 4096)]
public sealed class AppActivePage(SetGrantEnabled set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var next = RequestChecks.LocalOrNull(form.Get("next")) ?? "/apps";
        if (form.Get("active") != "1") return PageResult.Redirect($"/apps/{id}/off?next=" + Uri.EscapeDataString(next));
        var result = await c.Run(set, new EnabledIn(id, true));
        return result.Ok ? PageResult.Redirect(next, "ap.on_hint") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) { }
}
