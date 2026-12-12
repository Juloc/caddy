using Base.Core;
using Base.Ui;
using Caddy.Proxy;

namespace Caddy.Pages;

/// <summary>The form of a provider, shared by the page of a new one and the page of an existing one: name, customer number and the two keys (never shown again; empty keeps the stored ones).</summary>
internal static class ProviderForm
{
    /// <summary>The fields of the form (dialog and page alike): name, customer number, the hidden endpoint, the two keys and the notes.</summary>
    public static List<IComponent> Fields(FormState state, string label, string customer, string endpoint, bool existing, IReadOnlyList<string> usedBy)
    {
        var keep = existing ? "pv.keep" : null;
        var key = new FormControl("apiKey", "provider.api_key", state, ControlKind.Password, 200).Hints("off").NoEcho();
        var password = new FormControl("apiPassword", "provider.api_password", state, ControlKind.Password, 200).Hints("off").NoEcho();
        if (keep is not null) { key.Placeholder(keep); password.Placeholder(keep); }
        else { key.Required(); password.Required(); }
        List<IComponent> fields =
        [
            new FormControl("label", "pv.name", state, maxLength: 100, start: label).Required().Placeholder("pv.name.ph").Hints("off"),
            new FormControl("customerNumber", "provider.customer_number", state, maxLength: 20, start: customer).Required().Placeholder("pv.customer.ph").Hints("off", "numeric"),
            new HiddenField("endpoint", endpoint),
            key, password,
            new Notice("", new T("pv.note")),
            new Notice("", new T("stepup.for.dns.provider")),   // (the purpose is ProxyInput.StepUpPurpose) what the button of the form confirms (AUTH-15, decision 465)
        ];
        if (usedBy.Count > 0) fields.Add(new Notice("warn", new Say("pv.in_use", ("names", string.Join(", ", usedBy)))));
        return fields;
    }

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, string saveKey, string label, string customer, string endpoint, bool existing, IReadOnlyList<string> usedBy, string? deleteHref)
    {
        const string id = "dialog-form";
        var fields = Fields(state, label, customer, endpoint, existing, usedBy);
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
