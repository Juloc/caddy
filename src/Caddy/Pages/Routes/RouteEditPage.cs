using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The ONE view of a route (C1): its facts on top (Erreichbarkeit, letzte Anfragen, Zustand), its form below, with "on or off" and "delete" bottom left (delete is at once, with "Rückgängig" in the message). A route an app made is shown, not edited: the app owns its fields, the owner may switch it off or on and delete it (the app can
/// ask for it again, ARCHITECTURE.md, section 11).
/// </summary>
[Page("/routes/{id:guid}", "proxy.write")]
public sealed class RouteEditPage(ReadRouteForm read, ReadRouteFacts factsRead, CheckCustomRoute check, CreateRoute create, UpdateRoute update, PlanApply plan, StartApply start) : Page
{
    private RouteWithApp _route = null!;
    private IReadOnlyList<RouteDomainChoice> _domains = [];
    private RouteNode? _facts;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new RouteFormQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _route = result.Value.Route!;
        _domains = result.Value.Domains;
        var facts = await c.Run(factsRead, new ById(_route.Route.Id));
        if (facts.Ok) _facts = RouteFactsView.NodeOf(facts.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (error, result) = await RouteForm.SaveAndApplyAsync(c, form, c.RouteGuid("id") ?? Guid.Empty, check, create, update, plan, start);
        if (error is not null) return error.Code == "route.made_by_app" ? PageResult.Fail(error) : FormFail.Of(error);   // an app's route shows no form: nothing to show again
        return result!;
    }

    public override void Define(PageBody page)
    {
        var r = _route.Route;
        page.Title("route.edit");
        var toggle = new Form($"/routes/{r.Id}/active", new HiddenField("active", r.Enabled ? "0" : "1"), new HiddenField("next", $"/routes/{r.Id}")) { Id = "toggle-form", Layout = "" };
        IComponent[] start =
        [
            new Button(r.Enabled ? "rt.disable" : "rt.enable", ButtonKind.Quiet) { FormId = "toggle-form", IconName = r.Enabled ? "power" : "play" },
            new Button("common.delete", ButtonKind.QuietDanger) { FormId = "delete-form", IconName = Ic.Trash },
        ];
        var facts = _facts is null ? null : new IComponent[] { new Card("rt.facts", RouteFactsView.Of(_facts)) };
        var delete = new Form($"/routes/{r.Id}/delete", new HiddenField("next", "/routes")) { Id = "delete-form", Layout = "" };
        if (r.MadeBy is not null)
        {
            page.AddDialog(new DialogCard("route.edit", "/routes", [.. facts ?? [], new AppRouteView(_route, _domains), toggle, delete], start, [new LinkButton("/routes", "common.close", ButtonKind.Primary) { IconName = Ic.X }]));
            return;
        }
        var dialog = RouteForm.Dialog("route.edit", $"/routes/{r.Id}", "/routes", Form, RouteDraft.Of(r), _domains, start, facts ?? [], toggle, delete);
        page.AddDialog(dialog);
    }

    /// <summary>What an app's route is, in words: where it answers, what it does, who may reach it, who made it.</summary>
    private sealed class AppRouteView(RouteWithApp route, IReadOnlyList<RouteDomainChoice> domains) : IComponent
    {
        public void Write(ref Html h)
        {
            var r = route.Route;
            var domain = domains.FirstOrDefault(d => d.Id == r.DomainId)?.Name ?? "";
            h.Open(Tag.Div); h.Class("stack"u8);
            new Notice("", new Say("rt.app.note", ("name", route.MadeByLabel ?? ""))).Write(ref h);
            h.Open(Tag.Dl); h.Class("facts"u8);
            h.Open(Tag.Dt); h.T("rt.col.host"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Class("mono"u8); h.Text(r.Label.Length == 0 ? domain : r.Label + "." + domain); if (r.PathPrefix != "/") h.Text(r.PathPrefix); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("rt.col.target"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Class("mono"u8);
            RoutesPage.Target(ref h, new RouteNode(r.PathPrefix == "/" ? "host" : "path", new RouteDomain(r.DomainId, domain, true, 0), r.Label, r, null, false, null));
            h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("rt.access"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.T(r.Protected ? "ap.mode.protected" : "ap.mode.public"); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("rt.reach"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.T(r.HomeOnly ? "rt.reach.home" : "rt.reach.internet"); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("rt.app.made_by"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.Text(route.MadeByLabel ?? ""); h.Close(Tag.Dd);
            h.Close(Tag.Dl);
            h.Close(Tag.Div);
        }
    }
}
