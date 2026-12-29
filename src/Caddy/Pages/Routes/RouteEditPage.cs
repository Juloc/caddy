using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// The ONE view of a route (C1): its facts on top (Erreichbarkeit, letzte Anfragen, Zustand), its form below, with "on or off" and "delete" bottom left (delete is at once, with "Rückgängig" in the message). A route an app made is shown, not edited: the app owns its fields, the owner chooses who reaches it (<see cref="RouteAccessPage"/>), may switch it off or on and delete it (the app can
/// ask for it again, ARCHITECTURE.md, section 11).
/// </summary>
[Page("/routes/{id:guid}", "proxy.write")]
public sealed class RouteEditPage(ReadRouteForm read, ReadRouteFacts factsRead, CheckCustomRoute check, CreateRoute create, UpdateRoute update, PlanApply plan, StartApply start) : Page
{
    private RouteWithApp _route = null!;
    private IReadOnlyList<RouteDomainChoice> _domains = [];
    private RouteNode? _facts;
    private IReadOnlyList<RouteTwin> _twins = [];
    private bool _stillOpen, _canApply;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new RouteFormQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _route = result.Value.Route!;
        _domains = result.Value.Domains;
        _twins = result.Value.OpenTwins ?? [];
        _stillOpen = result.Value.StillOpen;
        _canApply = c.Allows("proxy.apply");
        var facts = await c.Run(factsRead, new ById(_route.Route.Id));
        if (facts.Ok) _facts = RouteFactsView.NodeOf(facts.Value);
        // "Statistics" of a row's menu (the list): the menu knows the route's id, the statistics ask for the host
        if (c.Query("stats") == "1" && _facts is { } node && !node.Host.Contains('*')) c.Redirect(RoutesPage.StatsOf(node.Host));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (error, result) = await RouteForm.SaveAndApplyAsync(c, form, c.RouteGuid("id") ?? Guid.Empty, check, create, update, plan, start, read);
        if (error is not null) return error.Code == "route.made_by_app" ? PageResult.Fail(error) : FormFail.Of(error);   // an app's route shows no form: nothing to show again
        return result!;
    }

    public override void Define(PageBody page)
    {
        var r = _route.Route;
        page.Title("route.edit");
        var toggle = new Form($"/routes/{r.Id}/active", new HiddenField("active", r.Enabled ? "0" : "1"), new HiddenField("next", $"/routes/{r.Id}")) { Id = "toggle-form", Layout = "" };
        var onOff = new Button(r.Enabled ? "rt.disable" : "rt.enable", r.MadeBy is null ? ButtonKind.Quiet : ButtonKind.Tonal) { FormId = "toggle-form", IconName = r.Enabled ? "power" : "play" };
        var remove = new Button("common.delete", ButtonKind.QuietDanger) { FormId = "delete-form", IconName = Ic.Trash };
        IComponent[] start = [onOff, remove];
        IComponent[] status = _facts is null ? [] : [new RouteStatusLine(_facts)];
        // chosen but not yet running: said above the choice, with the way to apply
        IComponent[] open = _stillOpen ? [StillOpen(_canApply)] : [];
        var delete = new Form($"/routes/{r.Id}/delete", new HiddenField("next", "/routes")) { Id = "delete-form", Layout = "" };
        if (r.MadeBy is not null)
        {
            // who reaches it is the one thing the administrator chooses here; the rest belongs to the app
            var access = new Form($"/routes/{r.Id}/access", RouteForm.Access(FormState.Empty, r.Protected ? "login" : "open")) { Id = "access-form" };
            page.AddDialog(new DialogCard("route.edit", "/routes", [new AppRouteView(_route, _domains, _twins, open, status, [onOff, remove], access), toggle, delete], [],
                [new LinkButton("/routes", "common.close", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = "access-form", IconName = Ic.Check }]));
            return;
        }
        // how it stands is one line on top; the last requests are with the seldom needed
        IComponent[] later = _facts is null ? [] : [RouteFactsView.Of(_facts)];
        var dialog = RouteForm.Dialog("route.edit", $"/routes/{r.Id}", "/routes", Form, RouteDraft.Of(r), _domains, start, [.. status, .. open], false, later, toggle, delete);
        page.AddDialog(dialog);
    }

    private static IComponent StillOpen(bool canApply) => Notice.Warn(canApply
        ? new El(Tag.Div, new El(Tag.Div, new T("rt.still_open")).Class("grow"), new LinkButton("/apply", "apply.review", ButtonKind.Primary)).Class("line")
        : new T("rt.still_open"));

    /// <summary>What an app's route is, in words: where it answers, what it does, who may reach it, who made it.</summary>
    private sealed class AppRouteView(RouteWithApp route, IReadOnlyList<RouteDomainChoice> domains, IReadOnlyList<RouteTwin> twins, IComponent[] warnings, IComponent[] top, IComponent[] keys, IComponent choice) : IComponent
    {
        public void Write(ref Html h)
        {
            var r = route.Route;
            var domain = domains.FirstOrDefault(d => d.Id == r.DomainId)?.Name ?? "";
            var host = r.Label.Length == 0 ? domain : r.Label + "." + domain;
            var node = new RouteNode(r.PathPrefix == "/" ? "host" : "path", new RouteDomain(r.DomainId, domain, true, 0), r.Label, r, null, false, null);
            h.Open(Tag.Div); h.Class("stack"u8);
            foreach (var warning in warnings) warning.Write(ref h);
            if (twins.Count > 0) new Notice("warn", new Markup((ref Html w) =>
            {
                w.T("rt.app.open_too");
                foreach (var twin in twins) { w.Text(" "); w.Open(Tag.A); w.SetUrl(Attr.Href, "/routes/", twin.Id); new AddressText(twin.Address).Write(ref w); w.Close(Tag.A); }
            })).Write(ref h);
            choice.Write(ref h);   // first: it is what is chosen here, and on a phone it is seen without scrolling
            foreach (var part in top) part.Write(ref h);
            new Muted(new Say("rt.app.note", ("name", route.MadeByLabel ?? ""))).Write(ref h);
            new Base.Ui.Facts(
                ("rt.col.host", new MonoText(r.PathPrefix != "/" ? host + r.PathPrefix : host)),
                ("rt.col.target", new TargetText(node)),
                ("rt.reach", new T(r.HomeOnly ? "rt.reach.home" : "rt.reach.internet")),
                ("rt.app.made_by", new Text(route.MadeByLabel ?? ""))).Write(ref h);
            // on or off and delete stand in the card's body, not in its foot: four keys with their words do not fit the foot of a phone
            h.Open(Tag.Div); h.Class("cluster"u8);
            foreach (var key in keys) key.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
    }
}

/// <summary>What a route does, in one line (<see cref="RoutesPage.Target"/>) as a part.</summary>
internal sealed class TargetText(RouteNode n) : IComponent
{
    public void Write(ref Html h) => RoutesPage.Target(ref h, n);
}
