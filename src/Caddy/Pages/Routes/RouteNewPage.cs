using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New route" as a dialog page of its own address (DIALOG-01): the large form in two columns. <c>?domain=</c> and <c>?label=</c> start it for the domain and host a person came from (the add button of a domain, the add button of a host).
/// "Save and apply" (the main button) leads on to the preview of the apply; "Save only" back to the list. A custom text goes to Caddy's adapter first, in a service of its own.
/// </summary>
[Page("/routes/new", "proxy.write")]
public sealed class RouteNewPage(ReadRouteForm read, CheckCustomRoute check, CreateRoute create, UpdateRoute update) : Page
{
    private IReadOnlyList<RouteDomainChoice> _domains = [];
    private RouteDraft _draft = RouteDraft.New(Guid.Empty, null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new RouteFormQuery());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _domains = result.Value.Domains;
        var domain = c.QueryGuid("domain") is { } d && _domains.Any(x => x.Id == d) ? d : _domains.FirstOrDefault()?.Id ?? Guid.Empty;
        _draft = RouteDraft.New(domain, c.Query("label"));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (error, then) = await RouteForm.SaveAsync(c, form, null, check, create, update);
        if (error is not null) return FormFail.Of(error);
        return PageResult.Redirect(then == "apply" ? "/apply" : "/routes", "hint.saved");
    }

    public override void Define(PageBody page)
    {
        page.Title("route.new");
        if (_domains.Count == 0)
        {
            page.AddDialog(new DialogCard("route.new", "/routes", [new Notice("warn", new T("routes.empty.no_domain"))], [], [new LinkButton("/routes", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new LinkButton(DomainLinks.List, "domains.new", ButtonKind.Primary) { IconName = Ic.Plus }]));
            return;
        }
        page.AddDialog(RouteForm.Dialog("route.new", "/routes/new", "/routes", Form, _draft, _domains, []));
    }
}
