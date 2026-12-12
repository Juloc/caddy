using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>The question before a route is deleted (DIALOG-01). The proxy changes at the next apply; a route an app made leaves its trace, so the app may ask for it again (the text says it).</summary>
[Page("/routes/{id:guid}/delete", "proxy.write", MaxBody = 4096)]
public sealed class RouteDeletePage(ReadRoute read, DeleteRoute delete, DeletedRoutes kept, ReadDomainName domainName) : Page
{
    private RouteWithApp _route = null!;
    private string _host = "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _route = result.Value;
        var domain = await c.Run(domainName, new ById(_route.Route.DomainId));
        _host = domain.Ok ? (_route.Route.Label.Length == 0 ? domain.Value : _route.Route.Label + "." + domain.Value) : _route.Route.Label;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var before = await c.Run(read, new ById(id));
        var result = await c.Run(delete, new ById(id));
        if (!result.Ok) return PageResult.Fail(result.Error!);
        // a route made by hand can come back at once ("Rückgängig"): nothing was applied, so putting the row back is the whole undo; a route an app made leaves its trace for the app instead
        if (before.Ok && before.Value.MadeByLabel is null)
        {
            kept.Remember(before.Value.Route);
            return PageResult.Redirect("/routes", "route.deleted_undo", null, new HintAction($"/routes/{id}/restore", "route.undo", Post: true));
        }
        return PageResult.Redirect("/routes", "route.deleted");
    }

    /// <summary>The route in words for the question: its host and path, and where it leads ("garden.example.com/trip → 192.0.2.5:8080"), and the app that made it.</summary>
    internal static string Named(RouteWithApp r, string host)
    {
        var d = r.Route;
        var name = host + (d.PathPrefix == "/" ? "" : d.PathPrefix);
        var target = d.Kind switch { RouteKinds.Proxy => d.UpstreamHost + ":" + d.UpstreamPort, RouteKinds.Redirect => d.RedirectTarget, _ => null };
        if (!string.IsNullOrEmpty(target)) name += " → " + target;
        return r.MadeByLabel is { } app ? name + " (" + app + ")" : name;
    }

    public override void Define(PageBody page)
    {
        var id = _route.Route.Id;
        var name = Named(_route, _host);
        page.Title("route.delete_title").AddDialog(_route.MadeByLabel is not null
            ? new Confirm("route.delete_title", "rt.app.delete_text", "name", name, "common.delete", $"/routes/{id}/delete", $"/routes/{id}") { IconName = Ic.Trash }
            : new Confirm("route.delete_title", "route.delete_text", "name", name, "common.delete", $"/routes/{id}/delete", $"/routes/{id}") { IconName = Ic.Trash });
    }
}

/// <summary>"Rückgängig" after a delete: puts the route back as it was (same id, same place), when it was kept a moment ago. A host and path that were taken meanwhile say so.</summary>
[Page("/routes/{id:guid}/restore", "proxy.write", PostOnly = true, MaxBody = 4096)]
public sealed class RouteRestorePage(DeletedRoutes kept, RestoreRoute restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (kept.Take(c.RouteGuid("id") ?? Guid.Empty) is not { } route) return PageResult.Redirect("/routes", "route.undo_gone");
        var result = await c.Run(restore, route);
        return result.Ok ? PageResult.Redirect("/routes", "route.restored") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// What the switch of a row, the button of the edit page and the choice "on or off" post: <c>active=1</c> switches the route on, <c>active=0</c> off, and <c>next</c> is the page the person was on, so the list keeps its filter and its place. It has no page of its own
/// (a get answers 405). It works for a route an app made too: the owner may switch it.
/// </summary>
[Page("/routes/{id:guid}/active", "proxy.write", PostOnly = true, MaxBody = 4096)]
public sealed class RouteActivePage(SetRouteActive set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new ActiveChange(c.RouteGuid("id") ?? Guid.Empty, form.Get("active") == "1"));
        // a switch that cannot be turned on (the host and path are in use by another route that is on) says so where the person is, by the page of the route
        if (!result.Ok && result.Error!.Code == "route.duplicate") return PageResult.Redirect($"/routes/{c.RouteGuid("id")}", "route.duplicate_hint");
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/routes", "hint.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>The switch in the head of a domain's block: on or off with its routes (the domain's own page edits the rest). Posts <c>active</c> and <c>next</c>, like the switch of a route.</summary>
[Page("/routes/domains/{id:guid}/active", "proxy.write", PostOnly = true, MaxBody = 4096)]
public sealed class DomainActivePage(SetDomainActive set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new ActiveChange(c.RouteGuid("id") ?? Guid.Empty, form.Get("active") == "1"));
        return result.Ok ? PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) ?? "/routes", "hint.saved") : PageResult.Fail(result.Error!);
    }
}

/// <summary>
/// The chosen routes of the list acted on together. The list posts its chosen rows (<c>id</c>, one per row) and the pressed action (<c>do</c>: enable, disable or delete) here. Switching is done at once and all or none; deleting is the question first, as a
/// page (DIALOG-01), whose button posts the same ids again with <c>confirm=1</c>. What is not an id is dropped.
/// </summary>
[Page("/routes/bulk", "proxy.write", PostOnly = true, MaxBody = 64 * 1024)]
public sealed class RoutesBulkPage(SetRoutesActive set, DeleteRoutes delete) : Page
{
    private List<Guid> _ids = [];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _ids = [.. form.GetAll("id").Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().Take(500)];
        var what = form.Get(TableSelection<RouteNode>.ActionField);
        if (_ids.Count == 0 || what is not ("enable" or "disable" or "delete")) return PageResult.Redirect("/routes");
        if (what == "delete" && form.Get("confirm") != "1") return PageResult.Render();
        Result<Changed> result = what == "delete" ? await c.Run(delete, new RouteIds(_ids)) : await c.Run(set, new RoutesActive(_ids, what == "enable"));
        return result.Ok ? PageResult.Redirect("/routes", what == "delete" ? "hint.deleted" : "hint.saved") : PageResult.Fail(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("rt.bulk_delete.title").AddDialog(new Confirm("rt.bulk_delete.title", "rt.bulk_delete.text", "n", _ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "common.delete", "/routes/bulk", "/routes")
        {
            IconName = Ic.Trash,
            Fields = [.. _ids.Select(id => ("id", id.ToString())), (TableSelection<RouteNode>.ActionField, "delete"), ("confirm", "1")],
        });
}
