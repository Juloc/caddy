using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>The question before an app is switched off (DIALOG-01): its routes are switched off in the tables and leave the proxy at once, they stay listed, and the app is told its grant is off. The post does it and leads back to where the switch was.</summary>
[Page("/apps/{id:guid}/off", "apps.manage", MaxBody = 4096)]
public sealed class AppOffPage(ReadAppForm read, SetGrantEnabled set) : Page
{
    private AppForm _form = new(null, [], false);
    private string _next = "/apps";

    public override async ValueTask Load(PageContext c)
    {
        _next = RequestChecks.LocalOrNull(c.Query("next")) ?? "/apps";
        var result = await c.Run(read, new AppFormQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _form = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var next = RequestChecks.LocalOrNull(form.Get("next")) ?? "/apps";
        var result = await c.Run(set, new EnabledIn(c.RouteGuid("id") ?? Guid.Empty, false));
        return result.Ok ? PageResult.Redirect(next, "ap.off_hint") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var g = _form.Grant!;
        page.Title("ap.off.heading").AddDialog(new Confirm("ap.off.heading", "ap.off.text", "name", g.Label, "ap.off", $"/apps/{g.Id}/off", _next) { Fields = [("next", _next)], IconName = Ic.XCircle });
    }
}
