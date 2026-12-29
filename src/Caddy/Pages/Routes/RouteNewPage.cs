using Base.Core;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New route" as a dialog page of its own address (DIALOG-01): the large form in two columns. <c>?domain=</c> and <c>?label=</c> start it for the domain and host a person came from (the add button of a domain, the add button of a host).
/// One "Speichern": saves and applies at once and says the result as a message (C3). A custom text goes to Caddy's adapter first, in a service of its own.
/// </summary>
[Page("/routes/new", "proxy.write")]
public sealed class RouteNewPage(ReadRouteForm read, CheckCustomRoute check, CreateRoute create, UpdateRoute update, PlanApply plan, StartApply start) : Page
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
        var (error, result) = await RouteForm.SaveAndApplyAsync(c, form, null, check, create, update, plan, start, read);
        return error is not null ? FormFail.Of(error) : result!;
    }

    public override void Define(PageBody page)
    {
        page.Title("route.new");
        if (_domains.Count == 0)
        {
            page.AddDialog(new DialogCard("route.new", "/routes", [new Notice("warn", new T("routes.empty.no_domain"))], [], [new LinkButton("/routes", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new LinkButton(DomainLinks.List, "domains.new", ButtonKind.Primary) { IconName = Ic.Plus }]));
            return;
        }
        page.AddDialog(RouteForm.Dialog("route.new", "/routes/new", "/routes", Form, _draft, _domains, [], [], true, []));
    }
}
