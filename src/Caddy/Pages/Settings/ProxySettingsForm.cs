using System.Globalization;
using System.Text.Json;
using Base.Ui;
using Base.Web.Settings;

namespace Caddy.Pages;

/// <summary>
/// The proxy's settings as ONE form in one column (UI-26, UI-27): a card for each group of settings, the label above the field, the hint below, and no Save button of its own anywhere: the one save is the button of the action pill, which names this form (<see cref="FormId"/>).
/// Without script the pill is still a button of the page, so the form saves the same way.
/// </summary>
// stopgap: belongs in base (CODE-07): the base's SettingsGroup draws one card with a Save button of its own; a page of several groups with one save in the pill needs a SettingsGroup without it. Told to the base chief chat.
internal sealed class ProxySettingsForm(IReadOnlyList<SettingCard> cards, IReadOnlyDictionary<string, string> stored, FormState state, string action) : IComponent
{
    public const string FormId = "proxy-settings";

    public void Write(ref Html h)
    {
        var parts = new List<IComponent>(cards.Count + 1);
        foreach (var card in cards)
        {
            var controls = new List<IComponent>(card.Fields.Count);
            foreach (var f in card.Fields) controls.Add(Control(f));
            parts.Add(new Card(card.TitleKey, new El(Tag.Div, [.. controls]).Class("stack")));
            // what "the home network" is, said once where the addresses of new apps are chosen (the owner's own addresses are kept on the protection pages)
            if (card.Id == ProxySettingGroups.AddressesCard)
                parts.Add(new El(Tag.P, new T("ps.home_note"), new Text(" "), new El(Tag.A, new T("ps.home_own")).Set(Attr.Href, "/protection/signins")).Class("field-hint"));
        }
        new Form(action, [new ProblemNotice(state.Problem), .. parts]) { Id = FormId }.Write(ref h);
    }

    private IComponent Control(SettingField f)
    {
        var shown = Shown(f);
        return f.Kind switch
        {
            SettingKind.Switch => new FormSwitch(f.Key, f.LabelKey, state, shown == "true", f.HintKey),
            SettingKind.Choice => Hinted(new FormSelect(f.Key, f.LabelKey, state, f.Choices, shown) { Dropdown = f.Choices.Length > 4 }, f.HintKey),
            SettingKind.Number => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Number, start: shown).Range(f.Min.ToString(CultureInfo.InvariantCulture), f.Max == int.MaxValue ? null : f.Max.ToString(CultureInfo.InvariantCulture)).Hints(inputmode: "numeric"), f), f.HintKey),
            SettingKind.List => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Multiline, 0, shown), f), f.HintKey),
            _ => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Text, f.MaxLength, shown), f), f.HintKey),
        };
    }

    /// <summary>What a field shows: the stored value, else its default (the JSON of a text is decoded; anything unreadable falls back to the default), as the base's group does.</summary>
    private string Shown(SettingField field)
    {
        if (!stored.TryGetValue(field.Key, out var json)) return field.Default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind switch
            {
                JsonValueKind.String => doc.RootElement.GetString() ?? field.Default,
                JsonValueKind.Number => doc.RootElement.GetRawText(),
                JsonValueKind.Array => string.Join('\n', doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString())),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => field.Default,
            };
        }
        catch (JsonException) { return field.Default; }
    }

    private static FormControl Holding(FormControl control, SettingField f) =>
        f.PlaceholderKey is { } key ? control.Placeholder(key) : f.PlaceholderValue is { Length: > 0 } value ? control.PlaceholderValue(value) : control;

    private static FormControl Hinted(FormControl control, string? hintKey) => hintKey is null ? control : control.Hint(hintKey);

    private static FormSelect Hinted(FormSelect select, string? hintKey) => hintKey is null ? select : select.Hint(hintKey);
}
