using Base.Core;
using Base.Ui;
using Caddy.Apps;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>Links the stylesheet of the apps pages (the boxes of the domains).</summary>
internal sealed class AppsStyle : IComponent
{
    public void Write(ref Html h) => h.Use("p/AppsPage.css");
}

/// <summary>The form of an app, shared by the page of a new one and the page of an existing one. A new one asks for everything; an existing one keeps its id, its target and its access (they are what its routes were made with) and changes the shown name, the domains, the names and the limits.</summary>
internal static class AppFormView
{
    public const string FormId = "dialog-form";

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, GrantView? g, IReadOnlyList<AppDomainChoice> domains, bool moreDomains, string? deleteHref)
    {
        var existing = g is not null;
        var names = state.Value("names", g is { AnyName: true } ? "any" : "list");
        List<IComponent> fields = [];
        if (existing)
            fields.Add(new Notice("", g!.IsInstaller ? new Say("ap.fixed_installer", ("name", g.Name)) : g.IsSetup ? new Say("ap.fixed_setup", ("name", g.Name)) : new Say("ap.fixed", ("name", g.Name), ("target", g.UpstreamHost + ":" + g.UpstreamPort), ("mode", Text(g.Mode)))));
        else
        {
            fields.Add(new ChoiceTiles("kind", "ap.kind", state, [new Tile("app", "ap.kind.app", "ap.kind.app.line"), new Tile("installer", "ap.kind.installer", "ap.kind.installer.line")], "app"));
            fields.Add(new FormControl("name", "ap.name", state, maxLength: 40).Required().Placeholder("ap.name.ph").Hint("ap.name.hint").Hints("off").Raw());
        }
        fields.Add(new FormControl("label", "ap.label", state, maxLength: 100, start: g?.Label ?? "").Required().Placeholder("ap.label.ph").Hints("off"));
        if (!existing)
        {
            // not asked of an installation (it says it with every route): hidden by the choice above where the browser knows :has(), the service ignores them for an installer either way
            fields.Add(new El(Tag.Div,
                new AppsStyle(),
                new FormControl("upstreamHost", "ap.upstream", state, maxLength: ProxyValidatorMax).Placeholder("ap.upstream.ph").Hint("ap.upstream.hint").Hints("off").Raw(),
                new FormControl("upstreamPort", "route.upstream_port", state, ControlKind.Number).Range("1", "65535").Hints(inputmode: "numeric"),
                new FoldCard("ap.advanced", new FormSwitch("upstreamTls", "rt.tls", state))).Class("ap-for-app"));
        }
        // the boxes are the base's CheckList; the posted ids are checked by the service against the real domains (grant.domain_missing), which is the set that counts here
        var have = g is null ? new HashSet<string>() : g.Domains.Select(d => d.Id.ToString()).ToHashSet();
        fields.Add(new El(Tag.Div, new AppsStyle(), new CheckList("domainIds", "ap.domains", state, [.. domains.Select(d => new CheckRow(d.Id.ToString(), null, have.Contains(d.Id.ToString()), d.Name + (d.Plan == "wildcard" ? " · *" : "")))])).Class("ap-checks"));
        fields.Add(new El(Tag.P, new T(moreDomains ? "ap.domains.hint_more" : "ap.domains.hint")).Class("field-hint"));
        fields.Add(new ChoiceTiles("names", "ap.names", state, [new Tile("list", "ap.names.list", "ap.names.list.line"), new Tile("any", "ap.names.any", "ap.names.any.line")], names));
        fields.Add(new El(Tag.P, new T("ap.any.warn")).Class("field-hint").Class("ap-any-note"));     // a plain note at its choice: with a browser that has :has() it shows only for "any free name"
        fields.Add(new FormControl("patterns", "ap.patterns", state, maxLength: 1500, start: g is null ? "" : string.Join(", ", g.Patterns)).Placeholder("ap.patterns.ph").Hint("ap.patterns.hint").Hints("off").Raw());
        if (!existing)
            fields.Add(new El(Tag.Div, new ChoiceTiles("mode", "ap.mode", state, [new Tile("public", "ap.mode.public", "ap.mode.public.line"), new Tile("protected", "ap.mode.protected", "ap.mode.protected.line")], "public")).Class("ap-for-app"));
        // the three limits are rarely changed: one closed fold whose line says them (routes at once / new names a day / changes a day)
        // a new grant leaves them empty: the service fills in the defaults of the kind chosen above (an app 20 / 20 / 100, an installer 100 / 30 / 100); an existing one shows what it has
        var (max, fresh, changes) = (state.Value("maxRoutes", g?.MaxRoutes.ToString() ?? ""), state.Value("newNamesPerDay", g?.NewNamesPerDay.ToString() ?? ""), state.Value("changesPerDay", g?.ChangesPerDay.ToString() ?? ""));
        var (app, inst) = (GrantDefaults.App, GrantDefaults.Installer);
        List<IComponent> limits =
        [
            new FormControl("maxRoutes", "ap.max_routes", state, ControlKind.Number, start: max).Range("1", "1000").Hints(inputmode: "numeric"),
            new FormControl("newNamesPerDay", "ap.new_per_day", state, ControlKind.Number, start: fresh).Range("1", "1000").Hints(inputmode: "numeric"),
            new FormControl("changesPerDay", "ap.changes_per_day", state, ControlKind.Number, start: changes).Range("1", "5000").Hints(inputmode: "numeric"),
        ];
        if (!existing) limits.Add(new El(Tag.P, new Say("ap.limits.hint_new", ("app", $"{app.MaxRoutes} / {app.NewNamesPerDay} / {app.ChangesPerDay}"), ("installer", $"{inst.MaxRoutes} / {inst.NewNamesPerDay} / {inst.ChangesPerDay}"))).Class("field-hint"));
        fields.Add(new FoldCard("ap.limits", [.. limits]) { SubText = existing ? $"{max} / {fresh} / {changes}" : $"{app.MaxRoutes} / {app.NewNamesPerDay} / {app.ChangesPerDay} · {inst.MaxRoutes} / {inst.NewNamesPerDay} / {inst.ChangesPerDay}" });
        return new DialogCard(titleKey, closeHref, deleteHref is null ? [new Form(action, [.. fields]) { Id = FormId }] : [new Form(action, [.. fields]) { Id = FormId }, new Form(deleteHref) { Id = "delete-form", Layout = "" }],
            deleteHref is null ? [] : [new Button("common.delete", ButtonKind.QuietDanger) { FormId = "delete-form", IconName = Ic.Trash }],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(existing ? "common.save" : "ap.connect", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 'l');
    }

    private const int ProxyValidatorMax = 253;

    private static string Text(string mode) => mode == "protected" ? "protected" : "public";

    /// <summary>What the form says, as the request of the service. A number that is empty is the default of the service; one that is no number stands at its field as out of range.</summary>
    public static GrantRequest Request(FormData form, Guid? id, bool creating)
    {
        int? Number(string name) => form.Get(name).Trim() is { Length: > 0 } t ? int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0 : null;
        var any = form.Get("names") == "any";
        var domainIds = form.GetAll("domainIds").Select(v => Guid.TryParse(v, out var d) ? d : Guid.Empty).ToArray();
        string[] patterns = any ? [] : [.. form.Get("patterns").Split([',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        return new GrantRequest(creating ? form.Get("name") : null, form.Get("label"), creating ? form.Get("upstreamHost") : null, creating ? Number("upstreamPort") : null, creating ? form.Get("upstreamTls") == "1" : null,
            creating ? form.Get("mode") : null, domainIds, patterns, any, Number("maxRoutes"), Number("newNamesPerDay"), Number("changesPerDay"), id, creating ? form.Get("kind") : null);
    }

    /// <summary>A refusal that names no field is shown at the field it is about, so the form comes back with what was typed.</summary>
    public static PageResult Refusal(Error error) => error.Code switch
    {
        "grant.name_taken" => At(error, "name"),
        "grant.domain_missing" => At(error, "domainIds", "invalid"),
        "grant.domain_in_use" => At(error, "domainIds"),
        _ => FormFail.Of(error),
    };

    private static PageResult At(Error error, string field, string? code = null) => PageResult.ShowAgain(Error.Invalid(error.Code, error.Message) with { Fields = new Dictionary<string, string> { [field] = code ?? error.Code } });
}
