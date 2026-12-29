using Base.Core;
using Base.Ui;
using Caddy.Proxy;
using Caddy.Services;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Pages;

/// <summary>The addresses of the pages of the domains that the pages of the routes lead to (the pages of the domains are built by their own group: the addresses are kept in one place so they can follow).</summary>
internal static class DomainLinks
{
    public static string Page(Guid id) => "/domains/" + id;
    public static string Edit(Guid id) => "/domains/" + id + "/edit";
    public static string Delete(Guid id) => "/domains/" + id + "/delete";
    public const string List = "/domains";
}

/// <summary>What the fields of the route form start with: a stored route, or what a new route starts as.</summary>
internal sealed record RouteDraft(
    string Mode, string Label, Guid DomainId, string Path, string CertSource, string Kind, string UpstreamHost, string UpstreamPort, bool UpstreamTls, bool UpstreamTlsSkipVerify, bool PreserveHost,
    string RedirectTarget, bool RedirectPermanent, string AnswerStatus, string AnswerBody, string CustomText, string Access, bool Enabled, int Position, string Note, string AbroadPath = "", bool World = false, bool HomeToo = false)
{
    public static RouteDraft Of(RouteData r) => new(
        r.Label == "*" ? "all" : r.Label.Length == 0 ? "apex" : "sub", r.Label == "*" ? "" : r.Label, r.DomainId, r.PathPrefix == "/" ? "" : r.PathPrefix, r.CertSource, r.Kind, r.UpstreamHost ?? "", r.UpstreamPort?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
        r.UpstreamTls, r.UpstreamTlsSkipVerify, r.PreserveHost, r.RedirectTarget ?? "", r.RedirectPermanent, r.AnswerStatus?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "200", r.AnswerBody ?? "", r.CustomText ?? "",
        r.Protected ? "login" : r.HomeOnly ? "home" : "open", r.Enabled, r.Position, r.Note, r.AbroadPath ?? "", r.World, r.Protected && r.HomeOnly);

    /// <summary>A new route: for the domain (and host) the person came from, or the first domain, behind the sign-in until the person says otherwise.</summary>
    public static RouteDraft New(Guid domain, string? label) => new(label is null or { Length: > 0 } ? "sub" : "apex", label ?? "", domain, "", "inherit", "proxy", "", "80", false, false, false, "", false, "200", "", "", "login", true, 0, "");
}

/// <summary>
/// The form of a route, shared by the page of a new one and the page of an existing one: the host (a subdomain, the domain itself, or all of them), the domain, the path and the certificate in the first column; the type, what it does and who may reach it in the second.
/// What belongs to a type shows only for that type (base's ShownWhen, no script). The state the route is in (on or off, its order, its note) travels as hidden fields: a save does not change what the form does not show.
/// </summary>
internal static class RouteForm
{
    public const string FormId = "dialog-form";

    /// <summary>The words of the custom text the server says in detail after the code (the adapter's own message).</summary>
    public static readonly string[] Detailed = ["custom.syntax", "custom.handler", "custom.matcher", "custom.upstream", "custom.transport"];

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, RouteDraft d, IReadOnlyList<RouteDomainChoice> domains, IComponent[] start, IComponent[] top, bool isNew, IComponent[] later, params IComponent[] more)
    {
        var domainChoices = new Choice[domains.Count];
        for (var i = 0; i < domainChoices.Length; i++) domainChoices[i] = new Choice(domains[i].Id.ToString(), "", Text: domains[i].Name);
        var domain = domains.FirstOrDefault(x => x.Id == d.DomainId)?.Name ?? "";
        var host = d.Mode == "apex" || d.Label.Length == 0 ? domain : d.Label + "." + domain;
        if (d.Mode == "all") host = "*." + domain;

        var address = new IComponent[]
        {
            new FormSegmented("hostMode", "rt.host", state, [new("sub", "rt.mode.sub"), new("apex", "rt.mode.apex"), new("all", "rt.mode.all")], d.Mode),
            new FieldPair(
                new ShownWhen(state, "hostMode", ["sub"], new FormControl("label", "rt.subdomain", state, maxLength: 200, start: d.Label).Placeholder("rt.subdomain.ph").Hints("off").Raw()),
                new FormControl("pathPrefix", "rt.path", state, maxLength: 200, start: d.Path).Placeholder("rt.path.ph.short").Hints("off").Raw()),
            new FormSelect("domainId", "route.domain", state, domainChoices, d.DomainId.ToString()),
        };
        var target = new IComponent[]
        {
            new FormSelect("kind", "rt.type", state, [new("proxy", "rt.type.proxy"), new("redirect", "rt.type.redirect"), new("answer", "rt.type.answer"), new("custom", "rt.type.custom")], d.Kind),
            new ShownWhen(state, "kind", ["proxy"],
                new FieldPair(
                    new FormControl("upstreamHost", "rt.target", state, maxLength: 253, start: d.UpstreamHost).Placeholder("rt.target.ph").Hints("off").Raw(),
                    new FormControl("upstreamPort", "route.upstream_port", state, ControlKind.Number, start: d.UpstreamPort).Hints("off", "numeric").Range("1", "65535"))),
            new ShownWhen(state, "kind", ["redirect"],
                new FormControl("redirectTarget", "rt.redirect_to", state, maxLength: 2000, start: d.RedirectTarget).Placeholder("rt.redirect_to.ph").Hints("off").Raw(),
                new FormSwitch("redirectPermanent", "rt.permanent", state, d.RedirectPermanent)),
            new ShownWhen(state, "kind", ["answer"],
                new FormControl("answerStatus", "route.answer_status", state, ControlKind.Number, start: d.AnswerStatus).Hints("off", "numeric").Range("100", "599"),
                new FormControl("answerBody", "route.answer_body", state, ControlKind.Multiline, 4096, d.AnswerBody).Placeholder("rt.body.ph")),
            new ShownWhen(state, "kind", ["custom"],
                new Notice("warn", new T("route.custom_warning")),
                Detail(state),
                new FormControl("customText", "route.custom_text", state, ControlKind.Multiline, 16384, d.CustomText).Placeholder("rt.custom.ph").Raw().InputClass("mono")),
        };
        // who reaches it: three choices, each with its sentence; behind the sign-in it can stay closed to the outside too
        var access = new IComponent[]
        {
            new ChoiceTiles("access", "rt.access", state, [new("login", "rt.access.login", "rt.access.login.line"), new("home", "rt.access.home", "rt.access.home.line"), new("open", "rt.access.open", "rt.access.open.line")], d.Access) { Stacked = true },
            new ShownWhen(state, "access", ["login"], new FormSwitch("homeToo", "rt.access.home_too", state, d.HomeToo)),
        };
        var certificate = new FormSelect("certSource", "rt.cert", state, [new("inherit", "route.cert.inherit"), new("wildcard", "route.cert.wildcard"), new("own", "route.cert.own")], d.CertSource);

        var left = new FoldRows(
            new WordsRow("rt.address", Ic.Globe, (ref Html h) => d.Label.Length == 0 && d.Mode == "sub" ? "" : host + d.Path, state, ["hostMode", "label", "domainId", "pathPrefix"], isNew, address),
            new WordsRow("rt.col.target", "bolt", (ref Html h) => d.Kind switch
            {
                "proxy" => d.UpstreamHost.Length == 0 ? "" : d.UpstreamHost + ":" + d.UpstreamPort,
                "redirect" => d.RedirectTarget,
                "answer" => h.Plain("rt.type.answer") + " " + d.AnswerStatus,
                _ => h.Plain("rt.type.custom"),
            }, state, ["kind", "upstreamHost", "upstreamPort", "redirectTarget", "answerStatus", "answerBody", "customText"], isNew, target),
            new WordsRow("rt.cert", Ic.Shield, (ref Html h) => h.Plain("route.cert." + d.CertSource), state, ["certSource"], false, certificate));

        // what is seldom needed, closed: the options of the way to the target and of the country rule
        var rare = new FoldCard("rt.more",
            [
                new ShownWhen(state, "kind", ["proxy"],
                    new FormSwitch("upstreamTls", "rt.tls", state, d.UpstreamTls),
                    new ShownWhen(state, "upstreamTls", ["1"], new FormSwitch("upstreamTlsSkipVerify", "rt.skip_verify", state, d.UpstreamTlsSkipVerify)),
                    new FormSwitch("preserveHost", "rt.preserve_host", state, d.PreserveHost)),
                // the one path a signed webhook may call from abroad (section 12), and the whole host without the country rule, e.g. for search engines
                new FormControl("abroadPath", "rt.abroad", state, maxLength: ProxyValidator.MaxAbroadPath, start: d.AbroadPath).Placeholder("rt.abroad.ph").Hint("rt.abroad.hint").Hints("off").Raw(),
                new FormSwitch("world", "rt.world", state, d.World, "rt.world.hint"),
                .. later,
            ])
        {
            Quiet = true,
            Open = state.Error("upstreamTls") is { Length: > 0 } || state.Error("abroadPath") is { Length: > 0 } || state.Error("world") is { Length: > 0 },          // a wrong field inside the fold opens it
        };
        var form = new Form(action, new DialogCols([left], access) { LateColumns = true }, rare, new HiddenField("enabled", d.Enabled ? "1" : "0"), new HiddenField("position", d.Position.ToString(System.Globalization.CultureInfo.InvariantCulture)), new HiddenField("note", d.Note)) { Id = FormId };
        return new DialogCard(titleKey, closeHref, [.. top, form, .. more], start,
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = FormId, IconName = Ic.Check }]);
    }

    /// <summary>The choice of who reaches a route, the same two cards for a route made by hand and one an app made: "open" or "login".</summary>
    public static ChoiceTiles Access(FormState state, string value) =>
        new("access", "rt.access", state, [new("open", "rt.access.open", "rt.access.open.line"), new("login", "rt.access.login", "rt.access.login.line")], value);

    /// <summary>
    /// The adapter's own words after the code, as a notice above the text (0.x added them to the line under the field; the base's field line has room for the code only). They travel in the state of the form under a name no control has
    /// (<see cref="DetailField"/>): the state holds a code for each wrong field and nothing else.
    /// </summary>
    private static IComponent Detail(FormState state) => state.Error(DetailField) is { Length: > 0 } words ? new Notice("warn", new Text(words)) : new Empty();

    private const string DetailField = "customDetail";

    private sealed class Empty : IComponent { public void Write(ref Html h) { } }

    /// <summary>What a posted form says as a request: the host mode, the label, the path made absolute, the numbers read (a number that is not one is left empty, so its field says "required").</summary>
    public static RouteRequest Read(FormData f, Guid? id)
    {
        var mode = f.Get("hostMode");
        var path = f.Get("pathPrefix").Trim();
        var access = f.Get("access");
        // a new route that says nothing about its access is behind the sign-in; an edit that says nothing keeps the home-only mark
        var signIn = access == "login" || (id is null && access.Length == 0);
        bool? homeOnly = access == "home" ? true : access == "open" ? false : access == "login" ? f.Get("homeToo") == "1" : null;
        return new RouteRequest(
            Guid.TryParse(f.Get("domainId"), out var domain) ? domain : null,
            mode == "apex" ? "" : mode == "all" ? "*" : f.Get("label").Trim().ToLowerInvariant(),
            path.Length == 0 ? "/" : path.StartsWith('/') ? path : "/" + path,
            f.Get("kind"), int.TryParse(f.Get("position"), out var position) ? position : 0, f.Get("enabled") != "0", f.Get("certSource"),
            f.Get("upstreamHost"), int.TryParse(f.Get("upstreamPort"), out var port) ? port : null, f.Get("upstreamTls") == "1", f.Get("upstreamTlsSkipVerify") == "1", f.Get("preserveHost") == "1",
            f.Get("redirectTarget"), f.Get("redirectPermanent") == "1", f.Get("customText"), int.TryParse(f.Get("answerStatus"), out var status) ? status : null, f.Get("answerBody"), f.Get("note"),
            signIn, id, f.Get("abroadPath").Trim(), f.Get("world") == "1", homeOnly);
    }

    /// <summary>
    /// Saves what the form describes: for a custom route the text goes to Caddy's adapter first (a call outside, in a service of its own), then the route is written. An error that names no field (the same host and path twice) is shown at the label
    /// it is about, so the form comes back with what was typed.
    /// </summary>
    public static async ValueTask<(Error? Error, string Then, Guid? Saved)> SaveAsync(PageContext c, FormData form, Guid? id, CheckCustomRoute check, CreateRoute create, UpdateRoute update)
    {
        var request = Read(form, id);
        var then = form.Get("then") == "save" ? "save" : "apply";
        // "Subdomain" chosen and nothing typed would be the domain itself (an empty label): it is sent as a label no route can have, so the rest is checked and nothing is saved, and the field says "required" together with the other wrong fields (FORM-02)
        var missing = form.Get("hostMode") == "sub" && string.IsNullOrEmpty(request.Label);
        if (missing) request = request with { Label = "?" };
        System.Text.Json.Nodes.JsonNode? adapted = null;
        if (request.Kind == RouteKinds.Custom)
        {
            var checkedText = await c.Run(check, new CustomText(request.CustomText));
            if (!checkedText.Ok) return (Missing(WithDetail(checkedText.Error), missing), then, null);
            adapted = checkedText.Value.Adapted;
        }
        var save = new RouteSave(request, adapted);
        Guid? saved = id;
        Error? error;
        if (id is null) { var made = await c.Run(create, save); error = made.Error; if (made.Ok) saved = made.Value.Id; }
        else error = (await c.Run(update, save)).Error;
        return (Missing(Refusal(error), missing), then, saved);
    }

    /// <summary>
    /// One "Speichern" (C3): saves, and applies at once when the person may apply and the saved route is the only thing that waits; the result is the message after the redirect. When anything else waits (a change of another person or of a tool), nothing is applied:
    /// the apply window opens and names all of it. <c>then=save</c> (scripts, tests) only saves.
    /// </summary>
    public static async ValueTask<(Error? Error, PageResult? Result)> SaveAndApplyAsync(PageContext c, FormData form, Guid? id, CheckCustomRoute check, CreateRoute create, UpdateRoute update, PlanApply plan, StartApply start, ReadRouteForm read)
    {
        var (error, _, saved) = await SaveAsync(c, form, id, check, create, update);
        if (error is not null) return (error, null);
        return (null, await ApplySavedAsync(c, form.Get("then"), plan, start, saved, read));
    }

    /// <summary>
    /// What follows a save of a route: applied at once when the person may apply nothing but this route waits and no other address opens to everybody (<c>then=save</c> only saves), with the message of how it went. While the address of the saved route <paramref name="id"/>
    /// still runs open, the message says that instead.
    /// </summary>
    public static async ValueTask<PageResult> ApplySavedAsync(PageContext c, string then, PlanApply plan, StartApply start, Guid? id, ReadRouteForm read)
    {
        var (to, hint) = await ApplyAsync(c, then, plan, start, id);
        if (id is not null && await c.Run(read, new RouteFormQuery(id)) is { Ok: true, Value.StillOpen: true }) hint = "route.still_open";
        if (hint is null) return PageResult.Redirect(to);
        // a window that saved leads back to its list: the message carries the way to the apply window
        return hint switch
        {
            "route.saved_review" or "route.saved_opens" => PageResult.Redirect(to, hint, null, new HintAction("/apply", "apply.review")),
            "route.saved_no_address" => PageResult.Redirect(to, hint, null, new HintAction(InvalidPlan.AddressSetting, "apply.to_address")),
            _ => PageResult.Redirect(to, hint),
        };
    }

    private static async ValueTask<(string To, string? Hint)> ApplyAsync(PageContext c, string then, PlanApply plan, StartApply start, Guid? id)
    {
        if (then == "save" || !c.Allows("proxy.apply")) return ("/routes", "hint.saved");
        var planned = await c.Run(plan, new PlanIn(null));
        if (!planned.Ok) return ("/routes", InvalidPlan.NoSignInAddress(planned.Error!) ? "route.saved_no_address" : "route.saved_not_applied");
        if (planned.Value.Changes.Any(x => x.Id != id)) return ("/apply", "route.saved_review");
        // another person's or a tool's change of this same route would go along: the window names it first
        // an address other than the saved route's own would open (the old one of a moved route, one a wildcard now answers): the window names it first
        var own = planned.Value.Rows?.FirstOrDefault(r => r.Change.Id == id)?.Address;
        if (planned.Value.Opened?.Any(o => !string.Equals(o.Address, own, StringComparison.OrdinalIgnoreCase)) == true) return ("/apply", "route.saved_opens");
        if (planned.Value.Rows?.Any(r => r.By.Any(a => a.Tool || a.Name != c.Caller!.Name)) == true) return ("/apply", "route.saved_review");
        var started = await c.Run(start, new StartApplyIn(planned.Value.Digest));
        if (!started.Ok) return ("/apply", "route.saved_review");
        if (started.Value.RevisionId is not { } rev) return ("/routes", "hint.saved");
        if (started.Value.Done is { State: Caddy.Proxy.ApplyState.Applied } done)
            return ("/routes", done.PendingHosts.Count > 0 ? "route.applied_certs" : "route.applied");
        return ("/apply/" + rev, null);   // still running, rejected or rolled back: the page of the revision says how it went
    }

    private static Error? Missing(Error? error, bool missing) =>
        !missing || error is null ? error : error with { Fields = new Dictionary<string, string>(error.Fields ?? new Dictionary<string, string>()) { ["label"] = Validator.Required } };

    /// <summary>An error of the text of a custom route carries the adapter's words along (a name no control has), to be written above the field.</summary>
    private static Error? WithDetail(Error? error) =>
        error is { Fields: { } f } && f.TryGetValue("customText", out var code) && Array.IndexOf(Detailed, code) >= 0 && error.Message.Length > 0
            ? error with { Fields = new Dictionary<string, string>(f) { [DetailField] = error.Message } }
            : error;

    /// <summary>A refusal that names no field (a host and path that exist) is shown at the field it is about.</summary>
    public static Error? Refusal(Error? error) => error switch
    {
        { Code: "route.duplicate" } e => Error.Invalid(e.Code, e.Message) with { Fields = new Dictionary<string, string> { ["label"] = e.Code, ["pathPrefix"] = e.Code } },
        _ => error,
    };
}
