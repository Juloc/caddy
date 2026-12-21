using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>Pause or resume a DDNS job from its row (a small form that posts <c>enabled</c> and where to come back to). It takes no get.</summary>
[Page("/ddns/{id:guid}/enabled", "dns.write", PostOnly = true, MaxBody = 4096)]
public sealed class DdnsJobEnabledPage(UpdateDdnsJob update) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var enable = (form.Get("active") ?? form.Get("enabled")) == "1";
        var next = RequestChecks.LocalOrNull(form.Get("next")) ?? "/domains";
        var result = await c.Run(update, new DdnsJobBody(c.RouteGuid("id") ?? Guid.Empty, null, null, null, null, null, enable, false));
        return result.Ok ? PageResult.Redirect(next, enable ? "ddns.resumed" : "dp.ddns.paused") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) { }
}
