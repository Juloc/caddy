using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>
/// The form of a provider, shared by the page of a new one and the page of an existing one. A new one starts with the choice of the kind (a row of links, so it works without script: the page comes again with that kind's fields); netcup has name, customer number
/// and the two keys, every other kind has name and one API token. The secrets are never shown again; empty keeps the stored ones.
/// </summary>
internal static class ProviderForm
{
    /// <summary>What a kind is called: the names of the companies, the same in every language.</summary>
    public static string KindName(string kind) => kind switch
    {
        DnsKinds.Netcup => "netcup", DnsKinds.Cloudflare => "Cloudflare", DnsKinds.Desec => "deSEC", DnsKinds.Hetzner => "Hetzner", DnsKinds.Ionos => "IONOS", _ => kind,
    };

    /// <summary>The kind the page works with: the one asked for, netcup when none or an unknown one is asked for.</summary>
    public static string KindOf(string? asked) => DnsKinds.IsKnown(DnsKinds.Normalize(asked)) ? DnsKinds.Normalize(asked) : DnsKinds.Netcup;

    /// <summary>The fields of the form (dialog and page alike): the kind, name, customer number (netcup), the hidden endpoint, the keys or the token and the notes.</summary>
    public static List<IComponent> Fields(FormState state, string kind, string label, string customer, string endpoint, bool existing, IReadOnlyList<string> usedBy)
    {
        var keep = existing ? "pv.keep" : null;
        List<IComponent> fields = [];
        if (!existing) fields.Add(new Chips("provider.kind", [.. DnsKinds.All.Select(k => new Chip(Chips.Pick("/providers/new", "kind", k), null, k == kind, Text: KindName(k)))]) { ShowLabel = true });
        else fields.Add(new Notice("", new Say("provider.kind_is", ("kind", KindName(kind)))));
        fields.Add(new HiddenField("kind", kind));
        fields.Add(new FormControl("label", "pv.name", state, maxLength: 100, start: label).Required().Placeholder("pv.name.ph").Hints("off"));
        if (DnsKinds.IsToken(kind))
        {
            var token = new FormControl("apiKey", "provider.api_token", state, ControlKind.Password, ProviderInput.MaxSecret).Hints("off").NoEcho().Hint(TokenHint(kind));
            if (keep is not null) token.Placeholder(keep); else token.Required();
            fields.Add(new HiddenField("endpoint", endpoint));
            fields.Add(token);
            fields.Add(new Notice("", new T("pv.note_token")));
        }
        else
        {
            var key = new FormControl("apiKey", "provider.api_key", state, ControlKind.Password, ProviderInput.MaxSecret).Hints("off").NoEcho();
            var password = new FormControl("apiPassword", "provider.api_password", state, ControlKind.Password, ProviderInput.MaxSecret).Hints("off").NoEcho();
            if (keep is not null) { key.Placeholder(keep); password.Placeholder(keep); }
            else { key.Required(); password.Required(); }
            fields.Add(new FormControl("customerNumber", "provider.customer_number", state, maxLength: 20, start: customer).Required().Placeholder("pv.customer.ph").Hints("off", "numeric"));
            fields.Add(new HiddenField("endpoint", endpoint));
            fields.Add(key); fields.Add(password);
            fields.Add(new Notice("", new T("pv.note")));
        }
        fields.Add(new Notice("", new T("stepup.for.dns.provider")));   // (the purpose is ProxyInput.StepUpPurpose) what the button of the form confirms (AUTH-15, decision 465)
        if (usedBy.Count > 0) fields.Add(new Notice("warn", new Say("pv.in_use", ("names", string.Join(", ", usedBy)))));
        return fields;
    }

    /// <summary>What token to make and the least rights it needs, per kind (the README says the same).</summary>
    private static string TokenHint(string kind) => kind switch
    {
        DnsKinds.Cloudflare => "provider.token_hint.cloudflare",
        DnsKinds.Desec => "provider.token_hint.desec",
        DnsKinds.Hetzner => "provider.token_hint.hetzner",
        _ => "provider.token_hint.ionos",
    };

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, string kind, string saveKey, string label, string customer, string endpoint, bool existing, IReadOnlyList<string> usedBy, string? deleteHref)
    {
        const string id = "dialog-form";
        var fields = Fields(state, kind, label, customer, endpoint, existing, usedBy);
        return new DialogCard(titleKey, closeHref, [new Form(action, [.. fields]) { Id = id, Confirms = ProxyInput.StepUpPurpose }],
            deleteHref is null ? [] : [new LinkButton(deleteHref, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(saveKey, ButtonKind.Primary) { IconName = Ic.Check, FormId = id }]);
    }

    /// <summary>A refusal that names no field (a label that is taken) is shown at the field it is about, so the form comes back with what was typed.</summary>
    public static PageResult Refusal(Error error) => error.Code switch
    {
        "provider.label_taken" => PageResult.ShowAgain(Error.Invalid(error.Code, error.Message) with { Fields = new Dictionary<string, string> { ["label"] = error.Code } }),
        _ => FormFail.Of(error),
    };
}
