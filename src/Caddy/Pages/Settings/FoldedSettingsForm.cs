using System.Globalization;
using System.Text.Json;
using Base.Ui;
using Base.Web.Settings;

namespace Caddy.Pages;

/// <summary>
/// STOPGAP (C-14): the base's <c>SettingsForm</c> draws every section as an open card and its field drawing (<c>SettingsGroup.Control</c>) is internal, and the base's <c>FoldCard</c> has a summary of a key or a plain text but none with words in it.
/// Until the base has a section that folds (and a fold whose line takes a part), this draws the same controls with the base's public form parts and the folds with the same markup as <c>FoldCard</c>. One form, one id: the page's one save posts it.
/// </summary>
internal sealed class FoldedSettingsForm(IReadOnlyList<(SettingBlock Block, IComponent? Summary, IComponent? Note)> blocks, IReadOnlyDictionary<string, string> stored, FormState state, string action) : IComponent
{
    public const string Id = SettingsForm.DefaultId;

    public void Write(ref Html h)
    {
        var fields = ProxySettingGroups.Cards.SelectMany(c => c.Fields).ToDictionary(f => f.Key);
        var parts = new List<IComponent>(blocks.Count * 2 + 1) { new ProblemNotice(state.Problem) };
        foreach (var (block, summary, note) in blocks)
        {
            var controls = new El(Tag.Div, [.. block.Keys.Select(k => Control(Fix(fields[k]), stored, state))]).Class("stack");
            parts.Add(block.Fold ? new SummaryFold(block.TitleKey, summary, controls) : new Card(block.TitleKey, controls));
            if (note is not null) parts.Add(note);
        }
        new Form(action, [.. parts]) { Id = Id }.Write(ref h);
    }

    /// <summary>The choices of the domain field are put in by the page (see <c>ProxySettingGroups.WithDomains</c>), so the fields come from the page's own cards.</summary>
    public IReadOnlyDictionary<string, SettingField> Fields { get; init; } = new Dictionary<string, SettingField>();

    private SettingField Fix(SettingField f) => Fields.TryGetValue(f.Key, out var own) ? own : f;

    /// <summary>What a field shows: the stored value, else its default.</summary>
    public static string Shown(IReadOnlyDictionary<string, string> stored, SettingField field)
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

    private static IComponent Control(SettingField f, IReadOnlyDictionary<string, string> stored, FormState state)
    {
        var shown = Shown(stored, f);
        FormControl Holding(FormControl c) => f.PlaceholderKey is { } key ? c.Placeholder(key) : f.PlaceholderValue is { Length: > 0 } value ? c.PlaceholderValue(value) : c;
        FormControl Hinted(FormControl c) => f.HintKey is null ? c : c.Hint(f.HintKey);
        return f.Kind switch
        {
            SettingKind.Switch => new FormSwitch(f.Key, f.LabelKey, state, shown == "true", f.HintKey),
            SettingKind.Choice => f.HintKey is null ? new FormSelect(f.Key, f.LabelKey, state, f.Choices, shown) { Dropdown = f.Choices.Length > 4 } : new FormSelect(f.Key, f.LabelKey, state, f.Choices, shown) { Dropdown = f.Choices.Length > 4 }.Hint(f.HintKey),
            SettingKind.Number => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Number, start: shown).Range(f.Min.ToString(CultureInfo.InvariantCulture), f.Max == int.MaxValue ? null : f.Max.ToString(CultureInfo.InvariantCulture)).Hints(inputmode: "numeric"))),
            SettingKind.List => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Multiline, 0, shown))),
            _ => Hinted(Holding(new FormControl(f.Key, f.LabelKey, state, ControlKind.Text, f.MaxLength, shown))),
        };
    }
}

/// <summary>STOPGAP (C-14), see <see cref="FoldedSettingsForm"/>: the markup of the base's <c>FoldCard</c>, closed, with a part (words with data in them) as its one line.</summary>
internal sealed class SummaryFold(IComponent title, IComponent? summary, params IComponent[] body) : IComponent
{
    public SummaryFold(string titleKey, IComponent? summary, params IComponent[] body) : this(new T(titleKey), summary, body) { }

    public void Write(ref Html h)
    {
        h.Open(Tag.Details); h.Class("panel"u8); h.Class("fold-card"u8);
        h.Open(Tag.Summary); h.Class("fold-toggle"u8);
        Icon.Write(ref h, Ic.Down, "fold-chevron");
        h.Open(Tag.Span); h.Class("fold-text"u8);
        h.Open(Tag.Strong); title.Write(ref h); h.Close(Tag.Strong);
        if (summary is not null) { h.Open(Tag.Span); summary.Write(ref h); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("fold-body"u8);
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Details);
    }
}
