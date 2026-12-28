using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// Who reaches a route an app made (the form on its page posts here), and the question before a sign-in is taken away. The post saves and applies as saving a route made by hand does (<see cref="RouteForm.ApplySavedAsync"/>).
/// </summary>
[Page("/routes/{id:guid}/access", "proxy.write", MaxBody = 4096)]
public sealed class RouteAccessPage(ReadRouteForm read, SetAppRouteAccess set, PlanApply plan, StartApply start) : Page
{
    private string _host = "";
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, new RouteFormQuery(_id));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var r = result.Value.Route!.Route;
        var domain = result.Value.Domains.FirstOrDefault(d => d.Id == r.DomainId)?.Name ?? "";
        _host = r.Label.Length == 0 ? domain : r.Label + "." + domain;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        // only the two words of the form: a post without one must not open anything
        if (form.Get("access") is not ("open" or "login")) return PageResult.Fail(Error.Invalid("invalid", "The access is missing."));
        var protect = form.Get("access") == "login";
        var found = await c.Run(read, new RouteFormQuery(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        var held = found.Value.Route!.Route;
        // taking the sign-in away is asked first
        if (!protect && held.Protected && held.MadeBy is not null && c.Query("sure") != "1") return PageResult.Redirect($"/routes/{id}/access");
        var saved = await c.Run(set, new AppRouteAccess(id, protect));
        if (!saved.Ok) return PageResult.Fail(saved.Error!);
        return await RouteForm.ApplySavedAsync(c, "apply", plan, start, id, read);
    }

    public override void Define(PageBody page) =>
        page.Title("rt.access.sure_title").AddDialog(new Confirm("rt.access.sure_title", "rt.access.sure", "name", _host, "rt.access.sure_do", $"/routes/{_id}/access?sure=1", $"/routes/{_id}", danger: false)
        {
            Fields = [("access", "open")],
        });
}
