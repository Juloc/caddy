using Base.Core;
using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The form of a domain, shared by the page of a new one and the page of an existing one: name, plan, the bare domain, the proof, the provider and the extra wildcards. Without script every field is there and the server decides which ones belong to the choice
/// (a wildcard plan has the DNS proof, the DNS proof has a provider, only a wildcard plan has extra labels): what does not belong is left out of what is saved, as the 0.x dialog left it out of what it sent.
/// </summary>
internal static class DomainForm
{
    public const string FormId = "dialog-form";

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, DomainData d, IReadOnlyList<ProviderView> providers, bool existing, string? deleteHref, string? toggleKey)
    {
        List<Choice> choices = [new("", "domain.provider.none")];
        foreach (var p in providers) choices.Add(new Choice(p.Id.ToString(), "", null, p.Label));
        IComponent[] fields =
        [
            new FormControl("name", "domain.name", state, maxLength: ProxyValidator.MaxHost, start: d.Name).Required().Placeholder("domain.name.ph").Hints("off").Raw(),
            new ChoiceTiles("certPlan", "domain.plan", state, [new Tile("wildcard", "domain.plan.wildcard.short", "domain.plan.wildcard.line"), new Tile("single", "domain.plan.single.short", "domain.plan.single.line")], d.CertPlan),
            new FormSwitch("coverApex", "domain.cover_apex", state, d.CoverApex, "domain.cover_apex.hint"),
            new ChoiceTiles("challenge", "domain.challenge", state, [new Tile("dns", "domain.challenge.dns.short", "domain.challenge.dns.line"), new Tile("http", "domain.challenge.http.short", "domain.challenge.http.line")], d.Challenge),
            new FormSelect("dnsProviderId", "domain.provider", state, [.. choices], d.DnsProviderId?.ToString() ?? "") { Dropdown = true }.Hint("domain.provider.hint"),
            new El(Tag.Div, new LinkButton("/providers/new", "domain.provider.new", ButtonKind.Quiet) { IconName = Ic.Plus }).Class("cluster"),
            new FormControl("extraWildcards", "domain.extra", state, maxLength: 400, start: string.Join(", ", d.Extra)).Placeholder("domain.extra.ph").Hint("domain.extra.hint_static").Hints("off").Raw(),
            new Notice("", new T("domain.form.note")),
        ];
        List<IComponent> start = [];
        if (existing)
        {
            if (toggleKey is not null) start.Add(new Button(toggleKey, ButtonKind.Quiet) { IconName = "power", FormId = FormId, Name = "do", Value = "toggle" });
            if (deleteHref is not null) start.Add(new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        }
        return new DialogCard(titleKey, closeHref, [new Form(action, fields) { Id = FormId }], [.. start],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }]);
    }

    /// <summary>What the form says, as the request of the service. The part of the form that does not belong to the choice is not sent: a single-name plan keeps its apex setting and has no extra labels, the HTTP proof has no provider.</summary>
    public static DomainRequest Request(FormData form, Guid? id, DomainData? held)
    {
        var plan = form.Get("certPlan");
        var wildcard = plan == "wildcard";
        var challenge = wildcard ? "dns" : form.Get("challenge");
        Guid? provider = challenge == "dns" && Guid.TryParse(form.Get("dnsProviderId"), out var p) ? p : null;
        return new DomainRequest(id, form.Get("name"), plan, wildcard ? form.Get("coverApex") == "1" : held?.CoverApex ?? true, challenge, provider, held?.Enabled ?? true,
            wildcard && challenge == "dns" ? DomainInput.SplitLabels(form.Get("extraWildcards")) : []);
    }

    /// <summary>A refusal that names no field (the name is taken) is shown at the field it is about, so the form comes back with what was typed.</summary>
    public static PageResult Refusal(Error error) => error.Code switch
    {
        "domain.name_taken" => PageResult.ShowAgain(Error.Invalid(error.Code, error.Message) with { Fields = new Dictionary<string, string> { ["name"] = error.Code } }),
        _ => FormFail.Of(error),
    };
}
